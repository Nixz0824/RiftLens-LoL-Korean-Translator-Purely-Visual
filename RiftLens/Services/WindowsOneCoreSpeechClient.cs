using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using RiftLens.Models;

namespace RiftLens.Services;

/// <summary>
/// 100% offline, zero-API-key, zero-DRM local speech synthesizer powered by the
/// official Windows 10/11 WinRT <c>Windows.Media.SpeechSynthesis.SpeechSynthesizer</c>
/// (OneCore voices such as Microsoft Kangkang / Yaoyao / Huihui, plus any installed
/// Windows 11 Natural voices). Produces lossless WAV audio in ~50–90 ms with SSML
/// pacing pauses and urgency-aware rate modulation, with zero extra NuGet packages.
/// </summary>
public sealed unsafe class WindowsOneCoreSpeechClient : ISpeechSynthesizer
{
    public const string DefaultChinesePreset = "onecore:kangkang";
    public const string DefaultEnglishPreset = "onecore:en";

    private const string SpeechSynthesizerClass = "Windows.Media.SpeechSynthesis.SpeechSynthesizer";
    private const string BufferClass = "Windows.Storage.Streams.Buffer";

    private static readonly Guid IidInstalledVoicesStatic = new("7d526ecc-7533-4c3f-85be-888c2baeebdc");
    private static readonly Guid IidSpeechSynthesizer = new("ce9f7c76-97f4-4ced-ad68-d51c458e45c6");
    private static readonly Guid IidAsyncInfo = new("00000036-0000-0000-c000-000000000046");
    private static readonly Guid IidRandomAccessStream = new("905a0fe1-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IidInputStream = new("905a0fe2-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IidBufferFactory = new("71af914d-c10f-484b-bc50-14bc623b3a27");
    private static readonly Guid IidBufferByteAccess = new("905a0fef-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IidClosable = new("30d5a829-7fa4-4026-83bb-d75bae4ea99e");

    private readonly object _gate = new();

    public Task<byte[]> SynthesizeAsync(
        string text,
        int ratePercent,
        AppLanguage language,
        CancellationToken cancellationToken) =>
        SynthesizeAsync(new SpeechSynthesisRequest(text, ratePercent, language), cancellationToken);

    public Task<byte[]> SynthesizeAsync(
        SpeechSynthesisRequest request,
        CancellationToken cancellationToken)
    {
        return Task.Run(() => SynthesizeWavSync(request, cancellationToken), cancellationToken);
    }

    public static IReadOnlyList<InstalledOneCoreVoice> ListInstalledVoices()
    {
        EnsureWinRtInitialized();
        var results = new List<InstalledOneCoreVoice>();
        IntPtr factory = IntPtr.Zero;
        IntPtr vectorView = IntPtr.Zero;
        try
        {
            var hr = GetActivationFactory(SpeechSynthesizerClass, IidInstalledVoicesStatic, out factory);
            if (hr < 0 || factory == IntPtr.Zero)
            {
                return results;
            }

            hr = CallGetAllVoices(factory, out vectorView);
            if (hr < 0 || vectorView == IntPtr.Zero)
            {
                return results;
            }

            hr = CallVectorSize(vectorView, out var count);
            if (hr < 0)
            {
                return results;
            }

            for (uint i = 0; i < count; i++)
            {
                IntPtr voice = IntPtr.Zero;
                try
                {
                    if (CallVectorGetAt(vectorView, i, out voice) >= 0 && voice != IntPtr.Zero)
                    {
                        var displayName = ReadVoiceString(voice, slot: 6);
                        var id = ReadVoiceString(voice, slot: 7);
                        var language = ReadVoiceString(voice, slot: 8);
                        if (!string.IsNullOrWhiteSpace(displayName))
                        {
                            results.Add(new InstalledOneCoreVoice(displayName, id, language));
                        }
                    }
                }
                finally
                {
                    Release(voice);
                }
            }
        }
        catch
        {
        }
        finally
        {
            Release(vectorView);
            Release(factory);
        }

        return results;
    }

    public static string BuildSsml(SpeechSynthesisRequest request, string voiceLanguage)
    {
        var adjustedRate = request.RatePercent;
        if (request.Priority >= 3)
        {
            adjustedRate += 8;
        }
        else if (request.Text.Contains('？') || request.Text.EndsWith('?'))
        {
            adjustedRate -= 5;
        }
        var effectiveRate = Math.Clamp(adjustedRate, -40, 45)
            .ToString("+0;-0;0", CultureInfo.InvariantCulture) + "%";

        var escaped = SecurityElement.Escape(request.Text) ?? string.Empty;
        // Inject brief natural pauses after commas/semicolons so OneCore voices phrase like a human teammate.
        escaped = escaped
            .Replace("，", "，<break time=\"115ms\"/>", StringComparison.Ordinal)
            .Replace("；", "；<break time=\"140ms\"/>", StringComparison.Ordinal)
            .Replace(", ", ", <break time=\"110ms\"/>", StringComparison.Ordinal);

        var lang = string.IsNullOrWhiteSpace(voiceLanguage)
            ? (request.Language == AppLanguage.English ? "en-US" : "zh-CN")
            : voiceLanguage;
        return $"<speak version='1.0' xmlns='http://www.w3.org/2001/10/synthesis' xml:lang='{lang}'>"
            + $"<prosody rate='{effectiveRate}' pitch='+0%'>{escaped}</prosody>"
            + "</speak>";
    }

    private byte[] SynthesizeWavSync(SpeechSynthesisRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            EnsureWinRtInitialized();
            IntPtr synthInspectable = IntPtr.Zero;
            IntPtr synth = IntPtr.Zero;
            IntPtr selectedVoice = IntPtr.Zero;
            IntPtr asyncOp = IntPtr.Zero;
            IntPtr streamObj = IntPtr.Zero;
            try
            {
                var hr = ActivateInstance(SpeechSynthesizerClass, out synthInspectable);
                Marshal.ThrowExceptionForHR(hr);
                hr = QueryInterface(synthInspectable, IidSpeechSynthesizer, out synth);
                Marshal.ThrowExceptionForHR(hr);

                var voiceLang = SelectVoice(synth, request.VoicePreset, request.Language, out selectedVoice);
                var ssml = BuildSsml(request, voiceLang);

                IntPtr hSsml = CreateHString(ssml);
                try
                {
                    hr = CallSynthesizeSsmlToStreamAsync(synth, hSsml, out asyncOp);
                    Marshal.ThrowExceptionForHR(hr);
                }
                finally
                {
                    DeleteHString(hSsml);
                }

                WaitAsyncOperation(asyncOp, cancellationToken);
                hr = CallAsyncOpGetResults(asyncOp, out streamObj);
                Marshal.ThrowExceptionForHR(hr);
                if (streamObj == IntPtr.Zero)
                {
                    throw new InvalidOperationException("Windows OneCore speech returned an empty stream.");
                }

                return ReadAllBytesFromStream(streamObj, cancellationToken);
            }
            finally
            {
                CloseAndRelease(streamObj);
                CloseAndRelease(asyncOp);
                Release(selectedVoice);
                CloseAndRelease(synth);
                Release(synthInspectable);
            }
        }
    }

    private static string SelectVoice(
        IntPtr synth,
        string? preset,
        AppLanguage language,
        out IntPtr chosenVoicePtr)
    {
        chosenVoicePtr = IntPtr.Zero;
        IntPtr factory = IntPtr.Zero;
        IntPtr vectorView = IntPtr.Zero;
        var candidates = new List<(IntPtr Ptr, string Name, string Id, string Lang)>();
        try
        {
            if (GetActivationFactory(SpeechSynthesizerClass, IidInstalledVoicesStatic, out factory) < 0
                || factory == IntPtr.Zero
                || CallGetAllVoices(factory, out vectorView) < 0
                || vectorView == IntPtr.Zero
                || CallVectorSize(vectorView, out var count) < 0
                || count == 0)
            {
                return language == AppLanguage.English ? "en-US" : "zh-CN";
            }

            for (uint i = 0; i < count; i++)
            {
                if (CallVectorGetAt(vectorView, i, out var ptr) >= 0 && ptr != IntPtr.Zero)
                {
                    var name = ReadVoiceString(ptr, 6);
                    var id = ReadVoiceString(ptr, 7);
                    var lang = ReadVoiceString(ptr, 8);
                    candidates.Add((ptr, name, id, lang));
                }
            }

            var best = PickBestVoice(candidates, preset, language);
            if (best.Ptr != IntPtr.Zero)
            {
                if (CallPutVoice(synth, best.Ptr) >= 0)
                {
                    AddRef(best.Ptr);
                    chosenVoicePtr = best.Ptr;
                    return best.Lang;
                }
            }
            return language == AppLanguage.English ? "en-US" : "zh-CN";
        }
        finally
        {
            foreach (var c in candidates)
            {
                Release(c.Ptr);
            }
            Release(vectorView);
            Release(factory);
        }
    }

    private static (IntPtr Ptr, string Name, string Id, string Lang) PickBestVoice(
        List<(IntPtr Ptr, string Name, string Id, string Lang)> candidates,
        string? preset,
        AppLanguage language)
    {
        var targetLangPrefix = language == AppLanguage.English ? "en-" : "zh-";
        var matching = candidates
            .Where(c => c.Lang.StartsWith(targetLangPrefix, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matching.Count == 0)
        {
            return candidates.Count > 0 ? candidates[0] : default;
        }

        var key = (preset ?? string.Empty).Trim().ToLowerInvariant();
        string[] preferredKeywords = key switch
        {
            "onecore:kangkang" or "zh-cn-yunxineural" or "zh-cn-yunyangneural" =>
                new[] { "yunxi", "kangkang", "yunjian", "yaoyao", "huihui" },
            "onecore:yaoyao" or "zh-cn-xiaoyineural" or "zh-cn-liaoning-xiaobeineural" =>
                new[] { "xiaoyi", "yaoyao", "xiaoxiao", "huihui", "kangkang" },
            "onecore:huihui" or "zh-cn-xiaoxiaoneural" =>
                new[] { "xiaoxiao", "huihui", "yaoyao", "kangkang" },
            "onecore:auto" =>
                language == AppLanguage.English
                    ? new[] { "natural", "aria", "jenny", "guy", "zira", "david" }
                    : new[] { "natural", "yunxi", "xiaoxiao", "kangkang", "yaoyao", "huihui" },
            "onecore:en" or "en-us-jennyneural" or "en-us-arianeural" =>
                new[] { "natural", "aria", "jenny", "zira", "david" },
            "en-us-guyneural" =>
                new[] { "natural", "guy", "david", "mark", "zira" },
            _ => language == AppLanguage.English
                ? new[] { "natural", "zira", "david" }
                : new[] { "natural", "kangkang", "yaoyao", "huihui" }
        };

        foreach (var kw in preferredKeywords)
        {
            var found = matching.FirstOrDefault(c =>
                c.Name.Contains(kw, StringComparison.OrdinalIgnoreCase)
                || c.Id.Contains(kw, StringComparison.OrdinalIgnoreCase));
            if (found.Ptr != IntPtr.Zero)
            {
                return found;
            }
        }
        return matching[0];
    }

    private static byte[] ReadAllBytesFromStream(IntPtr streamObj, CancellationToken cancellationToken)
    {
        IntPtr ras = IntPtr.Zero;
        IntPtr inputStream = IntPtr.Zero;
        IntPtr bufferFactory = IntPtr.Zero;
        IntPtr bufferObj = IntPtr.Zero;
        IntPtr readOp = IntPtr.Zero;
        IntPtr resultBuffer = IntPtr.Zero;
        IntPtr byteAccess = IntPtr.Zero;
        try
        {
            Marshal.ThrowExceptionForHR(QueryInterface(streamObj, IidRandomAccessStream, out ras));
            Marshal.ThrowExceptionForHR(CallStreamGetSize(ras, out var totalSize));
            if (totalSize == 0 || totalSize > 32 * 1024 * 1024)
            {
                throw new InvalidOperationException($"Unexpected OneCore audio stream size: {totalSize}.");
            }

            Marshal.ThrowExceptionForHR(QueryInterface(streamObj, IidInputStream, out inputStream));
            Marshal.ThrowExceptionForHR(GetActivationFactory(BufferClass, IidBufferFactory, out bufferFactory));

            var capacity = (uint)totalSize;
            Marshal.ThrowExceptionForHR(CallBufferFactoryCreate(bufferFactory, capacity, out bufferObj));

            using var output = new MemoryStream((int)capacity);
            ulong remaining = totalSize;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var toRead = (uint)Math.Min(remaining, capacity);
                Marshal.ThrowExceptionForHR(CallInputStreamReadAsync(inputStream, bufferObj, toRead, 0, out readOp));
                WaitAsyncOperation(readOp, cancellationToken);
                Marshal.ThrowExceptionForHR(CallAsyncOpWithProgressGetResults(readOp, out resultBuffer));
                CloseAndRelease(readOp);
                readOp = IntPtr.Zero;

                if (resultBuffer == IntPtr.Zero)
                {
                    break;
                }

                Marshal.ThrowExceptionForHR(CallBufferGetLength(resultBuffer, out var bytesRead));
                if (bytesRead == 0)
                {
                    Release(resultBuffer);
                    resultBuffer = IntPtr.Zero;
                    break;
                }

                Marshal.ThrowExceptionForHR(QueryInterface(resultBuffer, IidBufferByteAccess, out byteAccess));
                Marshal.ThrowExceptionForHR(CallBufferByteAccess(byteAccess, out var rawPtr));
                var chunk = new byte[bytesRead];
                Marshal.Copy((IntPtr)rawPtr, chunk, 0, (int)bytesRead);
                output.Write(chunk, 0, chunk.Length);
                remaining = bytesRead >= remaining ? 0 : remaining - bytesRead;

                Release(byteAccess);
                byteAccess = IntPtr.Zero;
                Release(resultBuffer);
                resultBuffer = IntPtr.Zero;
            }

            return output.ToArray();
        }
        finally
        {
            Release(byteAccess);
            Release(resultBuffer);
            CloseAndRelease(readOp);
            Release(bufferObj);
            Release(bufferFactory);
            Release(inputStream);
            Release(ras);
        }
    }

    private static void WaitAsyncOperation(IntPtr asyncOp, CancellationToken cancellationToken)
    {
        IntPtr asyncInfo = IntPtr.Zero;
        try
        {
            Marshal.ThrowExceptionForHR(QueryInterface(asyncOp, IidAsyncInfo, out asyncInfo));
            var spin = new SpinWait();
            while (true)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    CallAsyncInfoCancel(asyncInfo);
                    cancellationToken.ThrowIfCancellationRequested();
                }

                Marshal.ThrowExceptionForHR(CallAsyncInfoGetStatus(asyncInfo, out var status));
                if (status == 1) // Completed
                {
                    return;
                }
                if (status == 2) // Canceled
                {
                    throw new OperationCanceledException(cancellationToken);
                }
                if (status == 3) // Error
                {
                    CallAsyncInfoGetErrorCode(asyncInfo, out var errHr);
                    Marshal.ThrowExceptionForHR(errHr < 0 ? errHr : unchecked((int)0x80004005));
                }

                if (spin.Count < 10)
                {
                    spin.SpinOnce();
                }
                else
                {
                    Thread.Sleep(2);
                }
            }
        }
        finally
        {
            Release(asyncInfo);
        }
    }

    private static void EnsureWinRtInitialized()
    {
        var hr = RoInitialize(1); // RO_INIT_MULTITHREADED
        // S_OK (0), S_FALSE (1), or RPC_E_CHANGED_MODE (0x80010106) are all fine.
        if (hr < 0 && hr != unchecked((int)0x80010106))
        {
            Marshal.ThrowExceptionForHR(hr);
        }
    }

    private static string ReadVoiceString(IntPtr voicePtr, int slot)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)GetVtableSlot(voicePtr, slot);
        if (fn(voicePtr, out var hstr) < 0 || hstr == IntPtr.Zero)
        {
            return string.Empty;
        }
        try
        {
            var raw = WindowsGetStringRawBuffer(hstr, out var len);
            return raw == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUni(raw, (int)len) ?? string.Empty;
        }
        finally
        {
            DeleteHString(hstr);
        }
    }

    private static int GetActivationFactory(string className, Guid iid, out IntPtr factory)
    {
        var hClass = CreateHString(className);
        try
        {
            return RoGetActivationFactory(hClass, ref iid, out factory);
        }
        finally
        {
            DeleteHString(hClass);
        }
    }

    private static int ActivateInstance(string className, out IntPtr instance)
    {
        var hClass = CreateHString(className);
        try
        {
            return RoActivateInstance(hClass, out instance);
        }
        finally
        {
            DeleteHString(hClass);
        }
    }

    private static IntPtr CreateHString(string value)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString(value, (uint)value.Length, out var hstr));
        return hstr;
    }

    private static void DeleteHString(IntPtr hstr)
    {
        if (hstr != IntPtr.Zero)
        {
            _ = WindowsDeleteString(hstr);
        }
    }

    private static void* GetVtableSlot(IntPtr obj, int slot)
    {
        var vtable = *(void***)obj;
        return vtable[slot];
    }

    private static int QueryInterface(IntPtr obj, Guid iid, out IntPtr result)
    {
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, out IntPtr, int>)GetVtableSlot(obj, 0);
        return fn(obj, &iid, out result);
    }

    private static void AddRef(IntPtr obj)
    {
        if (obj != IntPtr.Zero)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint>)GetVtableSlot(obj, 1);
            _ = fn(obj);
        }
    }

    private static void Release(IntPtr obj)
    {
        if (obj != IntPtr.Zero)
        {
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint>)GetVtableSlot(obj, 2);
            _ = fn(obj);
        }
    }

    private static void CloseAndRelease(IntPtr obj)
    {
        if (obj == IntPtr.Zero)
        {
            return;
        }
        if (QueryInterface(obj, IidClosable, out var closable) >= 0 && closable != IntPtr.Zero)
        {
            try
            {
                var closeFn = (delegate* unmanaged[Stdcall]<IntPtr, int>)GetVtableSlot(closable, 6);
                _ = closeFn(closable);
            }
            finally
            {
                Release(closable);
            }
        }
        Release(obj);
    }

    private static int CallGetAllVoices(IntPtr factory, out IntPtr vectorView) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)GetVtableSlot(factory, 6))(factory, out vectorView);

    private static int CallVectorGetAt(IntPtr vectorView, uint index, out IntPtr item) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)GetVtableSlot(vectorView, 6))(vectorView, index, out item);

    private static int CallVectorSize(IntPtr vectorView, out uint size) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, out uint, int>)GetVtableSlot(vectorView, 7))(vectorView, out size);

    private static int CallSynthesizeSsmlToStreamAsync(IntPtr synth, IntPtr hSsml, out IntPtr asyncOp) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, out IntPtr, int>)GetVtableSlot(synth, 7))(synth, hSsml, out asyncOp);

    private static int CallPutVoice(IntPtr synth, IntPtr voiceInfo) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)GetVtableSlot(synth, 8))(synth, voiceInfo);

    private static int CallAsyncOpGetResults(IntPtr asyncOp, out IntPtr result) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)GetVtableSlot(asyncOp, 8))(asyncOp, out result);

    private static int CallAsyncOpWithProgressGetResults(IntPtr asyncOp, out IntPtr result) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)GetVtableSlot(asyncOp, 10))(asyncOp, out result);

    private static int CallAsyncInfoGetStatus(IntPtr asyncInfo, out int status) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, out int, int>)GetVtableSlot(asyncInfo, 7))(asyncInfo, out status);

    private static int CallAsyncInfoGetErrorCode(IntPtr asyncInfo, out int errorCode) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, out int, int>)GetVtableSlot(asyncInfo, 8))(asyncInfo, out errorCode);

    private static void CallAsyncInfoCancel(IntPtr asyncInfo) =>
        _ = ((delegate* unmanaged[Stdcall]<IntPtr, int>)GetVtableSlot(asyncInfo, 9))(asyncInfo);

    private static int CallStreamGetSize(IntPtr ras, out ulong size) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, out ulong, int>)GetVtableSlot(ras, 6))(ras, out size);

    private static int CallInputStreamReadAsync(IntPtr inputStream, IntPtr buffer, uint count, uint options, out IntPtr asyncOp) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, out IntPtr, int>)GetVtableSlot(inputStream, 6))(inputStream, buffer, count, options, out asyncOp);

    private static int CallBufferFactoryCreate(IntPtr factory, uint capacity, out IntPtr buffer) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)GetVtableSlot(factory, 6))(factory, capacity, out buffer);

    private static int CallBufferGetLength(IntPtr buffer, out uint length) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, out uint, int>)GetVtableSlot(buffer, 7))(buffer, out length);

    private static int CallBufferByteAccess(IntPtr byteAccess, out byte* value) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, out byte*, int>)GetVtableSlot(byteAccess, 3))(byteAccess, out value);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoInitialize(int initType);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoActivateInstance(IntPtr activatableClassId, out IntPtr instance);

    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string sourceString, uint length, out IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);
}

public sealed record InstalledOneCoreVoice(string DisplayName, string Id, string Language);
