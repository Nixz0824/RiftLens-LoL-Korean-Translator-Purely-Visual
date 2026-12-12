using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using NAudio.Wave;
using RiftLens.Models;

namespace RiftLens.Services;

public sealed class NaturalSpeechService : IDisposable
{
    public const string NeuralVoiceName = "zh-CN-XiaoxiaoNeural（晓晓）";
    public const string EnglishNeuralVoiceName = "en-US-JennyNeural (Jenny)";

    private const int AudioCacheMaxEntries = 64;
    private const long AudioCacheMaxBytes = 6 * 1024 * 1024;

    private readonly BlockingCollection<SpeechItem> _queue = new(3);
    private readonly object _queueMutationGate = new();
    private readonly Thread _worker;
    private readonly object _activeGate = new();
    private readonly LruCache<AudioCacheKey, byte[]> _audioCache = new(
        AudioCacheMaxEntries,
        AudioCacheMaxBytes,
        static bytes => bytes.Length);
    private ISpeechSynthesizer _neuralClient;
    private readonly WindowsOneCoreSpeechClient _localOneCoreFallback = new();
    private WaveOutEvent? _currentPlayer;
    private CancellationTokenSource? _currentSynthesis;
    private int _purgeRequested;
    private int _configuredVolume = 65;
    private int _outputDeviceNumber = -1;
    private string _voicePreset = WindowsOneCoreSpeechClient.DefaultChinesePreset;
    private int _urgentAudioCueEnabled = 1;
    private string? _lastSpokenSpeaker;
    private DateTimeOffset _lastSpokenAtUtc = DateTimeOffset.MinValue;
    private bool _disposed;
    private DateTimeOffset _onlineDisabledUntil;
    private bool _fallbackReported;
    private bool _neuralReported;
    private bool _currentIsTactical;
    private int _currentPriority;

    public event Action<string>? StatusChanged;

    public static IReadOnlyList<AudioOutputDeviceInfo> GetOutputDevices()
    {
        var devices = new List<AudioOutputDeviceInfo>();
        try
        {
            var count = WaveOut.DeviceCount;
            for (var index = 0; index < count; index++)
            {
                var caps = WaveOut.GetCapabilities(index);
                var name = caps.ProductName?.Trim();
                if (!string.IsNullOrEmpty(name))
                {
                    devices.Add(new AudioOutputDeviceInfo(index, name));
                }
            }
        }
        catch
        {
            // Audio subsystem may be unavailable in headless or remote sessions.
        }
        return devices;
    }

    public void SetOutputDevice(int deviceNumber)
    {
        Volatile.Write(ref _outputDeviceNumber, deviceNumber < 0 ? -1 : deviceNumber);
    }

    public void SetVoicePreset(string? preset)
    {
        var next = string.IsNullOrWhiteSpace(preset)
            ? WindowsOneCoreSpeechClient.DefaultChinesePreset
            : preset.Trim();
        if (!string.Equals(Volatile.Read(ref _voicePreset), next, StringComparison.OrdinalIgnoreCase))
        {
            Volatile.Write(ref _voicePreset, next);
            _audioCache.Clear();
        }
    }

    public void SetUrgentAudioCueEnabled(bool enabled)
    {
        Volatile.Write(ref _urgentAudioCueEnabled, enabled ? 1 : 0);
    }

