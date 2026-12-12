using Xunit;
using static KeelMatrix.ImageMetadataFilter.Tests.Images;
using static KeelMatrix.ImageMetadataFilter.ImageFilterFailure;

namespace KeelMatrix.ImageMetadataFilter.Tests;

public class ScanHeaderTests
{
    private static byte[] Frame(bool progressive, byte precision, params byte[] ids) =>
        Segment(progressive ? 0xc2 : 0xc0, Join([precision, 0, 8, 0, 8, (byte)ids.Length],
            ids.SelectMany(id => new byte[] { id, 0x11, 0 }).ToArray()));

    private static byte[] Scan(byte last, params byte[] ids) =>
        Segment(0xda, Join([(byte)ids.Length], ids.SelectMany(id => new byte[] { id, 0 }).ToArray(), [0, last, 0]));

    private static byte[] Quant(byte id, byte value = 1) =>
        Segment(0xdb, Join([id], Enumerable.Repeat(value, (id & 16) == 0 ? 64 : 128).ToArray()));

    private static byte[] Huffman(byte id) => Segment(0xc4, Join([id, 1], new byte[16]));
    private static byte[] Image(params byte[][] headers) => Join([255, 216], Join(headers), [255, 217]);

    private static void Check(byte[] data, ImageFilterFailure failure)
    {
        var (result, output) = Filter(data);
        Assert.Equal(failure, result.Failure);
        if (failure == None) Assert.Equal(data, output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FrameAndScanMustAgree(bool progressive)
    {
        byte last = progressive ? (byte)0 : (byte)63;
        byte[] headers = Join(Quant(0), Huffman(0), Huffman(16));
        byte[] frame = Frame(progressive, 8, 9, 7, 3);
        Check(Image(headers, frame, Scan(last, 9, 3), Scan(last, 7)), None);
        Check(Image(headers, frame, Scan(last, 3, 9), Scan(last, 7)), MalformedContainer);
        Check(Image(headers, frame, Scan(last, 9, 9, 3)), MalformedContainer);
        foreach (byte precision in new byte[] { 0, 7, 9, 16 })
            Check(Image(Frame(progressive, precision, 1)), MalformedContainer);
        Check(Image(Frame(progressive, 12, 1)), progressive ? UnsupportedFeature : MalformedContainer);
        Check(Image(Frame(progressive, 8)), MalformedContainer);
        Check(Image(Frame(progressive, 8, 1, 2, 3, 4)), UnsupportedFeature);

        foreach (bool beforeFrame in new[] { true, false })
        {
            byte[] WithTable(byte[] table) => Image(headers, beforeFrame ? table : [], frame,
                beforeFrame ? [] : table, Scan(last, 9, 7, 3));
            foreach (byte id in new byte[] { 0, 1, 2, 3, 16, 17, 18, 19 })
                Check(WithTable(Huffman(id)), progressive || (id & 15) < 2 ? None : MalformedContainer);
            Check(WithTable(Quant(16)), MalformedContainer);
            Check(WithTable(Quant(3)), None);
        }
    }

    [Fact]
    public async Task ShortHeadersCannotBorrowBytesFromThePreviousSegment()
    {
        byte[] frame = Frame(false, 8, 1);
        byte[] scan = Scan(63, 1);
        var tables = Join(Quant(0), Huffman(0), Huffman(16));
        foreach (var valid in new[] { Quant(0), Huffman(0), Segment(0xdd, [0, 0]), frame, scan })
        {
            foreach (int size in new[] { 0, valid.Length - 5 })
            {
                byte[] shortHeader = Segment(valid[1], valid[4..(4 + size)]);
                byte[] image = valid[1] switch
                {
                    0xc0 => Image(tables, shortHeader, scan),
                    0xda => Image(tables, frame, shortHeader),
                    _ => Image(tables, valid, shortHeader, frame, scan)
                };
                Check(image, MalformedContainer);
                using var input = new MemoryStream(image);
                var result = await ImageMetadataFilter.FilterAsync(input, Stream.Null);
                Assert.Equal(MalformedContainer, result.Failure);
            }
        }
    }

    [Fact]
    public void ProgressiveQuantizationRemainsStableAcrossScansOfAComponent()
    {
        var dc = Join(Quant(0), Huffman(0), Huffman(16), Frame(true, 8, 1), Scan(0, 1));
        var ac = Segment(0xda, [1, 1, 0, 1, 63, 0]);
        Check(Image(dc, Quant(0), ac), None);
        Check(Image(dc, Quant(1, 2), ac), None);
        Check(Image(dc, Quant(0, 2), ac), MalformedContainer);
        Check(Image(dc, Quant(0, 2), Quant(0), ac), MalformedContainer);
        var changed = Quant(0);
        changed[^1]++;
        Check(Image(dc, Segment(0xdb, Join(changed[4..], Quant(0)[4..])), ac), MalformedContainer);
        Check(Image(dc, Segment(0xdb, Join(Quant(0)[4..], Quant(0)[4..])), ac), None);
        Check(Image(Quant(0, 2), dc, ac), None);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task JfifRequiresFirstPositionAndOrderedFrameIds(bool progressive, bool color)
    {
        byte[] jfif = Segment(0xe0, Join("JFIF\0"u8.ToArray(), [1, 2, 0, 0, 1, 0, 1, 0, 0]));
        byte[] adobe = Segment(0xee, Join("Adobe"u8.ToArray(), [0, 100, 0, 0, 0, 0, (byte)(color ? 1 : 0)]));
        byte[] table = Quant(0);
        byte[] Body(params byte[] ids) => Join(Huffman(0), Huffman(16), Frame(progressive, 8, ids),
            Scan(progressive ? (byte)0 : (byte)63, ids));
        byte[] standard = color ? Body(1, 2, 3) : Body(1);
        byte[] alternate = color ? Body(9, 8, 7) : Body(9);

        async Task Verify(ImageFilterFailure expected, params byte[][] segments)
        {
            byte[] image = Image(segments);
            foreach (bool asyncIO in new[] { false, true })
            {
                using var input = new MemoryStream(Join([42], image)) { Position = 1 };
                using var output = new MemoryStream();
                var result = asyncIO ? await ImageMetadataFilter.FilterAsync(input, output) : ImageMetadataFilter.Filter(input, output);
                Assert.Equal(expected, result.Failure);
                if (expected == None) Assert.Equal(image, output.ToArray());
                else
                {
                    Assert.False(result.Succeeded);
                    Assert.Null(result.Orientation);
                    Assert.Equal(ImagePresentationFields.None, result.PreservedFields);
                }
            }
        }

        await Verify(None, jfif, table, standard);
        await Verify(None, [255, 255], jfif, table, standard); // marker fill before the first segment
        await Verify(None, table, alternate);
        await Verify(None, adobe, table, alternate);
        await Verify(None, jfif, adobe, table, standard);
        await Verify(MalformedContainer, table, jfif, standard);
        await Verify(MalformedContainer, Segment(0xfe, []), jfif, table, standard);
        await Verify(MalformedContainer, jfif, jfif, table, standard);
        await Verify(MalformedContainer, jfif, table, alternate);
        if (color)
        {
            await Verify(MalformedContainer, jfif, table, Body(2, 1, 3));
            await Verify(MalformedContainer, jfif, table, Body(1, 3, 2));
            await Verify(MalformedContainer, jfif, table, Body(1, 2, 4));
        }
    }

    [Fact]
    public void AdobeMarkerHasRecognizedVersionFlagsAndColorTransform()
    {
        byte[] Adobe(ushort version, ushort flags, ushort required, byte transform) => Segment(0xee,
            Join("Adobe"u8.ToArray(), [(byte)(version >> 8), (byte)version, (byte)(flags >> 8),
                (byte)flags, (byte)(required >> 8), (byte)required, transform]));
        foreach (ushort version in new ushort[] { 100, 101 })
            foreach (ushort flags in new ushort[] { 0, 0x8000 })
            {
                Check(Jpeg(Adobe(version, flags, 0, 1)), None);
                Check(Jpeg(Adobe(version, flags, 0, 0)), AmbiguousPresentation); // three-component JFIF
            }
        foreach (var segment in new[] { Adobe(65535, 0, 0, 1), Adobe(100, 1, 0, 1), Adobe(101, 0, 1, 1), Adobe(100, 0, 0, 2) })
            Check(Jpeg(segment), UnsupportedFeature);
        var gray = Join(Quant(0), Huffman(0), Huffman(16), Frame(false, 8, 1), Scan(63, 1));
        Check(Image(Adobe(100, 0, 0, 0), gray), None);
        Check(Image(Adobe(100, 0, 0, 1), gray), MalformedContainer);
        Check(Image(Adobe(100, 0, 0, 0), Adobe(101, 0, 0, 0), gray), MalformedContainer);
    }
}
