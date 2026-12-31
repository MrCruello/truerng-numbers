using System.Buffers.Binary;
using System.Text;
using GroovyCodecs.Mp3;
using GroovyCodecs.Types;
using TrueRng.Core.Entropy;
using TrueRng.Core.Generators;

namespace TrueRng.Core.Audio;

public enum NoiseShape { Uniform, Gaussian }
public enum NoiseFormat { Wav, Flac, Mp3 }

/// <param name="Volume">Peak level, from just above 0 to 1.</param>
public sealed record NoiseSettings(TimeSpan Length, int SampleRate = 44100, int Channels = 1, double Volume = 0.5,
    NoiseShape Shape = NoiseShape.Uniform, NoiseFormat Format = NoiseFormat.Wav, int Mp3Kbps = 192)
{
    public static readonly int[] SampleRates = [8000, 11025, 16000, 22050, 32000, 44100, 48000, 88200, 96000];
    public static readonly int[] Mp3SampleRates = [32000, 44100, 48000];
    public static readonly int[] Mp3Bitrates = [128, 160, 192, 224, 256, 320];

    public long Frames => (long)Math.Round(Length.TotalSeconds * SampleRate);
    public long WavBytes => 44 + Frames * Channels * 2;
    /// <summary>Random bits consumed.</summary>
    public long EntropyBits => Frames * Channels * (Shape == NoiseShape.Uniform ? 16 : 32);

    public void Validate()
    {
        if (Length <= TimeSpan.Zero || Length > TimeSpan.FromHours(24)) throw new SettingException("Length must be more than zero and at most 24 hours.");
        if (Frames < 1) throw new SettingException("That length is shorter than one sample.");
        if (!SampleRates.Contains(SampleRate)) throw new SettingException($"Sample rate must be one of {string.Join(", ", SampleRates)} Hz.");
        if (Channels is not (1 or 2)) throw new SettingException("Channels must be 1 or 2.");
        if (!(Volume > 0 && Volume <= 1)) throw new SettingException("Volume must be above 0% and at most 100%.");
        if (Format == NoiseFormat.Mp3 && !Mp3SampleRates.Contains(SampleRate)) throw new SettingException("For MP3, use 32000, 44100 or 48000 Hz. WAV and FLAC support every rate.");
        if (Format == NoiseFormat.Mp3 && !Mp3Bitrates.Contains(Mp3Kbps)) throw new SettingException($"MP3 bitrate must be one of {string.Join(", ", Mp3Bitrates)} kbps.");
        if (Format == NoiseFormat.Wav && WavBytes > uint.MaxValue) throw new SettingException("That would exceed the 4 GB limit of a WAV file. Use FLAC, a shorter length or a lower rate.");
    }
}

public static class WhiteNoise
{
    /// <summary>Half the 400,000 bits/s the vendor states, as half is credited as entropy. Used until this stick's speed is known.</summary>
    public const double TypicalBitsPerSecond = 200_000;

    public static TimeSpan Estimate(NoiseSettings s, double bitsPerSecond) =>
        TimeSpan.FromSeconds(s.EntropyBits / (bitsPerSecond > 0 ? bitsPerSecond : TypicalBitsPerSecond));

