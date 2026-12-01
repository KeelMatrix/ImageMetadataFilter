using System.Buffers.Binary;
using Xunit;
using static KeelMatrix.ImageMetadataFilter.ImageFilterFailure;
using static KeelMatrix.ImageMetadataFilter.Tests.Images;

namespace KeelMatrix.ImageMetadataFilter.Tests;

public class ContainerTests
{
    [Theory]
    [InlineData("base.jpg")]
    [InlineData("fill-dqt.jpg")]
    [InlineData("fill-sof.jpg")]
    [InlineData("fill-eoi.jpg")]
    [InlineData("restart-base.jpg")]
    [InlineData("fill-rst.jpg")]
    [InlineData("progressive.jpg")]
    [InlineData("rgb.png")]
    public void PreservesCleanImage(string file)
    {
        var source = Fixture(file);
        var (result, output) = Filter(source);
        Assert.Equal(None, result.Failure);
        Assert.Equal(source, output);
        Assert.Equal(source.Length, result.InputBytesConsumed);
        Assert.Equal(source.Length, result.OutputBytesWritten);
        Assert.Null(result.FailureOffset);
    }

    [Fact]
    public void PreservesFilledScanStuffingAndLongFill()
    {
        var jpeg = Fixture("base.jpg");
        var sos = jpeg.AsSpan().IndexOf(new byte[] { 255, 218 });
        var filled = Join(jpeg[..sos], Enumerable.Repeat((byte)255, 65537).ToArray(), jpeg[sos..^2], [255, 0], jpeg[^2..]);
        Assert.Equal(filled, Filter(filled).output);
    }

    [Fact]
    public void MetadataPoliciesAndCounts()
    {
        var baseJpeg = Fixture("base.jpg");
        var jfif = baseJpeg[6..20];
        jfif[12] = jfif[13] = 1;
        var image = Join(baseJpeg[..2], Segment(224, Join(jfif, [13, 14, 15])), Segment(254, "private"u8.ToArray()), baseJpeg[20..]);
        var (result, output) = Filter(image);
        Assert.Equal(baseJpeg, output);
        Assert.Equal(1, result.RemovedMetadata.JpegComments);
        Assert.Equal(1, result.RemovedMetadata.JfifThumbnails);
        var png = Png(Chunk("tEXt", "hello\0private"u8.ToArray()), Chunk("tIME", [7, 232, 1, 2, 3, 4, 5]), Packet("<x/>"));
        var (p, clean) = Filter(png);
        Assert.Equal(Fixture("rgb.png"), clean);
        Assert.Equal((1, 1, 1), (p.RemovedMetadata.PngTextChunks, p.RemovedMetadata.PngTimeChunks, p.RemovedMetadata.XmpPackets));
    }

    [Fact]
    public void AllAdmittedPngHeadersAndIndexedTransparency()
    {
        foreach (byte color in new byte[] { 0, 2, 3, 4, 6 })
            foreach (byte bits in new byte[] { 1, 2, 4, 8, 16 })
                foreach (byte interlace in new byte[] { 0, 1 })
                {
                    byte[] header = [0, 0, 0, 1, 0, 0, 0, 1, bits, color, 0, 0, interlace];
                    var palette = color == 3 ? Join(Chunk("PLTE", [2, 3, 4]), Chunk("tRNS", [127])) : [];
                    var source = Join(Fixture("rgb.png")[..8], Chunk("IHDR", header), palette, Chunk("IDAT", [0]), Chunk("IEND", []));
                    bool legal = color switch { 0 => true, 3 => bits <= 8, _ => bits >= 8 };
                    var (result, output) = Filter(source);
                    Assert.Equal(legal, result.Succeeded);
                    if (legal) Assert.Equal(source, output);
                }
    }

