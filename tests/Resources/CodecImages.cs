using System.Buffers.Binary;

// Add legal table definitions to real entropy, padding only with marker fill.
// Progressive changes target unused tables, never the quantizer of a scanned component.
internal static class CodecImages
{
    internal static IEnumerable<(string Name, byte[] Bytes)> Series(string fixtures, int size)
    {
        var baseline = Bare(fixtures, "base.jpg");
        var progressive = Bare(fixtures, "progressive.jpg");
        var quant = Definition(baseline, 0xdb);
        var dc = Definition(baseline, 0xc4);
        byte[] interval = [0, 0];
        var denseQ = Segment(0xdb, quant, 1000);
        var denseH = Segment(0xc4, dc, 2241);
        var q = Segment(0xdb, quant);
        var h = Segment(0xc4, dc);
        var r = Segment(0xdd, interval);
        foreach (var (name, segment) in new[] { ("dense-DQT", denseQ), ("dense-DHT", denseH) })
            yield return (name, Insert(baseline, 2, size, [segment], (size - baseline.Length) / segment.Length));
        foreach (var (name, segment) in new[] { ("single-DQT", q), ("single-DHT", h), ("DRI", r) })
            yield return (name, Insert(baseline, 2, size, [segment], 8192));

        // Vary table contents, including the last coefficient and two DC symbols.
        var changedQ = (byte[])quant.Clone();
        changedQ[^1]++;
        var changedH = (byte[])dc.Clone();
        (changedH[^1], changedH[^2]) = (changedH[^2], changedH[^1]);
        byte[] nonzero = Segment(0xdd, [0, 1]);
        // Alternate active tables before the originals replace them. Combine
        // dense segments and single headers at exactly 10,000 containers.
        var pair = new[] { Segment(0xdb, quant, 1000, changedQ), Segment(0xc4, dc, 2241, changedH) };
        const int extra = 10000 - 10;
        int pairs = (size - baseline.Length - extra * r.Length) / (pair[0].Length + pair[1].Length);
        var headers = new byte[extra][];
        for (int i = 0; i < headers.Length; i++)
            headers[i] = i < pairs * 2 ? pair[i % 2] : i % 2 == 0 ? nonzero : r;
        yield return ("mixed-limit", Insert(baseline, 2, size, headers, extra));

        // Insert between the first scan and the first AC table.
        int scan = progressive.AsSpan().IndexOf(stackalloc byte[] { 255, 218 });
        int between = scan + progressive.AsSpan(scan).IndexOf(stackalloc byte[] { 255, 196 });
        quant[0] = dc[0] = changedQ[0] = changedH[0] = 3;
        byte[][] mixed = [Segment(0xdb, quant), Segment(0xc4, dc), nonzero,
                          Segment(0xdb, changedQ), Segment(0xc4, changedH), r];
        yield return ("between-single", Insert(progressive, between, size, mixed, 9972));
        byte[][] dense = [Segment(0xdb, quant, 1000, changedQ), Segment(0xc4, dc, 2241, changedH), nonzero, r];
        yield return ("between-dense", Insert(progressive, between, size, dense,
            (size - progressive.Length) / dense.Sum(x => x.Length) * dense.Length));
        yield return ("between-DRI", Insert(progressive, between, size, [nonzero, r], 8192));
    }

    internal static byte[] AtLimit(string fixtures, int containers)
    {
        // The stripped baseline has SOI, two DQT, SOF, four DHT, SOS and EOI.
        var image = Bare(fixtures, "base.jpg");
        return Insert(image, 2, 1024 * 1024, [Segment(0xdb, Definition(image, 0xdb))], containers - 10);
    }

    private static byte[] Bare(string fixtures, string name)
    {
        byte[] source = File.ReadAllBytes(Path.Combine(fixtures, name));
        return [255, 216, .. source.AsSpan(4 + BinaryPrimitives.ReadUInt16BigEndian(source.AsSpan(4)))];
    }

    private static byte[] Definition(byte[] image, byte code)
    {
        int p = image.AsSpan().IndexOf(stackalloc byte[] { 255, code }) + 2;
        return image[(p + 2)..(p + BinaryPrimitives.ReadUInt16BigEndian(image.AsSpan(p)))];
    }

    private static byte[] Segment(byte code, byte[] definition, int count = 1, byte[]? alternate = null)
    {
        var wire = new byte[4 + count * definition.Length];
        wire[0] = 255;
        wire[1] = code;
        BinaryPrimitives.WriteUInt16BigEndian(wire.AsSpan(2), checked((ushort)(wire.Length - 2)));
        for (int i = 0; i < count; i++)
            ((i & 1) == 0 ? definition : alternate ?? definition).CopyTo(wire, 4 + i * definition.Length);
        return wire;
    }

    private static byte[] Insert(byte[] image, int at, int size, byte[][] segments, int count)
    {
        var data = new byte[size];
        image.AsSpan(0, at).CopyTo(data);
        int p = at;
        for (int i = 0; i < count; i++)
        {
            var segment = segments[i % segments.Length];
            segment.CopyTo(data, p);
            p += segment.Length;
        }
        image.AsSpan(at, image.Length - at - 2).CopyTo(data.AsSpan(p));
        p += image.Length - at - 2;
        data.AsSpan(p, size - p - 1).Fill(255);
        data[^1] = 217;
        return data;
    }
}
