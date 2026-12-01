using System.Buffers.Binary;
using System.Text;
using Xunit;
using static KeelMatrix.ImageMetadataFilter.Tests.Images;
using static KeelMatrix.ImageMetadataFilter.ImageFilterFailure;

namespace KeelMatrix.ImageMetadataFilter.Tests;

public class PresentationTests
{
    [Theory]
    [InlineData("adobe-le", None)]
    [InlineData("adobe-be", None)]
    [InlineData("srgb-le", None)]
    [InlineData("srgb-be", None)]
    [InlineData("adobe-nonstandard-colorspace-2", None)]
    [InlineData("conflict-srgb-r03", AmbiguousPresentation)]
    [InlineData("duplicate-color", MalformedContainer)]
    [InlineData("outside-ifd", MalformedContainer)]
    [InlineData("unsupported-transfer", UnsupportedFeature)]
    [InlineData("zero-gamma-denominator", MalformedContainer)]
    public void ReconstructsOnlySelectedTiffFields(string name, ImageFilterFailure expected)
    {
        var tiff = Fixture(name + ".tif");
        foreach (var source in new[] { Png(Chunk("eXIf", tiff)), Jpeg(Segment(225, Join("Exif\0\0"u8.ToArray(), tiff))) })
        {
            var (r, b) = Filter(source);
            Assert.Equal(expected, r.Failure);
            if (expected != None) { Assert.Null(r.Orientation); Assert.Equal(0, (int)r.PreservedFields); continue; }
            Assert.Equal(1, r.RemovedMetadata.ExifContainers);
            Assert.Equal((byte)6, r.Orientation);
            Assert.Equal(509, (int)r.PreservedFields);
            Assert.Equal(-1, b.AsSpan().IndexOf("PRIVATE"u8));
            Assert.Equal(b, Filter(b).output);
            Assert.True(b.Length <= source.Length + 1024);
        }
    }

    [Fact]
    public void ChecksEveryFollowedOffsetAndAggregateEntries()
    {
        var t = Fixture("adobe-le.tif");
        int count = BinaryPrimitives.ReadUInt16LittleEndian(t.AsSpan(8));
        int exifLink = 10 + 12 * (count - 1) + 8;
        int exifDir = (int)BinaryPrimitives.ReadUInt32LittleEndian(t.AsSpan(exifLink));
        int interopTag = Enumerable.Range(0, BinaryPrimitives.ReadUInt16LittleEndian(t.AsSpan(exifDir)))
            .Select(i => exifDir + 2 + 12 * i).Single(p => BinaryPrimitives.ReadUInt16LittleEndian(t.AsSpan(p)) == 0xa005);
        foreach (int field in new[] { 4, exifLink, interopTag + 8, 10 + 12 + 8 })
            foreach (uint offset in new uint[] { 0, 7, (uint)t.Length - 1, (uint)t.Length, uint.MaxValue })
            {
                var bad = (byte[])t.Clone();
                BinaryPrimitives.WriteUInt32LittleEndian(bad.AsSpan(field), offset);
                Assert.Equal(MalformedContainer, Filter(Png(Chunk("eXIf", bad))).result.Failure);
            }
        foreach (int field in new[] { exifLink, interopTag + 8 })
        {
            var bad = (byte[])t.Clone(); BinaryPrimitives.WriteUInt32LittleEndian(bad.AsSpan(field), 8);
            Assert.Equal(MalformedContainer, Filter(Png(Chunk("eXIf", bad))).result.Failure);
        }
        var good = Png(Chunk("eXIf", t));
        Assert.True(Filter(good, new(maxExifDirectoryEntries: 13)).result.Succeeded);
        Assert.Equal(ContainerLimitExceeded, Filter(good, new(maxExifDirectoryEntries: 12)).result.Failure);
        Assert.Equal(UnsupportedFeature, Filter(Png(Chunk("eXIf", t), Chunk("eXIf", t))).result.Failure);
        foreach (ushort tag in new ushort[] { 0x12d, 0x13e, 0x13f, 0x211, 0x214 })
        {
            var bad = (byte[])t.Clone(); BinaryPrimitives.WriteUInt16LittleEndian(bad.AsSpan(10), tag);
            Assert.Equal(UnsupportedFeature, Filter(Png(Chunk("eXIf", bad))).result.Failure);
        }
    }

