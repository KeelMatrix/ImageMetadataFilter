using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using KeelMatrix.ImageMetadataFilter;

const int MiB = 1024 * 1024;
if (args is [var directory, "--samples", var destination])
{
    Directory.CreateDirectory(destination);
    foreach (var (name, data) in CodecImages.Series(directory, MiB))
        File.WriteAllBytes(Path.Combine(destination, name + ".jpg"), data);
    return;
}
var fixture = args.Single();
var png = File.ReadAllBytes(Path.Combine(fixture, "rgb.png"));
var jpeg = File.ReadAllBytes(Path.Combine(fixture, "base.jpg"));
Console.WriteLine($"{RuntimeInformation.FrameworkDescription} {RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture}");
var firstAllocation = new Dictionary<(string, bool), long>();
foreach (int size in new[] { 1, 10, 50, 200 })
{
    foreach (var (name, data) in CodecImages.Series(fixture, size * MiB))
        CheckHeaders(name, data, ImageFilterFailure.None);
}
foreach (int containers in new[] { 9999, 10000, 10001 })
    CheckHeaders($"containers-{containers}", CodecImages.AtLimit(fixture, containers),
        containers > 10000 ? ImageFilterFailure.ContainerLimitExceeded : ImageFilterFailure.None);

void CheckHeaders(string name, byte[] data, ImageFilterFailure expected)
{
    foreach (bool deferred in new[] { false, true })
    {
        // Same-thread completion keeps both sides of every suspension in the measurement.
        for (int round = 0; round < 2; round++)
        {
            using Stream input = deferred ? new DeferredStream(data, 4096) : new MemoryStream(data, false);
            using var output = new ComparingStream(data, deferred);
            long before = GC.GetAllocatedBytesForCurrentThread();
            ImageFilterResult result;
            if (input is DeferredStream reader)
            {
                var task = ImageMetadataFilter.FilterAsync(reader, output);
                while (!task.IsCompleted)
                    if (!reader.Complete() && !output.Complete()) throw new InvalidOperationException("Expected pending I/O.");
                result = task.GetAwaiter().GetResult();
                if (!reader.Started || !output.Started) throw new InvalidOperationException("Missing pending I/O.");
            }
            else result = ImageMetadataFilter.Filter(input, output);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (result.Failure != expected || result.Format != ImageFilterFormat.Jpeg ||
                result.PreservedFields != ImagePresentationFields.None || result.Orientation != null ||
                result.OutputBytesWritten != output.Compared || result.InputBytesConsumed != data.Length ||
                (result.Succeeded && (output.Compared != data.Length || result.FailureOffset != null)))
                throw new InvalidDataException($"{name}: {result.Failure}, read {result.InputBytesConsumed}, wrote {output.Compared}");
            if (round == 0) continue;
            Console.WriteLine($"JPEG {name} deferred={deferred} bytes={data.Length} sha256={Convert.ToHexString(SHA256.HashData(data))} allocated={allocated} consumed={result.InputBytesConsumed} result={result.Failure} compared={output.Compared}");
            firstAllocation.TryAdd((name, deferred), allocated);
            // Allow runtime noise, but catch growth even well below the absolute ceiling.
            if (allocated > MiB || allocated > firstAllocation[(name, deferred)] + 16384)
                throw new InvalidOperationException("Codec-header allocation growth or ceiling exceeded.");
        }
    }
}

// The generated payload series exercises framing without decoding pixels.
foreach (int size in new[] { 1, 10, 50, 200 })
{
    int dense = Math.Min(8192, size * 128);
    foreach (var (chunks, restarts) in new[] { (1, 0), (4, 3), (dense, dense) })
    {
        byte[] source = JpegPayload(jpeg, size * MiB, restarts);
        CheckTransfers($"JPEG restarts={restarts}", source);
        source = PngPayload(png, size * MiB, chunks);
        CheckTransfers($"PNG IDAT={chunks}", source);
    }
}

void CheckTransfers(string kind, byte[] source)
{
    Measure(kind, source, false, MiB, false);
    Measure(kind, source, true, MiB, false);
    MeasureDeferred(kind, source, MiB);
}

