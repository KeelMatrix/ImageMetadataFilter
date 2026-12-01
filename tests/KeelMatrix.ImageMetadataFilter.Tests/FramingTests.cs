using System.Buffers.Binary;
using Xunit;
using static KeelMatrix.ImageMetadataFilter.Tests.Images;
using static KeelMatrix.ImageMetadataFilter.ImageFilterFailure;

namespace KeelMatrix.ImageMetadataFilter.Tests;

public class FramingTests
{
    [Fact]
    public void RejectsInvalidCodecHeaderFamilies()
    {
        var original = Fixture("base.jpg");
        byte[] Change(byte marker, int offset, byte value)
        {
            var copy = (byte[])original.Clone();
            int p = copy.AsSpan().IndexOf(new byte[] { 255, marker });
            Assert.True(p >= 0);
            copy[p + offset] = value;
            return copy;
        }
        foreach (var data in new[]{Change(219,4,0x22),Change(219,5,0),Change(196,4,0x40),Change(196,5,255),
            Change(192,11,0),Change(192,12,5),Change(218,4,0),Change(218,5,99),Change(218,6,0x44),Change(218,13,1)})
            Assert.Equal(MalformedContainer, Filter(data).result.Failure);
        foreach (var bad in new[] { Change(192, 9, 4), Change(192, 4, 12) })
            Assert.Equal(UnsupportedFeature, Filter(bad).result.Failure);
        var late = Join(original[..^2], Segment(254, []), original[^2..]);
        Assert.Equal(UnsupportedFeature, Filter(late).result.Failure);
        foreach (var id in new[] { "MPF\0", "HDRGM", "http://ns.adobe.com/xmp/extension/\0", "JFXX\0", "Adobe?" })
            Assert.Equal(UnsupportedFeature, Filter(Jpeg(Segment(225, System.Text.Encoding.ASCII.GetBytes(id)))).result.Failure);
        var badRestart = Join(original[..^2], [255, 209], original[^2..]);
        Assert.Equal(MalformedContainer, Filter(badRestart).result.Failure);
    }

    [Fact]
    public void ExifFieldShapeAndLinkMultiplicity()
    {
        var fixture = Fixture("adobe-le.tif");
        int Entry(byte[] t, int dir, ushort tag) => Enumerable.Range(0, BinaryPrimitives.ReadUInt16LittleEndian(t.AsSpan(dir)))
            .Select(i => dir + 2 + 12 * i).Single(p => BinaryPrimitives.ReadUInt16LittleEndian(t.AsSpan(p)) == tag);
        int link = Entry(fixture, 8, 0x8769);
        int exif = (int)BinaryPrimitives.ReadUInt32LittleEndian(fixture.AsSpan(link + 8));
        int interopLink = Entry(fixture, exif, 0xa005);
        int interop = (int)BinaryPrimitives.ReadUInt32LittleEndian(fixture.AsSpan(interopLink + 8));
        foreach (int entry in new[]{Entry(fixture,8,0x112),Entry(fixture,8,0x11a),Entry(fixture,8,0x11b),Entry(fixture,8,0x128),
            Entry(fixture,8,0x213),Entry(fixture,exif,0xa001),Entry(fixture,exif,0xa500),Entry(fixture,interop,1),link,interopLink})
        {
            foreach (int relative in new[] { 2, 4 })
            {
                var bad = (byte[])fixture.Clone(); bad[entry + relative] = 88;
                Assert.Equal(MalformedContainer, Filter(Png(Chunk("eXIf", bad))).result.Failure);
            }
        }
        foreach (var (dir, tag) in new[] { (8, 0x8769), (exif, 0xa005) })
        {
            var bad = (byte[])fixture.Clone();
            int p = Entry(fixture, dir, (ushort)tag); int neighbor = p == dir + 2 ? p + 12 : p - 12;
            Array.Copy(bad, p, bad, neighbor, 12);
            Assert.Equal(MalformedContainer, Filter(Png(Chunk("eXIf", bad))).result.Failure);
        }
        int final = interop + 2 + 12 * BinaryPrimitives.ReadUInt16LittleEndian(fixture.AsSpan(interop));
        for (int n = 0; n < 4; n++)
            Assert.Equal(MalformedContainer, Filter(Png(Chunk("eXIf", fixture[..(final + n)]))).result.Failure);
        var color = (byte[])fixture.Clone(); int cs = Entry(color, exif, 0xa001);
        BinaryPrimitives.WriteUInt16LittleEndian(color.AsSpan(cs + 8), 3);
        Assert.Equal(UnsupportedFeature, Filter(Png(Chunk("eXIf", color))).result.Failure);
    }

    [Fact]
    public void RefusesLateAndMalformedPngPresentation()
    {
        foreach (var c in new[]{Chunk("sBIT",[9,8,8]),Chunk("pHYs",new byte[]{0,0,0,1,0,0,0,1,2}),
            Chunk("tRNS",[1]),Chunk("gAMA",new byte[4]),Chunk("tEXt"," bad\0private"u8.ToArray()),
            Chunk("tEXt","name\0x\0y"u8.ToArray()),Chunk("iCCP",[112,0,1,42]),Chunk("tIME",[7,232,13,1,0,0,0])})
            Assert.Equal(MalformedContainer, Filter(Png(c)).result.Failure);
        var palette = Chunk("PLTE", [1, 2, 3]);
        Assert.Equal(MalformedContainer, Filter(Png(palette, Chunk("gAMA", [0, 0, 0, 1]))).result.Failure);
        Assert.Equal(MalformedContainer, Filter(Png(Chunk("pHYs", new byte[9]), Chunk("pHYs", new byte[9]))).result.Failure);
        var text = Chunk("zTXt", new byte[] { 112, 0, 0, 222, 173 });
        Assert.True(Filter(Png(text)).result.Succeeded);
    }
}
