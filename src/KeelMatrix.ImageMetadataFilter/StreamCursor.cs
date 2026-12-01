using static KeelMatrix.ImageMetadataFilter.ImageFilterFailure;

namespace KeelMatrix.ImageMetadataFilter;

// Logical position advances when the parser takes bytes. Physical counters advance at the stream boundary.
internal sealed class StreamCursor(Stream input, Stream output, long limit, bool asynchronous, CancellationToken token)
{
    internal const int BlockSize = 65536;
    internal readonly byte[] Buffer = new byte[BlockSize];
    private readonly byte[] pending = new byte[BlockSize];
    internal int Start, End;
    private int pendingCount;
    internal long Consumed, Written;
    internal long Position => Consumed - (End - Start);

    internal async Task<bool> Available()
    {
        token.ThrowIfCancellationRequested();
        if (Start != End) return true;
        var remaining = limit - Consumed;
        int request = remaining == 0 ? 1 : (int)Math.Min(BlockSize, remaining);
        Start = 0;
        End = asynchronous ? await input.ReadAsync(Buffer, 0, request, token).ConfigureAwait(false) : input.Read(Buffer, 0, request);
        Consumed += End;
        token.ThrowIfCancellationRequested();
        if (Consumed > limit) throw new Refusal(InputLimitExceeded);
        return End != 0;
    }

    internal async Task<int> Next()
    {
        if (!await Available().ConfigureAwait(false)) throw new Refusal(MalformedContainer);
        return Buffer[Start++];
    }

    internal async Task Read(byte[] bytes, int offset, int count)
    {
        while (count > 0)
        {
            if (!await Available().ConfigureAwait(false)) throw new Refusal(MalformedContainer);
            int take = Math.Min(count, End - Start);
            System.Buffer.BlockCopy(Buffer, Start, bytes, offset, take);
            Start += take;
            offset += take;
            count -= take;
        }
    }

    internal async Task Write(byte[] bytes, int offset, int count)
    {
        while (count > 0)
        {
            token.ThrowIfCancellationRequested();
            if (pendingCount == 0 && count >= BlockSize)
            {
                await Send(bytes, offset, BlockSize).ConfigureAwait(false);
                count -= BlockSize;
                offset += BlockSize;
                continue;
            }
            int take = Math.Min(count, BlockSize - pendingCount);
            System.Buffer.BlockCopy(bytes, offset, pending, pendingCount, take);
            pendingCount += take;
            offset += take;
            count -= take;
            if (pendingCount == BlockSize) await Drain().ConfigureAwait(false);
        }
    }

    internal async Task Fill(byte value, long count)
    {
        while (count > 0)
        {
            token.ThrowIfCancellationRequested();
            int take = (int)Math.Min(count, BlockSize - pendingCount);
            for (int i = 0; i < take; i++) pending[pendingCount + i] = value;
            pendingCount += take;
            count -= take;
            if (pendingCount == BlockSize) await Drain().ConfigureAwait(false);
        }
    }

    internal async Task Drain()
    {
        if (pendingCount == 0) return;
        await Send(pending, 0, pendingCount).ConfigureAwait(false);
        pendingCount = 0;
    }

    private async Task Send(byte[] bytes, int offset, int count)
    {
        token.ThrowIfCancellationRequested();
        if (asynchronous) await output.WriteAsync(bytes, offset, count, token).ConfigureAwait(false);
        else output.Write(bytes, offset, count);
        Written += count;
        token.ThrowIfCancellationRequested();
    }
}
