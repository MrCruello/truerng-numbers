using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace TrueRng.Core.Audio;

/// <summary>
/// A small FLAC (RFC 9639) encoder for 16-bit noise. Samples are coded without prediction,
/// which cannot help with white noise. The stream must be seekable: the header is completed last.
/// </summary>
public sealed class FlacWriter : IDisposable
{
    public const int BlockSize = 4096;
    private const int MaxRiceParameter = 14;   // 15 is an escape code
    private static readonly byte[] Crc8 = [.. Enumerable.Range(0, 256).Select(i => (byte)CrcEntry(i, 8, 0x07))];
    private static readonly ushort[] Crc16 = [.. Enumerable.Range(0, 256).Select(i => (ushort)CrcEntry(i, 16, 0x8005))];

    private readonly Stream _file;
    private readonly long _start;
    private readonly int _rate, _channels;
    private readonly IncrementalHash _md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
    private readonly byte[] _block;
    private readonly BitBuffer _bits = new();
    private int _filled, _minFrame = int.MaxValue, _maxFrame;
    private uint _frameNumber;
    private long _totalFrames;

    public FlacWriter(Stream file, int sampleRate, int channels)
    {
        (_file, _start, _rate, _channels) = (file, file.Position, sampleRate, channels);
        _block = new byte[BlockSize * channels * 2];
        WriteHeader(new byte[16]);
    }

    /// <summary>Adds interleaved little-endian 16-bit samples.</summary>
    public void Write(ReadOnlySpan<byte> pcm)
    {
        _md5.AppendData(pcm);
        while (pcm.Length > 0)
        {
            int n = Math.Min(pcm.Length, _block.Length - _filled);
            pcm[..n].CopyTo(_block.AsSpan(_filled));
            _filled += n;
            pcm = pcm[n..];
            if (_filled == _block.Length) WriteFrame();
        }
    }

    /// <summary>Writes the last block and completes the header.</summary>
    public void Finish()
    {
        if (_filled > 0) WriteFrame();
        long end = _file.Position;
        _file.Position = _start;
        WriteHeader(_md5.GetHashAndReset());
        _file.Position = end;
    }

    public void Dispose() => _md5.Dispose();

    private void WriteHeader(byte[] md5)
    {
        _bits.Clear();
        _bits.Put(0x664C6143, 32);             // "fLaC"
        _bits.Put(0x80, 8);                    // the only metadata block: STREAMINFO
        _bits.Put(34, 24);
        _bits.Put(BlockSize, 16);
        _bits.Put(BlockSize, 16);
        _bits.Put(_maxFrame == 0 ? 0 : (uint)_minFrame, 24);
        _bits.Put((uint)_maxFrame, 24);
        _bits.Put((uint)_rate, 20);
        _bits.Put((uint)_channels - 1, 3);
        _bits.Put(16 - 1, 5);
        _bits.Put((uint)(_totalFrames >> 32), 4);
        _bits.Put((uint)_totalFrames, 32);
        foreach (byte b in md5) _bits.Put(b, 8);
        _file.Write(_bits.Bytes);
    }

    private void WriteFrame()
    {
        int count = _filled / (2 * _channels);
        int rateCode = _rate switch
        {
            88200 => 1, 8000 => 4, 16000 => 5, 22050 => 6, 24000 => 7, 32000 => 8, 44100 => 9, 48000 => 10, 96000 => 11,
            _ => 13,   // given in Hz at the end of the header
        };
        _bits.Clear();
        _bits.Put(0xFFF8, 16);                 // sync code, fixed block size
        _bits.Put(count == BlockSize ? 12u : 7u, 4);
        _bits.Put((uint)rateCode, 4);
        _bits.Put((uint)_channels - 1, 4);     // independent channels
        _bits.Put(4, 3);                       // 16 bits per sample
        _bits.Put(0, 1);
        PutFrameNumber(_frameNumber++);
        if (count != BlockSize) _bits.Put((uint)count - 1, 16);
        if (rateCode == 13) _bits.Put((uint)_rate, 16);
        byte crc8 = 0;
        foreach (byte b in _bits.Bytes) crc8 = Crc8[crc8 ^ b];
        _bits.Put(crc8, 8);

        Span<short> samples = stackalloc short[count];
        for (int c = 0; c < _channels; c++)
        {
            for (int i = 0; i < count; i++) samples[i] = BinaryPrimitives.ReadInt16LittleEndian(_block.AsSpan((i * _channels + c) * 2));
            PutSubframe(samples);
        }
        _bits.Align();
        ushort crc16 = 0;
        foreach (byte b in _bits.Bytes) crc16 = (ushort)((crc16 << 8) ^ Crc16[(crc16 >> 8) ^ b]);
        _bits.Put(crc16, 16);

        _file.Write(_bits.Bytes);
        (_minFrame, _maxFrame) = (Math.Min(_minFrame, _bits.Bytes.Length), Math.Max(_maxFrame, _bits.Bytes.Length));
        _totalFrames += count;
        _filled = 0;
    }

