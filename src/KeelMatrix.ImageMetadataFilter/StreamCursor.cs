using System.Runtime.CompilerServices;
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

    // Await the caller's read directly. Short, genuinely asynchronous reads must not
    // create a second completion object per refill.
    internal readonly struct Availability(StreamCursor cursor, Task<int>? read) : ICriticalNotifyCompletion
    {
        public Availability GetAwaiter() => this;
        public bool IsCompleted => read == null || read.IsCompleted;
        public void OnCompleted(Action continuation) => read!.ConfigureAwait(false).GetAwaiter().OnCompleted(continuation);
        public void UnsafeOnCompleted(Action continuation) => read!.ConfigureAwait(false).GetAwaiter().UnsafeOnCompleted(continuation);
        public bool GetResult()
        {
            if (read != null) cursor.CompleteRead(read.GetAwaiter().GetResult());
            return cursor.Start < cursor.End;
        }
    }

    internal Availability Available()
    {
        token.ThrowIfCancellationRequested();
        if (Start != End) return new(this, null);
        long remaining = limit - Consumed;
        int request = remaining == 0 ? 1 : (int)Math.Min(BlockSize, remaining);
        if (asynchronous) return new(this, input.ReadAsync(Buffer, 0, request, token));
        CompleteRead(input.Read(Buffer, 0, request));
        return new(this, null);
    }

    private void CompleteRead(int count)
    {
        Start = 0;
        End = count;
        Consumed += count;
        token.ThrowIfCancellationRequested();
        if (Consumed > limit) throw new Refusal(InputLimitExceeded);
    }

    internal async Task<int> Next()
    {
        if (!await Available()) throw new Refusal(MalformedContainer);
        return Buffer[Start++];
    }

    internal int Take(byte[] target, int offset, int count)
    {
        int take = Math.Min(count, End - Start);
        System.Buffer.BlockCopy(Buffer, Start, target, offset, take);
        Start += take;
        return take;
    }

    internal async Task Read(byte[] bytes, int offset, int count)
    {
        while (count > 0)
        {
            if (!await Available()) throw new Refusal(MalformedContainer);
            int take = Take(bytes, offset, count);
            offset += take;
            count -= take;
        }
    }

    internal int WriteRoom => BlockSize - pendingCount;

    internal Task Write(byte[] bytes, int offset, int count)
    {
        token.ThrowIfCancellationRequested();
        if (count > WriteRoom) return WriteBlocks(bytes, offset, count);
        System.Buffer.BlockCopy(bytes, offset, pending, pendingCount, count);
        pendingCount += count;
        return pendingCount == BlockSize ? Drain() : Task.CompletedTask;
    }

    private async Task WriteBlocks(byte[] bytes, int offset, int count)
    {
        while (count > 0)
        {
            int take = Math.Min(count, WriteRoom);
            await Write(bytes, offset, take).ConfigureAwait(false);
            count -= take;
            offset += take;
        }
    }

    internal async Task Fill(byte value, long count)
    {
        while (count > 0)
        {
            int take = (int)Math.Min(count, WriteRoom);
            await FillBlock(value, take).ConfigureAwait(false);
            count -= take;
        }
    }

    internal Task FillBlock(byte value, int count)
    {
        token.ThrowIfCancellationRequested();
        for (int i = 0; i < count; i++) pending[pendingCount + i] = value;
        pendingCount += count;
        return pendingCount == BlockSize ? Drain() : Task.CompletedTask;
    }

    internal Task Drain()
    {
        token.ThrowIfCancellationRequested();
        int count = pendingCount;
        if (count == 0) return Task.CompletedTask;
        // The parser awaits this task before touching pending again. A write fault
        // or cancellation propagates to the caller before any result can be returned.
        Task completion = Task.CompletedTask;
        if (asynchronous) completion = output.WriteAsync(pending, 0, count, token);
        else output.Write(pending, 0, count);
        pendingCount = 0;
        Written += count;
        return completion;
    }
}
