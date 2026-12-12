using NAudio.Wave;

namespace RiftLens.Services;

/// <summary>
/// Generates a brief, gentle in-memory PCM chime (no external audio assets)
/// played before urgent warnings so players immediately distinguish urgent danger
/// callouts from ordinary chat without harsh beeps.
/// </summary>
internal static class AudioCueGenerator
{
    private const int SampleRate = 24_000;
    private static readonly Lazy<byte[]> UrgentChimePcm = new(BuildUrgentChimePcm);

    public static void PlayUrgentChime(int deviceNumber, int speechVolumePercent)
    {
        if (speechVolumePercent <= 0)
        {
            return;
        }

        try
        {
            var pcm = UrgentChimePcm.Value;
            using var stream = new MemoryStream(pcm, writable: false);
            using var raw = new RawSourceWaveStream(stream, new WaveFormat(SampleRate, 16, 1));
            using var done = new ManualResetEventSlim(false);
            var safeDevice = deviceNumber >= 0 && deviceNumber < WaveOut.DeviceCount ? deviceNumber : -1;
            using var player = new WaveOutEvent
            {
                DeviceNumber = safeDevice,
                Volume = Math.Clamp((speechVolumePercent / 100f) * 0.38f, 0.04f, 0.45f)
            };
            player.PlaybackStopped += (_, _) => done.Set();
            player.Init(raw);
            player.Play();
            done.Wait(220);
        }
        catch
        {
            // Never block or fail narration if the audio device rejects a cue.
        }
    }

    private static byte[] BuildUrgentChimePcm()
    {
        // Two gentle warm sine notes: E5 (659 Hz, 42ms) -> A5 (880 Hz, 58ms) with Hann envelope.
        var samples1 = (int)(SampleRate * 0.042);
        var samples2 = (int)(SampleRate * 0.058);
        var total = samples1 + samples2;
        var bytes = new byte[total * 2];
        WriteTone(bytes, 0, samples1, 659.25, 0.55);
        WriteTone(bytes, samples1, samples2, 880.0, 0.62);
        return bytes;
    }

    private static void WriteTone(byte[] destination, int startSample, int count, double freqHz, double gain)
    {
        for (var i = 0; i < count; i++)
        {
            var envelope = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / Math.Max(1, count - 1)));
            var sample = Math.Sin(2.0 * Math.PI * freqHz * i / SampleRate) * envelope * gain;
            var pcm16 = (short)Math.Clamp((int)Math.Round(sample * short.MaxValue), short.MinValue, short.MaxValue);
            var byteOffset = (startSample + i) * 2;
            destination[byteOffset] = (byte)(pcm16 & 0xFF);
            destination[byteOffset + 1] = (byte)((pcm16 >> 8) & 0xFF);
        }
    }
}