static byte[] JpegPayload(byte[] template, int size, int restarts)
{
    // Drop the source JFIF segment and put DRI before the first scan.
    int start = 4 + BinaryPrimitives.ReadUInt16BigEndian(template.AsSpan(4));
    var source = new byte[size];
    template.AsSpan(0, 2).CopyTo(source);
    int p = 2;
    if (restarts > 0)
    {
        byte[] interval = [255, 221, 0, 4, 0, 1];
        interval.CopyTo(source, p);
        p += interval.Length;
    }
    template.AsSpan(start, template.Length - start - 2).CopyTo(source.AsSpan(p));
    p += template.Length - start - 2;
    int stride = (size - p - 2) / (restarts + 1);
    for (int i = 0; i < restarts; i++)
    {
        p += stride;
        source[p] = 255;
        source[p + 1] = (byte)(0xd0 + (i & 7));
    }
    source[^2] = 255;
    source[^1] = 217;
    return source;
}

static byte[] PngPayload(byte[] template, int size, int chunks)
{
    var source = new byte[size];
    template.AsSpan(0, 33).CopyTo(source);
    int p = 33;
    for (int i = 0; i < chunks; i++)
    {
        int wireSize = (size - 12 - p) / (chunks - i);
        WriteChunk(source.AsSpan(p, wireSize), "IDAT");
        p += wireSize;
    }
    template.AsSpan(template.Length - 12).CopyTo(source.AsSpan(p));
    return source;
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
    long measured = sampleLive ? peak - baseline : allocated;
    if (!result.Succeeded || measured > ceiling) throw new InvalidOperationException("Resource ceiling exceeded.");
}

// Complete caller-owned read and write tasks on the measuring thread. Allocate
// those completion objects before counting allocations made by FilterAsync.
static void MeasureDeferred(string kind, byte[] source, long ceiling)
{
    for (int round = 0; round < 2; round++)
    {
        using var input = new DeferredStream(source, 4096);
        using var output = new DeferredStream(null, 65536, source.Length);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var task = ImageMetadataFilter.FilterAsync(input, output);
        while (!task.IsCompleted)
            if (!input.Complete() && !output.Complete()) throw new InvalidOperationException("Expected pending I/O.");
        var result = task.GetAwaiter().GetResult();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        if (!result.Succeeded || result.OutputBytesWritten != source.Length) throw new InvalidDataException();
        if (round == 0) continue;
        Console.WriteLine($"{kind} deferred=4096 bytes={source.Length} allocated={allocated}");
        if (allocated > ceiling) throw new InvalidOperationException("Deferred I/O allocation ceiling exceeded.");
    }
}

static void WriteChunk(Span<byte> wire, string name)
{
    int size = wire.Length - 12;
    BinaryPrimitives.WriteInt32BigEndian(wire, size);
    Encoding.ASCII.GetBytes(name, wire[4..8]);
    var table = CrcTable.Values;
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

static class CrcTable
{
    internal static readonly uint[] Values = Build();
    private static uint[] Build()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint v = i;
            for (int j = 0; j < 8; j++) v = (v >> 1) ^ ((v & 1) == 0 ? 0 : 0xedb88320u);
            table[i] = v;
        }
        return table;
    }
}

class DeferredStream(byte[]? source, int blockSize, int outputSize = 0) : Stream
{
    private readonly TaskCompletionSource<int>[] completions = Enumerable.Range(0, (source?.Length ?? outputSize) / blockSize + 3)
        .Select(_ => new TaskCompletionSource<int>()).ToArray();
    private int operation, position, pendingSize;
    internal bool Started => operation != 0;
    private TaskCompletionSource<int>? pending;
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
    {
        int size = Math.Min(source!.Length - position, Math.Min(count, blockSize));
        Array.Copy(source, position, buffer, offset, size);
        position += size;
        return Begin(size);
    }
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token) => Begin(count);
    private Task<int> Begin(int count)
    {
        pendingSize = count;
        pending = completions[operation++];
        return pending.Task;
    }
    internal bool Complete()
    {
        var completion = pending;
        if (completion == null) return false;
        pending = null;
        completion.SetResult(pendingSize);
        return true;
    }
    public override bool CanRead => source != null;
    public override bool CanWrite => source == null;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
}

sealed class ComparingStream(byte[] expected, bool deferred) : DeferredStream(null, 65536, deferred ? expected.Length : 0)
{
    internal int Compared { get; private set; }

    private void Compare(byte[] buffer, int offset, int count)
    {
        if (!buffer.AsSpan(offset, count).SequenceEqual(expected.AsSpan(Compared, count)))
            throw new InvalidDataException("JPEG byte difference.");
        Compared += count;
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        if (deferred) throw new InvalidOperationException("Synchronous output.");
        Compare(buffer, offset, count);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token)
    {
        if (!deferred) throw new InvalidOperationException("Asynchronous output.");
        Compare(buffer, offset, count);
        return base.WriteAsync(buffer, offset, count, token);
    }
}