    /// <summary>Writes the file. A cancelled or failed run leaves nothing behind.</summary>
    public static void Write(IRandomSource source, NoiseSettings s, string path, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        s.Validate();
        string part = path + ".part";
        try
        {
            using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                switch (s.Format)
                {
                    case NoiseFormat.Mp3: WriteMp3(source, s, file, progress, ct); break;
                    case NoiseFormat.Flac: WriteFlac(source, s, file, progress, ct); break;
                    default: WriteWav(source, s, file, progress, ct); break;
                }
            }
            File.Move(part, path, overwrite: true);
        }
        catch
        {
            File.Delete(part);
            throw;
        }
    }

    private static void WriteWav(IRandomSource source, NoiseSettings s, Stream file, IProgress<double>? progress, CancellationToken ct)
    {
        uint dataBytes = (uint)(s.WavBytes - 44);
        using (var w = new BinaryWriter(file, Encoding.ASCII, leaveOpen: true))
        {
            w.Write("RIFF"u8); w.Write(36 + dataBytes); w.Write("WAVEfmt "u8); w.Write(16);
            w.Write((short)1); w.Write((short)s.Channels); w.Write(s.SampleRate); w.Write(s.SampleRate * s.Channels * 2);
            w.Write((short)(s.Channels * 2)); w.Write((short)16); w.Write("data"u8); w.Write(dataBytes);
        }
        foreach (byte[] pcm in Samples(source, s, s.Frames, progress, ct)) file.Write(pcm);
    }

    private static void WriteFlac(IRandomSource source, NoiseSettings s, Stream file, IProgress<double>? progress, CancellationToken ct)
    {
        using var flac = new FlacWriter(file, s.SampleRate, s.Channels);
        foreach (byte[] pcm in Samples(source, s, s.Frames, progress, ct)) flac.Write(pcm);
        flac.Finish();
    }

    private static void WriteMp3(IRandomSource source, NoiseSettings s, Stream file, IProgress<double>? progress, CancellationToken ct)
    {
        var format = new AudioFormat
        {
            SampleRate = s.SampleRate, Channels = (short)s.Channels, BitsPerSample = 16, BigEndian = false,
            BlockAlign = (short)(s.Channels * 2), AverageBytesPerSecond = s.SampleRate * s.Channels * 2,
        };
        // Plain stereo: the channels are independent noise, so joint stereo has nothing to share.
        var encoder = new Mp3Encoder(format, s.Mp3Kbps, s.Channels == 1 ? Mp3Encoder.CHANNEL_MODE_MONO : Mp3Encoder.CHANNEL_MODE_STEREO,
            Mp3Encoder.QUALITY_MIDDLE, false);
        try
        {
            byte[] output = new byte[Math.Max(encoder.MP3BufferSize, 1 << 16)];
            int max = encoder.PCMBufferSize;
            foreach (byte[] pcm in Samples(source, s, s.Frames, progress, ct))
                for (int at = 0; at < pcm.Length; at += max)
                    file.Write(output, 0, encoder.EncodeBuffer(pcm, at, Math.Min(max, pcm.Length - at), output));
            file.Write(output, 0, encoder.EncodeFinish(output));
        }
        finally { encoder.Close(); }
    }

    private static IEnumerable<byte[]> Samples(IRandomSource source, NoiseSettings s, long frames, IProgress<double>? progress, CancellationToken ct)
    {
        long total = frames * s.Channels, done = 0;
        var random = new byte[4096 * (s.Shape == NoiseShape.Uniform ? 2 : 4)];
        while (done < total)
        {
            ct.ThrowIfCancellationRequested();
            int n = (int)Math.Min(4096, total - done);
            source.Fill(random, ct);
            var pcm = new byte[n * 2];
            for (int i = 0; i < n; i++)
            {
                double v;
                if (s.Shape == NoiseShape.Uniform)
                    v = BinaryPrimitives.ReadInt16LittleEndian(random.AsSpan(i * 2));
                else
                {
                    int pair = i / 2 * 8;
                    var (a, b) = Numbers.GaussianPair((BinaryPrimitives.ReadUInt32LittleEndian(random.AsSpan(pair)) + 1.0) / 4294967296.0,
                        BinaryPrimitives.ReadUInt32LittleEndian(random.AsSpan(pair + 4)) / 4294967296.0);
                    v = (i % 2 == 0 ? a : b) * 32767 / 4;   // the peak is 4 standard deviations
                }
                short sample = (short)Math.Clamp(Math.Round(v * s.Volume), short.MinValue, short.MaxValue);
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2), sample);
            }
            yield return pcm;
            done += n;
            progress?.Report((double)done / total);
        }
    }
}
