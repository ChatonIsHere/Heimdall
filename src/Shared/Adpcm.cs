using System;

namespace Heimdall;

// IMA ADPCM: 16-bit samples in 4 bits each. Every chunk starts with its own predictor and step index (3 bytes), so
// chunks decode on their own.
internal static class Adpcm
{
    private static readonly int[] Steps =
    {
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97,
        107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796,
        876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428,
        4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350,
        22385, 24623, 27086, 29794, 32767,
    };

    private static readonly int[] IndexShift = { -1, -1, -1, -1, 2, 4, 6, 8 };

    public const int Header = 3;

    public static int EncodedSize(int samples) => Header + (samples + 1) / 2;

    public static int SamplesIn(int bytes) => (bytes - Header) * 2;

    // Encodes samples[offset..offset+count) into a new chunk. state carries the predictor between chunks, so the
    // next chunk starts where this one ended.
    public static byte[] Encode(short[] samples, int offset, int count, ref int predictor, ref int index)
    {
        var data = new byte[EncodedSize(count)];
        data[0] = (byte)(predictor & 0xFF);
        data[1] = (byte)((predictor >> 8) & 0xFF);
        data[2] = (byte)index;
        for (int i = 0; i < count; i++)
        {
            int step = Steps[index];
            int diff = samples[offset + i] - predictor;
            int code = 0;
            if (diff < 0)
            {
                code = 8;
                diff = -diff;
            }
            int delta = step >> 3;
            if (diff >= step) { code |= 4; diff -= step; delta += step; }
            step >>= 1;
            if (diff >= step) { code |= 2; diff -= step; delta += step; }
            step >>= 1;
            if (diff >= step) { code |= 1; delta += step; }
            predictor += (code & 8) != 0 ? -delta : delta;
            predictor = Math.Max(short.MinValue, Math.Min(short.MaxValue, predictor));
            index = Math.Max(0, Math.Min(88, index + IndexShift[code & 7]));
            if ((i & 1) == 0) data[Header + i / 2] = (byte)code;
            else data[Header + i / 2] |= (byte)(code << 4);
        }
        return data;
    }

    // Decodes a chunk into output (which must hold SamplesIn(data.Length) samples), as floats from -1 to 1.
    private static short[] _pcm = new short[0];

    public static int Decode(byte[] data, int length, float[] output)
    {
        if (_pcm.Length < SamplesIn(length)) _pcm = new short[SamplesIn(length)];
        var pcm = _pcm;
        int n = Decode(data, length, pcm);
        for (int i = 0; i < n; i++) output[i] = pcm[i] / 32768f;
        return n;
    }

    public static int Decode(byte[] data, int length, short[] output)
    {
        if (length < Header) return 0;
        int predictor = (short)(data[0] | (data[1] << 8));
        int index = Math.Min(88, (int)data[2]);
        int n = SamplesIn(length);
        for (int i = 0; i < n; i++)
        {
            int code = (i & 1) == 0 ? data[Header + i / 2] & 0x0F : data[Header + i / 2] >> 4;
            int step = Steps[index];
            int delta = step >> 3;
            if ((code & 4) != 0) delta += step;
            if ((code & 2) != 0) delta += step >> 1;
            if ((code & 1) != 0) delta += step >> 2;
            predictor += (code & 8) != 0 ? -delta : delta;
            predictor = Math.Max(short.MinValue, Math.Min(short.MaxValue, predictor));
            index = Math.Max(0, Math.Min(88, index + IndexShift[code & 7]));
            output[i] = (short)predictor;
        }
        return n;
    }
}
