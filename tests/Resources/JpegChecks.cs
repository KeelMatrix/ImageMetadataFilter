using System.Security.Cryptography;
using KeelMatrix.ImageMetadataFilter;

internal sealed class JpegChecks
{
    private const int Block = RestartImages.Block;
    private const int MiB = 1024 * 1024;
    private readonly Dictionary<(string, int), long> firstAllocation = new();

#if NETFRAMEWORK
    private static void Main() => Restarts();
#endif

    internal static void Restarts()
    {
        Console.WriteLine($"JPEG restart checks, runtime {Environment.Version}, {IntPtr.Size * 8} bit");
        var checks = new JpegChecks();
        checks.Boundaries();
        foreach (int size in new[] { 1, 10, 50, 200 })
            foreach (FillPlacement placement in Enum.GetValues(typeof(FillPlacement)))
                checks.Check($"fill-{placement}", RestartImages.Gray(size * MiB, placement), ImageFilterFailure.None);

        // SOI, DQT, SOF, two DHT, SOS, 8,999 RST and EOI, plus each DRI.
        foreach (int count in new[] { 9999, 10000, 10001 })
        {
            var data = RestartImages.Gray(MiB + 1, FillPlacement.Split, count - 9006);
            checks.Check($"restart-count-{count}", data, count > 10000 ?
                ImageFilterFailure.ContainerLimitExceeded : ImageFilterFailure.None);
        }
    }

    private void Boundaries()
    {
        byte[] split = RestartImages.Gray(MiB + 1, FillPlacement.Split);
        Check("split-eoi", split, ImageFilterFailure.None);
        // FF|DRI, FF|RST0, RST1|entropy, FF|00 and FF|EOI.
        foreach (int boundary in new[] { 1, 2, 3, 4, 16 })
            foreach (int block in new[] { 4096, Block })
                foreach (bool cancel in new[] { false, true })
                {
                    Interrupt(split, block, boundary * Block / block + 1, true, cancel);
                    Interrupt(split, block, boundary, false, cancel);
                }
        Console.WriteLine("Pending reads and writes propagated cancellation and caller faults at all five splits.");

        // End immediately after the offending code so both short and full reads
        // consume the same bytes. The offset belongs to the first FF of the run.
        var first = new byte[2 * Block + 1];
        Array.Copy(split, first, first.Length);
        int start = PrefixStart(first);
        first[Block + 4] = 0;
        Check("disabled-DRI", first, ImageFilterFailure.MalformedContainer, start);
        first[Block + 4] = 1;
        first[2 * Block] = 0xd1;
        Check("out-of-order-RST", first, ImageFilterFailure.MalformedContainer, start);
        first[2 * Block] = 0;
        Check("filled-stuffing", first, ImageFilterFailure.MalformedContainer, start);
        Array.Resize(ref first, 2 * Block);
        Check("truncated-fill", first, ImageFilterFailure.MalformedContainer, first.Length);
    }

    private static int PrefixStart(byte[] bytes)
    {
        int p = bytes.Length - 1;
        while (p > 0 && bytes[p - 1] == 255) p--;
        return p;
    }

    private static void Interrupt(byte[] data, int block, int operation, bool reading, bool cancel)
    {
        using var input = new DeferredStream(data, block);
        using var output = new ComparingStream(data, true);
        using var source = new CancellationTokenSource();
        var error = new IOException("Caller failure");
        var task = ImageMetadataFilter.FilterAsync(input, output, cancellationToken: source.Token);
        var target = reading ? input : output;
        while (target.Operations < operation)
            if (!input.Complete() && !output.Complete()) throw new InvalidOperationException("Missing pending I/O.");
        if (cancel) source.Cancel();
        // A caller can finish its pending operation normally despite cancellation.
        if (!target.Complete(cancel ? null : error)) throw new InvalidOperationException("Expected a suspension.");
        if (!task.IsCompleted) throw new InvalidOperationException("Further I/O after interruption.");
        try { task.GetAwaiter().GetResult(); }
        catch (IOException ex) when (!cancel && ReferenceEquals(error, ex)) { return; }
        catch (OperationCanceledException ex) when (cancel && ex.CancellationToken == source.Token) { return; }
        throw new InvalidOperationException("Expected the caller's cancellation or fault.");
    }

    internal void Check(string name, byte[] data, ImageFilterFailure expected, long? offset = null)
    {
        if (expected == ImageFilterFailure.ContainerLimitExceeded) offset = PrefixStart(data);
        using var hash = SHA256.Create();
        string digest = BitConverter.ToString(hash.ComputeHash(data)).Replace("-", "");
        foreach (int block in new[] { 0, 4096, 65536 })
        {
            // Same-thread completion keeps both sides of every suspension in the measurement.
            for (int round = 0; round < 2; round++)
            {
                bool deferred = block != 0;
                using Stream input = deferred ? new DeferredStream(data, block) : new MemoryStream(data, false);
                using var output = new ComparingStream(data, deferred);
                long before = GC.GetAllocatedBytesForCurrentThread();
                ImageFilterResult result;
                if (input is DeferredStream reader)
                {
                    var task = ImageMetadataFilter.FilterAsync(reader, output);
                    while (!task.IsCompleted)
                        if (!reader.Complete() && !output.Complete()) throw new InvalidOperationException("Expected pending I/O.");
                    result = task.GetAwaiter().GetResult();
                    if (reader.Operations != (data.Length + block - 1) / block + (result.Succeeded || offset == data.Length ? 1 : 0) ||
                        output.Operations != (output.Compared + 65535) / 65536)
                        throw new InvalidOperationException("Unexpected pending I/O count.");
                }
                else result = ImageMetadataFilter.Filter(input, output);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                if (result.Failure != expected || result.Format != ImageFilterFormat.Jpeg ||
                    result.PreservedFields != ImagePresentationFields.None || result.Orientation != null ||
                    result.OutputBytesWritten != output.Compared || result.InputBytesConsumed != data.Length ||
                    result.FailureOffset != offset || (result.Succeeded && output.Compared != data.Length))
                    throw new InvalidDataException($"{name}: {result.Failure}, read {result.InputBytesConsumed}, wrote {output.Compared}");
                if (round == 0) continue;
                Console.WriteLine($"JPEG {name} block={block} bytes={data.Length} sha256={digest} allocated={allocated} consumed={result.InputBytesConsumed} result={result.Failure} offset={result.FailureOffset} compared={output.Compared} writes={output.Operations}");
                if (!firstAllocation.ContainsKey((name, block))) firstAllocation.Add((name, block), allocated);
                // Allow runtime noise, but catch growth even well below the absolute ceiling.
                if (allocated > MiB || allocated > firstAllocation[(name, block)] + 16384)
                    throw new InvalidOperationException($"{name}: JPEG allocation growth or ceiling exceeded.");
            }
        }
    }
}