    public void ConfigureSynthesizer(ISpeechSynthesizer? synthesizer)
    {
        var next = synthesizer ?? _localOneCoreFallback;
        ISpeechSynthesizer? previous;
        lock (_activeGate)
        {
            previous = _neuralClient;
            _neuralClient = next;
            _onlineDisabledUntil = DateTimeOffset.MinValue;
            _neuralReported = false;
        }
        _audioCache.Clear();
        if (!ReferenceEquals(previous, next)
            && !ReferenceEquals(previous, _localOneCoreFallback)
            && previous is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    public NaturalSpeechService(ISpeechSynthesizer? synthesizer = null)
    {
        _neuralClient = synthesizer ?? _localOneCoreFallback;
        _worker = new Thread(Work)
        {
            IsBackground = true,
            Name = "RiftLens.NaturalSpeech",
            Priority = ThreadPriority.BelowNormal
        };
        _worker.SetApartmentState(ApartmentState.STA);
        _worker.Start();
    }

    public void Enqueue(
        string text,
        int volume,
        int rate,
        int expiresAfterMs,
        bool preferNeural = true,
        bool isTactical = false,
        AppLanguage language = AppLanguage.Chinese,
        int priority = 1,
        Func<bool>? canSpeak = null,
        MessageLifetime? lifetime = null)
    {
        if (_disposed || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        lifetime ??= MessageLifetime.FromCapture(DateTimeOffset.UtcNow,
            TimeSpan.FromMilliseconds(Math.Clamp(expiresAfterMs, 1500, 10000)));
        if (lifetime.IsExpired) return;

        SetVolume(volume);
        priority = Math.Clamp(priority, 0, 3);
        if (!isTactical && priority >= 3)
        {
            MakeRoomForUrgentPlayerSpeech(priority);
        }
        else if (!isTactical)
        {
            MakeRoomForPlayerSpeech();
        }

        var item = new SpeechItem(
            text.Trim(),
            Math.Clamp(rate, -5, 5),
            preferNeural,
            isTactical,
            language,
            priority,
            lifetime,
            canSpeak);
        lock (_queueMutationGate)
        {
            if (_disposed || _queue.IsAddingCompleted)
            {
                return;
            }

            try
            {
                if (_queue.TryAdd(item))
                {
                    return;
                }

                // Tactical information is optional and must never evict queued player speech.
                if (isTactical)
                {
                    return;
                }

                _queue.TryTake(out _);
                _queue.TryAdd(item);
            }
            catch (InvalidOperationException)
            {
                // Shutdown completed adding concurrently.
            }
        }
    }

    public void EnqueuePreview(string text, int volume, int rate, AppLanguage language)
    {
        _lastSpokenSpeaker = null;
        _lastSpokenAtUtc = DateTimeOffset.MinValue;
        Enqueue(
            text,
            volume,
            rate,
            expiresAfterMs: 8000,
            preferNeural: true,
            isTactical: false,
            language: language,
            priority: 3);
    }

    public void SetVolume(int volume)
    {
        var next = Math.Clamp(volume, 0, 100);
        Volatile.Write(ref _configuredVolume, next);
        lock (_activeGate)
        {
            if (_currentPlayer is not null)
            {
                _currentPlayer.Volume = next / 100f;
            }
        }
    }

    public void Clear()
    {
        Interlocked.Exchange(ref _purgeRequested, 1);
        lock (_queueMutationGate)
        {
            while (_queue.TryTake(out _))
            {
            }
        }

        lock (_activeGate)
        {
            try
            {
                _currentSynthesis?.Cancel();
                _currentPlayer?.Stop();
            }
            catch
            {
            }
        }
    }

    public void Dispose()
    {
        lock (_queueMutationGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _queue.CompleteAdding();
        }

        Clear();
        if (_worker.Join(TimeSpan.FromSeconds(3)))
        {
            _queue.Dispose();
        }
        if (_neuralClient is IDisposable disposableClient)
        {
            disposableClient.Dispose();
        }
    }

    private void Work()
    {
        object? sapiObject = null;
        dynamic? sapiVoice = null;
        var currentLanguage = AppLanguage.Chinese;
        try
        {
            foreach (var item in _queue.GetConsumingEnumerable())
            {
                currentLanguage = item.Language;
                if (!IsStillAllowed(item))
                {
                    continue;
                }

                lock (_activeGate)
                {
                    _currentIsTactical = item.IsTactical;
                    _currentPriority = item.Priority;
                }
                try
                {
                    Interlocked.Exchange(ref _purgeRequested, 0);
                    var neuralRequested = item.PreferNeural;
                    var spoken = neuralRequested && TrySpeakNeural(item);
                    if (spoken || Interlocked.Exchange(ref _purgeRequested, 0) == 1)
                    {
                        continue;
                    }

                    // Chinese neural speech is voice-locked to Xiaoxiao. A
                    // transient online failure must not silently change the
                    // speaker to a Windows SAPI voice with a different timbre.
                    if (!ShouldFallbackToInstalledVoice(neuralRequested, item.Language))
                    {
                        continue;
                    }

                    if (!IsStillAllowed(item))
                    {
                        continue;
                    }

                    sapiVoice ??= CreateSapiVoice(out sapiObject, item.Language);
                    SpeakWithSapi(sapiVoice, item);
                }
                catch (Exception exception)
                {
                    // Never let a transient device/COM error terminate the speech worker thread.
                    if (sapiObject is not null && Marshal.IsComObject(sapiObject))
                    {
                        try { Marshal.FinalReleaseComObject(sapiObject); } catch { }
                        sapiObject = null;
                        sapiVoice = null;
                    }
                    StatusChanged?.Invoke(currentLanguage == AppLanguage.English
                        ? "Speech is temporarily unavailable: " + exception.Message
                        : "语音暂时不可用：" + exception.Message);
                }
                finally
                {
                    lock (_activeGate)
                    {
                        _currentIsTactical = false;
                        _currentPriority = 0;
                    }
                }
            }
        }
        catch (Exception exception)
        {
            StatusChanged?.Invoke(currentLanguage == AppLanguage.English
                ? "Speech is temporarily unavailable: " + exception.Message
                : "语音暂时不可用：" + exception.Message);
        }
        finally
        {
            lock (_activeGate)
            {
                try
                {
                    _currentSynthesis?.Cancel();
                    _currentPlayer?.Stop();
                    _currentPlayer?.Dispose();
                }
                catch
                {
                }
                _currentSynthesis?.Dispose();
                _currentSynthesis = null;
                _currentPlayer = null;
            }

            if (sapiObject is not null && Marshal.IsComObject(sapiObject))
            {
                Marshal.FinalReleaseComObject(sapiObject);
            }
        }
    }

    private bool TrySpeakNeural(SpeechItem item)
    {
        using var timeout = new CancellationTokenSource();
        var deadlineLimited = false;
        try
        {
            if (!IsStillAllowed(item)) return true;
            var remaining = item.Lifetime.Remaining;
            deadlineLimited = remaining <= TimeSpan.FromSeconds(7);
            timeout.CancelAfter(deadlineLimited ? remaining : TimeSpan.FromSeconds(7));
            var ratePercent = item.Rate * 8;
            var voicePreset = Volatile.Read(ref _voicePreset);
            var naturalized = SpokenTextNaturalizer.PrepareForSpeech(
                item.Text,
                item.Language,
                item.Priority,
                ref _lastSpokenSpeaker,
                ref _lastSpokenAtUtc,
                DateTimeOffset.UtcNow);
            var spokenText = string.IsNullOrWhiteSpace(naturalized.SpokenText)
                ? item.Text
                : naturalized.SpokenText;
            var cacheKey = new AudioCacheKey(spokenText, ratePercent, item.Language, item.Priority, voicePreset);
            var fromCache = _audioCache.TryGet(cacheKey, out var audio);
            var usedLocalFallback = false;
            if (!fromCache)
            {
                ISpeechSynthesizer client;
                lock (_activeGate)
                {
                    client = _neuralClient;
                    _currentSynthesis = timeout;
                }
                var isCustomRemote = !ReferenceEquals(client, _localOneCoreFallback)
                    && client is not WindowsOneCoreSpeechClient;
                var synthesisRequest = new SpeechSynthesisRequest(
                    spokenText,
                    ratePercent,
                    item.Language,
                    item.Priority,
                    voicePreset,
                    naturalized.StyleInstruction);

                if (isCustomRemote && DateTimeOffset.UtcNow < _onlineDisabledUntil)
                {
                    audio = _localOneCoreFallback
                        .SynthesizeAsync(synthesisRequest, timeout.Token)
                        .GetAwaiter()
                        .GetResult();
                    usedLocalFallback = true;
                }
                else
                {
                    try
                    {
                        audio = client
                            .SynthesizeAsync(synthesisRequest, timeout.Token)
                            .GetAwaiter()
                            .GetResult();
                    }
                    catch (Exception) when (isCustomRemote && !timeout.IsCancellationRequested)
                    {
                        _onlineDisabledUntil = DateTimeOffset.UtcNow.AddSeconds(20);
                        ReportFallbackOnce(item.Language == AppLanguage.English
                            ? "Custom TTS is temporarily unavailable; switched seamlessly to Windows local voice."
                            : "自定义语音接口暂时不可用，已自动平滑切换为本机离线语音，20 秒后重试。");
                        audio = _localOneCoreFallback
                            .SynthesizeAsync(synthesisRequest, timeout.Token)
                            .GetAwaiter()
                            .GetResult();
                        usedLocalFallback = true;
                    }
                }
                lock (_activeGate)
                {
                    _currentSynthesis = null;
                }
            }

            if (Interlocked.Exchange(ref _purgeRequested, 0) == 1)
            {
                return true;
            }
            if (timeout.IsCancellationRequested || !IsStillAllowed(item))
            {
                return true;
            }
            if (!_neuralReported)
            {
                _neuralReported = true;
                StatusChanged?.Invoke(item.Language == AppLanguage.English
                    ? "Local speech engine ready."
                    : "语音播报已就绪。");
            }

            if (item.Priority >= 3 && !item.IsTactical && Volatile.Read(ref _urgentAudioCueEnabled) == 1)
            {
                AudioCueGenerator.PlayUrgentChime(
                    Volatile.Read(ref _outputDeviceNumber),
                    Volatile.Read(ref _configuredVolume));
            }

            PlayAudio(audio, item);
            if (!fromCache && !usedLocalFallback && audio.Length > 0 && spokenText.Length <= 80)
            {
                _audioCache.Set(cacheKey, audio);
            }
            if (!usedLocalFallback)
            {
                _fallbackReported = false;
            }
            return true;
        }
        catch (OperationCanceledException) when (Volatile.Read(ref _purgeRequested) == 1
            || item.Lifetime.IsExpired || (deadlineLimited && timeout.IsCancellationRequested))
        {
            return true;
        }
        catch
        {
            _onlineDisabledUntil = item.Language == AppLanguage.Chinese
                ? DateTimeOffset.UtcNow.AddSeconds(20)
                : DateTimeOffset.UtcNow.AddMinutes(3);
            ReportFallbackOnce(item.Language == AppLanguage.English
                ? "Primary voice is unavailable; falling back to installed voice."
                : "当前语音引擎暂时不可用，将在 20 秒后自动重试。");
            return false;
        }
        finally
        {
            lock (_activeGate)
            {
                _currentSynthesis = null;
            }
        }
    }

    private void PlayAudio(byte[] audio, SpeechItem item)
    {
        using var stream = new MemoryStream(audio, writable: false);
        using WaveStream reader = IsWavHeader(audio)
            ? new WaveFileReader(stream)
            : new Mp3FileReader(stream);
        using var completed = new ManualResetEventSlim(false);
        Exception? playbackError = null;
        var requestedDevice = Volatile.Read(ref _outputDeviceNumber);
        var deviceNumber = requestedDevice >= 0 && requestedDevice < WaveOut.DeviceCount
            ? requestedDevice
            : -1;
        using var player = new WaveOutEvent
        {
            DeviceNumber = deviceNumber,
            Volume = Volatile.Read(ref _configuredVolume) / 100f
        };
        player.PlaybackStopped += (_, eventArgs) =>
        {
            playbackError = eventArgs.Exception;
            completed.Set();
        };
        player.Init(reader);
        lock (_activeGate)
        {
            if (!IsStillAllowed(item) || Volatile.Read(ref _purgeRequested) == 1) return;
            _currentPlayer = player;
            player.Play();
        }
        while (!completed.Wait(50))
        {
            if (Interlocked.Exchange(ref _purgeRequested, 0) == 1)
            {
                player.Stop();
            }
        }
        lock (_activeGate)
        {
            _currentPlayer = null;
        }
        if (playbackError is not null)
        {
            throw playbackError;
        }
    }

    public static bool IsWavHeader(byte[] audio) =>
        audio.Length >= 12
        && audio[0] == (byte)'R'
        && audio[1] == (byte)'I'
        && audio[2] == (byte)'F'
        && audio[3] == (byte)'F'
        && audio[8] == (byte)'W'
        && audio[9] == (byte)'A'
        && audio[10] == (byte)'V'
        && audio[11] == (byte)'E';

    private void ReportFallbackOnce(string message)
    {
        if (_fallbackReported)
        {
            return;
        }
        _fallbackReported = true;
        StatusChanged?.Invoke(message);
    }

    private void MakeRoomForPlayerSpeech()
    {
        lock (_queueMutationGate)
        {
            var retained = new List<SpeechItem>();
            while (_queue.TryTake(out var queued))
            {
                if (!queued.IsTactical)
                {
                    retained.Add(queued);
                }
            }
            foreach (var queued in retained.TakeLast(3))
            {
                _queue.TryAdd(queued);
            }
        }

        lock (_activeGate)
        {
            if (!_currentIsTactical)
            {
                return;
            }

            Interlocked.Exchange(ref _purgeRequested, 1);
            try
            {
                _currentSynthesis?.Cancel();
                _currentPlayer?.Stop();
            }
            catch
            {
            }
        }
    }

    private void MakeRoomForUrgentPlayerSpeech(int priority)
    {
        lock (_queueMutationGate)
        {
            var retained = new List<SpeechItem>();
            while (_queue.TryTake(out var queued))
            {
                if (!queued.IsTactical && queued.Priority >= priority)
                {
                    retained.Add(queued);
                }
            }
            foreach (var queued in retained.TakeLast(2))
            {
                _queue.TryAdd(queued);
            }
        }

        lock (_activeGate)
        {
            if (!_currentIsTactical && _currentPriority >= priority)
            {
                return;
            }

            Interlocked.Exchange(ref _purgeRequested, 1);
            try
            {
                _currentSynthesis?.Cancel();
                _currentPlayer?.Stop();
            }
            catch
            {
            }
        }
    }

    private static dynamic CreateSapiVoice(out object voiceObject, AppLanguage language)
    {
        var voiceType = Type.GetTypeFromProgID("SAPI.SpVoice")
            ?? throw new InvalidOperationException(language == AppLanguage.English
                ? "Windows does not have an available speech component."
                : "当前 Windows 没有可用的语音组件。");
        voiceObject = Activator.CreateInstance(voiceType)
            ?? throw new InvalidOperationException(language == AppLanguage.English
                ? "Unable to create the Windows local speech component."
                : "无法创建 Windows 本地语音组件。");
        return voiceObject;
    }

    private void SpeakWithSapi(dynamic voice, SpeechItem item)
    {
        if (!IsStillAllowed(item))
        {
            return;
        }
        TrySelectVoice(voice, item.Language);
        voice.Volume = Volatile.Read(ref _configuredVolume);
        voice.Rate = item.Rate;
        lock (_activeGate)
        {
            if (!IsStillAllowed(item) || Volatile.Read(ref _purgeRequested) == 1) return;
            voice.Speak(item.Text, 1);
        }
        while (!voice.WaitUntilDone(50))
        {
            if (Interlocked.Exchange(ref _purgeRequested, 0) == 1)
            {
                voice.Speak(string.Empty, 2);
                break;
            }
        }
    }

    private static bool IsStillAllowed(SpeechItem item)
    {
        try
        {
            return !item.Lifetime.IsExpired && (item.CanSpeak?.Invoke() ?? true);
        }
        catch
        {
            return false;
        }
    }

    public static bool ShouldFallbackToInstalledVoice(bool preferNeural, AppLanguage language) =>
        !preferNeural || language == AppLanguage.English;

    private static void TrySelectVoice(dynamic voice, AppLanguage requestedLanguage)
    {
        try
        {
            dynamic voices = voice.GetVoices("", "");
            for (var index = 0; index < voices.Count; index++)
            {
                dynamic token = voices.Item(index);
                var language = Convert.ToString(token.GetAttribute("Language")) ?? string.Empty;
                var name = Convert.ToString(token.GetDescription()) ?? string.Empty;
                var isMatch = requestedLanguage == AppLanguage.English
                    ? language.Contains("409", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("English", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("Zira", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("David", StringComparison.OrdinalIgnoreCase)
                    : language.Contains("804", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("Chinese", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("Huihui", StringComparison.OrdinalIgnoreCase);
                if (isMatch)
                {
                    voice.Voice = token;
                    return;
                }
            }
        }
        catch
        {
        }
    }

    private readonly record struct AudioCacheKey(
        string Text,
        int RatePercent,
        AppLanguage Language,
        int Priority,
        string VoicePreset);

    private sealed record SpeechItem(
        string Text,
        int Rate,
        bool PreferNeural,
        bool IsTactical,
        AppLanguage Language,
        int Priority,
        MessageLifetime Lifetime,
        Func<bool>? CanSpeak);
}

public sealed record AudioOutputDeviceInfo(int DeviceNumber, string Name);
