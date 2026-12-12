using static KeelMatrix.ImageMetadataFilter.Operation;
using static KeelMatrix.ImageMetadataFilter.ImageFilterFailure;

namespace KeelMatrix.ImageMetadataFilter;

internal sealed class JpegHeaders
{
    private readonly Dictionary<byte, Component> components = new();
    private readonly byte[] quant = new byte[4 * 64];
    private readonly int[] quantRevision = new int[4];
    private bool hasWideDefinition;
    private readonly bool[,] huffman = new bool[2, 4];
    private bool progressive;
    internal int Components => components.Count;
    internal int RestartInterval { get; private set; }
    internal bool Complete => components.Count > 0 && components.Values.All(c => c.Bits[0] >= 0);
    private sealed class Component(int order, int table, int samples)
    {
        internal readonly int Order = order, Table = table, Samples = samples;
        internal int FirstQuantRevision;
        internal readonly int[] Bits = Enumerable.Repeat(-1, 64).ToArray();
    }

    internal void Header(int code, byte[] d, int length, bool jfif)
    {
        if (code == 0xdd)
        {
            Require(length == 2);
            RestartInterval = d[0] * 256 + d[1];
        }
        else if (code == 0xdb) Quantization(d, length);
        else if (code == 0xc4) Huffman(d, length);
        else
        {
            Require(components.Count == 0 && length >= 6);
            progressive = code == 0xc2;
            Require(d[0] == 8 || progressive && d[0] == 12);
            Require(d[5] > 0 && (d[3] | d[4]) != 0 && length == 6 + 3 * d[5]);
            for (int p = 6; p < length; p += 3)
            {
                int h = d[p + 1] >> 4, v = d[p + 1] & 15;
                Require(h is >= 1 and <= 4 && v is >= 1 and <= 4 && d[p + 2] <= 3 && !components.ContainsKey(d[p]));
                components.Add(d[p], new(components.Count, d[p + 2], h * v));
            }
            Require(d[0] == 8 && (d[1] | d[2]) != 0 && d[5] is 1 or 3, UnsupportedFeature);
            Require(!jfif || components.All(component => component.Key == component.Value.Order + 1));
            Require(!hasWideDefinition);
            if (!progressive)
                for (int cls = 0; cls < 2; cls++) Require(!huffman[cls, 2] && !huffman[cls, 3]);
        }
    }

    private void Quantization(byte[] d, int length)
    {
        Require(length > 0);
        for (int p = 0; p < length;)
        {
            int spec = d[p++], table = spec & 15, precision = spec >> 4;
            Require(table < 4 && precision <= 1 && length - p >= 64 * (precision + 1));
            hasWideDefinition |= precision == 1;
            Require(components.Count == 0 || precision == 0);
            int start = table * 64;
            bool changed = false;
            for (int i = 0; i < 64; i++)
            {
                int value = d[p++];
                if (precision == 1) value = value * 256 + d[p++];
                Require(value > 0);
                if (precision == 0 && quant[start + i] != value)
                {
                    changed = true;
                    quant[start + i] = (byte)value;
                }
            }
            // Zero is invalid, so the first definition always starts a revision.
            if (changed) quantRevision[table]++;
        }
    }

    private void Huffman(byte[] d, int length)
    {
        Require(length > 0);
        for (int p = 0; p < length;)
        {
            Require(length - p >= 17);
            int spec = d[p++], cls = spec >> 4, table = spec & 15;
            Require(cls < 2 && table < 4 && (components.Count == 0 || progressive || table < 2));
            int count = 0, available = 1;
            for (int i = 0; i < 16; i++)
            {
                int n = d[p++];
                available = 2 * available - n;
                Require(available > 0);
                count += n;
            }
            Require(count is >= 1 and <= 256 && count <= length - p);
            for (int i = 0; i < count; i++)
            {
                int symbol = d[p++];
                Require(cls == 0 ? symbol <= 11 : (symbol & 15) <= 10);
            }
            huffman[cls, table] = true;
        }
    }

    internal void Scan(byte[] d, int length)
    {
        Require(length >= 6 && d[0] >= 1 && d[0] <= components.Count && length == 4 + 2 * d[0]);
        int first = d[length - 3], last = d[length - 2], approx = d[length - 1];
        int high = approx >> 4, low = approx & 15;
        if (progressive)
        {
            Require(first <= last && last <= 63 && (first == 0 ? last == 0 : d[0] == 1));
            Require(high <= 13 && low <= 13 && (high == 0 || high == low + 1));
        }
        else Require(first == 0 && last == 63 && approx == 0);
        int samples = 0;
        int previous = -1;
        for (int p = 1; p <= d[0] * 2; p += 2)
        {
            Require(components.TryGetValue(d[p], out var c) && c.Order > previous);
            previous = c!.Order;
            int revision = quantRevision[c.Table];
            Require(revision != 0 && (c.FirstQuantRevision == 0 || c.FirstQuantRevision == revision));
            c.FirstQuantRevision = revision;
            samples += c.Samples;
            int dc = d[p + 1] >> 4, ac = d[p + 1] & 15;
            Require(dc <= (progressive ? 3 : 1) && ac <= (progressive ? 3 : 1));
            if (!progressive || first == 0 && high == 0) Require(huffman[0, dc]);
            if (!progressive || first > 0) Require(huffman[1, ac]);
            if (progressive) Require(first == 0 ? ac == 0 : dc == 0 && c.Bits[0] >= 0);
            for (int k = first; k <= last; k++)
            {
                Require(high == 0 ? c.Bits[k] < 0 : c.Bits[k] == high);
                c.Bits[k] = low;
            }
        }
        Require(d[0] == 1 || samples <= 10);
    }
}