    [Fact]
    public void CollapsesNumericOrientationButRejectsConflictsAndInvalidShapes()
    {
        for (int value = 1; value <= 8; value++)
        {
            var xml = $"<w xmlns:p='{Namespace}' p:Orientation=' +00{value} '><p:Orientation><![CDATA[0{value}]]></p:Orientation></w>";
            var (r, b) = Filter(Png(Packet(xml)));
            Assert.Equal(None, r.Failure);
            Assert.Equal(value, (int)r.Orientation!);
            Assert.Equal(b, Filter(b).output);
        }
        foreach (string bad in new[] { "", "9", "-1", "1 2", "+ 1", "&#x661;", "<child/>" })
            Assert.Equal(MalformedContainer, Filter(Png(Packet($"<p:Orientation xmlns:p='{Namespace}'>{bad}</p:Orientation>"))).result.Failure);
        var six = Packet($"<a xmlns:q='{Namespace}' q:Orientation='6'/>");
        var seven = Packet($"<a xmlns:q='{Namespace}' q:Orientation='7'/>");
        Assert.Equal(AmbiguousPresentation, Filter(Png(six, seven)).result.Failure);
        var tiff = Chunk("eXIf", Fixture("adobe-le.tif"));
        Assert.True(Filter(Png(six, tiff)).result.Succeeded);
        Assert.Equal(AmbiguousPresentation, Filter(Png(tiff, seven)).result.Failure);
    }

    [Fact]
    public void UnsupportedXmpFieldsInBothShapes()
    {
        var fields = new Dictionary<string, string[]>
        {
            [Namespace] = ["XResolution", "YResolution", "ResolutionUnit", "YCbCrPositioning", "YCbCrCoefficients", "ReferenceBlackWhite", "TransferFunction", "WhitePoint", "PrimaryChromaticities", "PhotometricInterpretation"],
            ["http://ns.adobe.com/exif/1.0/"] = ["ColorSpace"],
            ["http://cipa.jp/exif/1.0/"] = ["Gamma"],
            ["http://ns.adobe.com/photoshop/1.0/"] = ["ICCProfile"]
        };
        foreach (var (ns, names) in fields) foreach (var name in names)
            foreach (var xml in new[] { $"<p:{name} xmlns:p='{ns}'/>", $"<a xmlns:p='{ns}' p:{name}='x'/>" })
                Assert.Equal(UnsupportedFeature, Filter(Png(Packet(xml))).result.Failure);
    }

    [Fact]
    public void DistinguishesXmlDocumentBudgetsFromSourceBytesAndMalformedXml()
    {
        const string xml = "<a xmlns:q='x'>é</a>";
        byte[] packet = Packet(xml);
        var image = Png(packet, packet);
        Assert.True(Filter(image, new(maxXmpCharacters: xml.Length, maxXmpNodesAndAttributes: 8, maxXmpDepth: 1, maxXmpCarrierBytes: packet.Length - 12)).result.Succeeded);
        Assert.Equal(ContainerLimitExceeded, Filter(image, new(maxXmpCharacters: xml.Length - 1)).result.Failure);
        Assert.Equal(ContainerLimitExceeded, Filter(image, new(maxXmpNodesAndAttributes: 7)).result.Failure);
        Assert.Equal(MetadataLimitExceeded, Filter(image, new(maxXmpCarrierBytes: packet.Length - 13)).result.Failure);
        Assert.Equal(ContainerLimitExceeded, Filter(Png(Packet("<a><b/></a>")), new(maxXmpDepth: 1)).result.Failure);
        foreach (string bad in new[] { "<a>", "<!DOCTYPE x [<!ENTITY test 'a'>]><x>&test;</x>", "<x/>trailing" })
            Assert.Equal(MalformedContainer, Filter(Png(Packet(bad))).result.Failure);
        Assert.Equal(UnsupportedFeature, Filter(Png(Chunk("zTXt", "XML:com.adobe.xmp\0\0z"u8.ToArray()))).result.Failure);
        Assert.Equal(UnsupportedFeature, Filter(Png(Chunk("tEXt", "Raw profile type exif\0private"u8.ToArray()))).result.Failure);
    }
}
