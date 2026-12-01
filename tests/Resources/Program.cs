using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using KeelMatrix.ImageMetadataFilter;

const int MiB = 1024 * 1024;
var fixture = args.Single();
var png = File.ReadAllBytes(Path.Combine(fixture, "rgb.png"));
var jpeg = File.ReadAllBytes(Path.Combine(fixture, "base.jpg"));
Console.WriteLine($"{RuntimeInformation.FrameworkDescription} {RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture}");
foreach (var kind in new[] { "JPEG", "PNG" })
{
    foreach (var size in new[] { 1, 10, 50, 200 })
    {
        byte[] source;
        if (kind == "JPEG")
        {
            source = new byte[jpeg.Length + size * MiB];
            Array.Copy(jpeg, source, jpeg.Length - 2);
            Array.Copy(jpeg, jpeg.Length - 2, source, source.Length - 2, 2);
        }
        else
        {
            // A single IDAT exercises continuous copying. Codec validity is measured separately on real images.
            source = new byte[33 + 12 + size * MiB + 12];
            Array.Copy(png, source, 33);
            WriteChunk(source.AsSpan(33, 12 + size * MiB), "IDAT");
            Array.Copy(png, png.Length - 12, source, source.Length - 12, 12);
        }
        foreach (bool asyncIO in new[] { false, true })
            Measure(kind, source, asyncIO, MiB, false);
    }
}

var fullExif = new byte[8 * MiB + 12];
File.ReadAllBytes(Path.Combine(fixture, "adobe-le.tif")).CopyTo(fullExif, 8);
WriteChunk(fullExif, "eXIf");
var xmp = new byte[262144 + 12];
var prefix = Encoding.UTF8.GetBytes("XML:com.adobe.xmp\0\0\0\0\0<a>");
prefix.CopyTo(xmp, 8);
int start = 8 + prefix.Length;
Array.Fill(xmp, (byte)'x', start, xmp.Length - 8 - start);
"</a>"u8.CopyTo(xmp.AsSpan(xmp.Length - 8));
WriteChunk(xmp, "iTXt");
var text = new byte[8 * MiB - 262144 - 13 + 12];
Array.Fill(text, (byte)'x', 8, text.Length - 12);
text[9] = 0;
WriteChunk(text, "tEXt");
byte[] mixed = [..png.AsSpan(0,33), ..fullExif, ..xmp, ..text, ..png.AsSpan(33)];
Measure("metadata ceilings incl. XML/EXIF", mixed, false, 20L * MiB, true);

static void Measure(string kind, byte[] data, bool asyncIO, long ceiling, bool sampleLive)
{
    using var input = new ObservedStream(data);
    ImageFilterResult Run() => asyncIO ? ImageMetadataFilter.FilterAsync(input, Stream.Null).GetAwaiter().GetResult()
        : ImageMetadataFilter.Filter(input, Stream.Null);
    if (!Run().Succeeded) throw new InvalidDataException("Resource warm-up refused.");
    input.Position = 0;
    long baseline = GC.GetTotalMemory(true), peak = baseline;
    if (sampleLive) input.Observe = () => peak = Math.Max(peak, GC.GetTotalMemory(true));
    long before = GC.GetTotalAllocatedBytes(true);
    var result = Run();
    long allocated = GC.GetTotalAllocatedBytes(true) - before;
    Console.WriteLine($"{kind} async={asyncIO} bytes={data.Length} sha256={Convert.ToHexString(SHA256.HashData(data))} allocated={allocated} sampledLiveDelta={(sampleLive ? (peak-baseline).ToString() : "n/a")}");
    // Total allocation bounds the possible additional live state even between samples.
    if (!result.Succeeded || allocated > ceiling || peak - baseline > ceiling) throw new InvalidOperationException("Resource ceiling exceeded.");
}

static void WriteChunk(Span<byte> wire, string name)
{
    int size = wire.Length - 12;
    BinaryPrimitives.WriteInt32BigEndian(wire, size);
    Encoding.ASCII.GetBytes(name, wire[4..8]);
    var table = new uint[256];
    for (uint i = 0; i < 256; i++)
    {
        uint v = i;
        for (int j = 0; j < 8; j++) v = (v >> 1) ^ ((v & 1) == 0 ? 0 : 0xedb88320u);
        table[i] = v;
    }
    uint crc = uint.MaxValue;
    foreach (byte b in wire[4..^4]) crc = (crc >> 8) ^ table[(byte)(crc ^ b)];
    BinaryPrimitives.WriteUInt32BigEndian(wire[^4..], ~crc);
}

sealed class ObservedStream(byte[] bytes) : MemoryStream(bytes, false)
{
    internal Action? Observe;
    public override int Read(byte[] buffer, int offset, int count)
    {
        if (Observe != null && Position % (1024 * 1024) == 0) Observe();
        return base.Read(buffer, offset, count);
    }
}