    private void PutSubframe(ReadOnlySpan<short> samples)
    {
        if (samples.IndexOfAnyExcept(samples[0]) < 0)
        {
            _bits.Put(0b0_000000_0, 8);        // constant
            _bits.Put((ushort)samples[0], 16);
            return;
        }
        int best = -1;
        long bestBits = 16L * samples.Length;
        for (int k = 0; k <= MaxRiceParameter; k++)
        {
            long bits = 10 + (long)(k + 1) * samples.Length;
            foreach (short s in samples) bits += Fold(s) >> k;
            if (bits < bestBits) (best, bestBits) = (k, bits);
        }
        if (best < 0)
        {
            _bits.Put(0b0_000001_0, 8);        // verbatim
            foreach (short s in samples) _bits.Put((ushort)s, 16);
            return;
        }
        _bits.Put(0b0_001000_0, 8);            // fixed predictor of order 0: the samples are the residual
        _bits.Put(0, 2 + 4);                   // Rice coding with 4-bit parameters, one partition
        _bits.Put((uint)best, 4);
        foreach (short s in samples)
        {
            uint v = Fold(s);
            for (uint q = v >> best; q > 0; q--) _bits.Put(0, 1);
            _bits.Put((1u << best) | (v & ((1u << best) - 1)), best + 1);
        }
    }

    /// <summary>Maps 0, -1, 1, -2, … to 0, 1, 2, 3, …</summary>
    private static uint Fold(short s) => (uint)((s << 1) ^ (s >> 15));

    /// <summary>Frame numbers use UTF-8's variable-length scheme, extended to 36 bits.</summary>
    private void PutFrameNumber(uint n)
    {
        if (n < 0x80) { _bits.Put(n, 8); return; }
        int bits = 32 - BitOperations.LeadingZeroCount(n), extra = 1;
        while (bits > 6 * extra + (6 - extra)) extra++;
        _bits.Put((0xFFu << (7 - extra)) & 0xFF | (n >> (6 * extra)), 8);
        for (int i = extra - 1; i >= 0; i--) _bits.Put(0x80 | ((n >> (6 * i)) & 0x3F), 8);
    }

    private static int CrcEntry(int value, int width, int polynomial)
    {
        int crc = value << (width - 8);
        for (int i = 0; i < 8; i++) crc = (crc & (1 << (width - 1))) != 0 ? (crc << 1) ^ polynomial : crc << 1;
        return crc & ((1 << width) - 1);
    }

    /// <summary>Collects bits, most significant first.</summary>
    private sealed class BitBuffer
    {
        private byte[] _data = new byte[1 << 15];
        private int _length, _pending;
        private ulong _acc;

        public ReadOnlySpan<byte> Bytes => _data.AsSpan(0, _length);
        public void Clear() => (_length, _pending, _acc) = (0, 0, 0);
        public void Align() { if (_pending > 0) Put(0, 8 - _pending); }

        public void Put(uint value, int bits)
        {
            _acc = (_acc << bits) | value;
            _pending += bits;
            while (_pending >= 8)
            {
                if (_length == _data.Length) Array.Resize(ref _data, _length * 2);
                _data[_length++] = (byte)(_acc >> (_pending -= 8));
            }
        }
    }
}
