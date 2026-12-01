using System.Buffers.Binary;
using System.Text;

namespace KeelMatrix.ImageMetadataFilter.Tests;

internal static class Images
{
    internal static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    internal static byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
    internal static (ImageFilterResult result, byte[] output) Filter(byte[] source, ImageFilterOptions? options = null)
    {
        using var input = new MemoryStream(source);
        using var output = new MemoryStream();
        var result = ImageMetadataFilter.Filter(input, output, options);
        return (result, output.ToArray());
    }

    internal static byte[] Chunk(string name, byte[] data)
    {
        var wire = new byte[data.Length + 12];
        BinaryPrimitives.WriteInt32BigEndian(wire, data.Length);
        Encoding.ASCII.GetBytes(name).CopyTo(wire, 4);
        data.CopyTo(wire, 8);
        uint crc = uint.MaxValue;
        foreach (byte b in wire.AsSpan(4, data.Length + 4))
        {
            crc ^= b;
            for (int i = 0; i < 8; i++) crc = (crc & 1) == 0 ? crc >> 1 : (crc >> 1) ^ 0xedb88320;
        }
        BinaryPrimitives.WriteUInt32BigEndian(wire.AsSpan(wire.Length - 4), ~crc);
        return wire;
    }

    internal static byte[] Png(params byte[][] chunks)
    {
        byte[] original = Fixture("rgb.png");
        return Join(original[..33], Join(chunks), original[33..]);
    }

    internal static byte[] Segment(int marker, byte[] data) =>
        Join([255, (byte)marker, (byte)((data.Length + 2) >> 8), (byte)(data.Length + 2)], data);

    internal static byte[] Jpeg(params byte[][] segments)
    {
        var original = Fixture("base.jpg");
        // Keep the fixture's JFIF header immediately after SOI.
        int afterJfif = 4 + BinaryPrimitives.ReadUInt16BigEndian(original.AsSpan(4));
        return Join(original[..afterJfif], Join(segments), original[afterJfif..]);
    }

    internal static byte[] Packet(string xml) => Chunk("iTXt", Join("XML:com.adobe.xmp\0\0\0\0\0"u8.ToArray(), Encoding.UTF8.GetBytes(xml)));
    internal const string Namespace = "http://ns.adobe.com/tiff/1.0/";
}
