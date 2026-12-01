using System.Buffers.Binary;
using System.Text;
using Xunit;
using static KeelMatrix.ImageMetadataFilter.Tests.Images;
using static KeelMatrix.ImageMetadataFilter.ImageFilterFailure;

namespace KeelMatrix.ImageMetadataFilter.Tests;

public class PngFieldTests
{
    private static byte[] Text(string key, bool compressed, string language, byte[] translation, byte[] value) =>
        Chunk("iTXt", Join(Encoding.ASCII.GetBytes(key), [0, compressed ? (byte)1 : (byte)0, 0],
            Encoding.ASCII.GetBytes(language), [0], translation, [0], value));

    [Fact]
    public void PhysicalDimensionsAreUnsigned31BitFieldsInEitherUnit()
    {
        foreach (byte unit in new byte[] { 0, 1 })
            foreach (int axis in new[] { 0, 4 })
                foreach (uint value in new uint[] { 0, 1, int.MaxValue, 0x80000000, uint.MaxValue })
                {
                    var data = new byte[9];
                    data[8] = unit;
                    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(axis), value);
                    var image = Png(Chunk("pHYs", data));
                    var (result, output) = Filter(image);
                    Assert.Equal(value <= int.MaxValue ? None : MalformedContainer, result.Failure);
                    if (result.Succeeded) Assert.Equal(image, output);
                }
    }

    [Fact]
    public void TransparencyAndBackgroundPreserveOriginalSampleWords()
    {
        byte[] Encode(byte depth, byte color, params byte[][] fields) => Join(Fixture("rgb.png")[..8],
            Chunk("IHDR", [0, 0, 0, 1, 0, 0, 0, 1, depth, color, 0, 0, 0]), Join(fields), Chunk("IDAT", [0]), Chunk("IEND", []));
        foreach (var name in new[] { "tRNS", "bKGD" })
            foreach (byte color in new byte[] { 0, 2, 4, 6 })
                foreach (byte bits in (color == 0 ? new byte[] { 1, 2, 4, 8, 16 } : new byte[] { 8, 16 }))
                    foreach (byte high in new byte[] { 0, 1, 255 })
                    {
                        var sample = new byte[] { high, 1 };
                        var image = Encode(bits, color, Chunk(name, color is 2 or 6 ? Join(sample, sample, sample) : sample));
                        var (result, output) = Filter(image);
                        Assert.Equal(name == "tRNS" && color >= 4 ? MalformedContainer : None, result.Failure);
                        if (result.Succeeded) Assert.Equal(image, output);
                    }
        var palette = Chunk("PLTE", [0, 0, 0, 128, 128, 128]);
        var good = Encode(1, 3, palette, Chunk("bKGD", [1]), Chunk("tRNS", [255, 0]));
        Assert.Equal(good, Filter(good).output);
        Assert.Equal(MalformedContainer, Filter(Encode(1, 3, palette, Chunk("bKGD", [2]))).result.Failure);
        Assert.Equal(MalformedContainer, Filter(Encode(1, 3, palette, Chunk("tRNS", [0, 0, 0]))).result.Failure);
    }

    [Fact]
    public void InternationalTextHeadersApplyToCompressedAndPlainText()
    {
        foreach (bool compressed in new[] { false, true })
        {
            byte[] data = compressed ? [0x78, 0x9c, 3, 0, 0, 0, 0, 1] : "photo"u8.ToArray();
            foreach (string lang in new[] { "", "fr-CA", "es-419", "zh-Hans-CN", "ar-AE-u-nu-latn", "x-private", "i-klingon", "sl-rozaj-biske" })
            {
                var (result, output) = Filter(Png(Text("Title", compressed, lang, "été"u8.ToArray(), data)));
                Assert.Equal(None, result.Failure);
                Assert.Equal(1, result.RemovedMetadata.PngTextChunks);
                Assert.Equal(Fixture("rgb.png"), output);
            }
            foreach (var lang in new[] { "en_US", "1a", "en-", "-en", "en--US", "en-toolongtag", "en-a", "en-u-aa-U-bb", "sl-rozaj-ROZAJ" })
                Assert.Equal(MalformedContainer, Filter(Png(Text("Title", compressed, lang, [], data))).result.Failure);
            Assert.Equal(MalformedContainer, Filter(Png(Text("Title", compressed, "fr", [0xff], data))).result.Failure);
        }
    }

    [Fact]
    public void OnlyStandardUtf8PacketsCanSupplyOrientation()
    {
        const string key = "XML:com.adobe.xmp";
        string xml = $"<x xmlns:t='{Namespace}' t:Orientation='6'/>";
        var utf8 = Encoding.UTF8.GetBytes(xml);
        byte[] App(byte[] value) => Segment(225, Join("http://ns.adobe.com/xap/1.0/\0"u8.ToArray(), value));
        foreach (var encoding in new Encoding[] { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode,
            Encoding.UTF32, new UTF32Encoding(true, true) })
            foreach (bool bom in new[] { false, true })
            {
                var value = Join(bom ? encoding.GetPreamble() : [], encoding.GetBytes(xml));
                foreach (var image in new[] { Png(Text(key, false, "", [], value)), Jpeg(App(value)) })
                {
                    var result = Filter(image).result;
                    Assert.Equal(encoding.CodePage == 65001 ? None : MalformedContainer, result.Failure);
                    if (result.Succeeded) Assert.Equal(6, (int)result.Orientation!);
                    else { Assert.Null(result.Orientation); Assert.Equal(ImagePresentationFields.None, result.PreservedFields); }
                }
            }
        foreach (var (lang, trans) in new[] { ("fr", ""), ("", "Titre") })
            Assert.Equal(UnsupportedFeature, Filter(Png(Text(key, false, lang, Encoding.UTF8.GetBytes(trans), utf8))).result.Failure);
        Assert.Equal(UnsupportedFeature, Filter(Png(Text(key, true, "", [], [0x78, 0x9c]))).result.Failure);
        foreach (var declared in new[] { "utf-8", "UTF-16", "ISO-8859-1" })
        {
            var value = Encoding.UTF8.GetBytes($"<?xml version='1.0' encoding='{declared}'?>{xml}");
            foreach (var image in new[] { Jpeg(App(value)), Png(Text(key, false, "", [], value)) })
                Assert.Equal(declared == "utf-8" ? None : MalformedContainer, Filter(image).result.Failure);
        }
        var other = Encoding.UTF8.GetBytes(xml.Replace("'6'", "'7'"));
        var exif = Fixture("adobe-le.tif");
        foreach (bool jpeg in new[] { false, true })
        {
            byte[] Packet(byte[] value) => jpeg ? App(value) : Text(key, false, "", [], value);
            byte[] Image(params byte[][] items) => jpeg ? Jpeg(items) : Png(items);
            var two = Filter(Image(Packet(utf8), Packet(utf8))).result;
            Assert.Equal(None, two.Failure);
            Assert.Equal(2, two.RemovedMetadata.XmpPackets);
            Assert.Equal(AmbiguousPresentation, Filter(Image(Packet(utf8), Packet(other))).result.Failure);
            var carrier = jpeg ? Segment(225, Join("Exif\0\0"u8.ToArray(), exif)) : Chunk("eXIf", exif);
            Assert.Equal(UnsupportedFeature, Filter(Image(carrier, carrier)).result.Failure);
        }
        var profile = Png(Chunk("iCCP", [112, 0, 0, 5, 6]));
        Assert.Equal(profile, Filter(profile, new(maxIccProfileBytes: 2)).output);
        Assert.Equal(MetadataLimitExceeded, Filter(profile, new(maxIccProfileBytes: 1)).result.Failure);
    }
}
