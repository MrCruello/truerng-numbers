using System.Security.Cryptography;

namespace TrueRng.Tests;

/// <summary>Decodes the subset of FLAC the app writes, checking every checksum on the way.</summary>
internal static class FlacReader
{
    public static byte[] Decode(byte[] f, int rate, int channels, long frames)
    {
        int bit = 0;
        long Get(int n) { long v = 0; for (; n > 0; n--, bit++) v = (v << 1) | (long)((f[bit / 8] >> (7 - bit % 8)) & 1); return v; }
        int Crc(int from, int to, int width, int poly)
        {
            int crc = 0;
            for (int i = from; i < to; i++)
            {
                crc ^= f[i] << (width - 8);
                for (int k = 0; k < 8; k++) crc = (crc >> (width - 1) & 1) != 0 ? (crc << 1) ^ poly : crc << 1;
            }
            return crc & ((1 << width) - 1);
        }

        Assert.Equal(0x664C6143, Get(32));
        Assert.Equal((0x80L << 24) | 34, Get(32));
        Assert.Equal((4096, 4096), (Get(16), Get(16)));
        long minFrame = Get(24), maxFrame = Get(24);
        Assert.Equal((rate, channels - 1, 15, frames), (Get(20), Get(3), Get(5), Get(36)));
        byte[] md5 = f[(bit / 8)..(bit / 8 + 16)];
        bit += 128;

        var pcm = new List<byte>();
        for (int number = 0; bit < f.Length * 8; number++)
        {
            int start = bit / 8;
            Assert.Equal(0xFFF8, Get(16));
            long sizeCode = Get(4), rateCode = Get(4);
            Assert.Equal((channels - 1, 4, 0), (Get(4), Get(3), Get(1)));
            long n = Get(8);
            if (n >= 0x80)
            {
                int extra = 0;
                while ((n & (0x40 >> extra)) != 0) extra++;
                n &= 0x3F >> extra;
                for (; extra > 0; extra--) { Assert.Equal(2, Get(2)); n = (n << 6) | Get(6); }
            }
            Assert.Equal(number, n);
            int count = sizeCode == 12 ? 4096 : (int)Get(16) + 1;
            Assert.Equal(rate, rateCode == 13 ? Get(16) : new long[] { 0, 88200, 176400, 192000, 8000, 16000, 22050, 24000, 32000, 44100, 48000, 96000 }[rateCode]);
            Assert.Equal(Crc(start, bit / 8, 8, 0x07), Get(8));
            var block = new short[channels][];
            for (int c = 0; c < channels; c++)
            {
                block[c] = new short[count];
                long type = Get(8);
                if (type == 0) Array.Fill(block[c], (short)Get(16));
                else if (type == 2) for (int i = 0; i < count; i++) block[c][i] = (short)Get(16);
                else
                {
                    Assert.Equal((16, 0), (type, Get(6)));
                    int k = (int)Get(4);
                    Assert.InRange(k, 0, 14);
                    for (int i = 0; i < count; i++)
                    {
                        long q = 0;
                        while (Get(1) == 0) q++;
                        long v = (q << k) | Get(k);
                        block[c][i] = (short)((v >> 1) ^ -(v & 1));
                    }
                }
            }
            bit = (bit + 7) / 8 * 8;
            Assert.Equal(Crc(start, bit / 8, 16, 0x8005), Get(16));
            Assert.InRange(bit / 8 - start, minFrame, maxFrame);
            for (int i = 0; i < count; i++) for (int c = 0; c < channels; c++) pcm.AddRange(BitConverter.GetBytes(block[c][i]));
        }
        Assert.Equal(md5, MD5.HashData(pcm.ToArray()));
        return [.. pcm];
    }
}