    [Fact]
    public void CrcOrderAndEndAreRequired()
    {
        var png = Fixture("rgb.png");
        foreach (int p in new[] { 29, 33 + 8, png.Length - 1 })
        {
            byte[] bad = (byte[])png.Clone(); bad[p] ^= 1;
            Assert.Equal(MalformedContainer, Filter(bad).result.Failure);
        }
        foreach (var bad in new[] { png[..^1], Join(png, [0]), Png(Chunk("IHDR", new byte[13])), Join(png[..33], Chunk("IEND", [])) })
            Assert.Equal(MalformedContainer, Filter(bad).result.Failure);
        Assert.Equal(UnsupportedFeature, Filter(Join(png[..^12], Chunk("tEXt", "k\0v"u8.ToArray()), png[^12..])).result.Failure);
    }

    [Theory]
    [InlineData("acTL")]
    [InlineData("fcTL")]
    [InlineData("fdAT")]
    [InlineData("cICP")]
    [InlineData("dSIG")]
    [InlineData("mDCV")]
    [InlineData("aaAa")]
    [InlineData("UNKN")]
    public void RefusesUnsupportedChunks(string name) => Assert.Equal(UnsupportedFeature, Filter(Png(Chunk(name, []))).result.Failure);

    [Fact]
    public void RejectsUnknownAppsAndExcludedFrames()
    {
        foreach (int code in Enumerable.Range(224, 16).Concat(new[] { 0xc1, 0xc3, 0xc5, 0xc6, 0xc7, 0xc9, 0xca, 0xcb, 0xcc, 0xde, 0xdc, 0xf7 }))
            Assert.Equal(UnsupportedFeature, Filter(Jpeg(Segment(code, "unknown"u8.ToArray()))).result.Failure);
    }

    [Fact]
    public void IccSequenceAndBudgets()
    {
        byte[] Part(byte n, byte total) => Segment(226, Join("ICC_PROFILE\0"u8.ToArray(), [n, total, 42]));
        var good = Jpeg(Part(2, 2), Part(1, 2));
        var (r, o) = Filter(good, new(maxIccProfileBytes: 2));
        Assert.Equal(ImagePresentationFields.IccProfile, r.PreservedFields);
        Assert.Equal(good, o);
        Assert.Equal(MetadataLimitExceeded, Filter(good, new(maxIccProfileBytes: 1)).result.Failure);
        foreach (var bad in new[] { Jpeg(Part(0, 1)), Jpeg(Part(2, 1)), Jpeg(Part(1, 2)), Jpeg(Part(1, 2), Part(1, 2)), Jpeg(Part(1, 2), Part(2, 3)) })
            Assert.Equal(MalformedContainer, Filter(bad).result.Failure);
    }

    [Fact]
    public void ColorConflictsInEitherOrder()
    {
        var srgb = Chunk("sRGB", [0]); var icc = Chunk("iCCP", "p\0\0z"u8.ToArray());
        var canonical = Chunk("gAMA", [0, 0, 177, 143]);
        byte[] coords = new byte[32];
        int[] values = [31270, 32900, 64000, 33000, 30000, 60000, 15000, 6000];
        for (int i = 0; i < 8; i++) BinaryPrimitives.WriteInt32BigEndian(coords.AsSpan(i * 4), values[i]);
        Assert.True(Filter(Png(srgb, canonical, Chunk("cHRM", coords))).result.Succeeded);
        foreach (var other in new[] { icc, Chunk("gAMA", [0, 0, 0, 1]), Chunk("cHRM", new byte[32]) })
        {
            Assert.Equal(AmbiguousPresentation, Filter(Png(other, srgb)).result.Failure);
            Assert.Equal(AmbiguousPresentation, Filter(Png(srgb, other)).result.Failure);
        }
        var fallback = Png(icc, canonical, Chunk("cHRM", coords));
        Assert.Equal(fallback, Filter(fallback).output);
        Assert.Equal(MalformedContainer, Filter(Png(Chunk("gAMA", new byte[4]))).result.Failure);
    }
}
