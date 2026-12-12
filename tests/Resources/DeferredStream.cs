class DeferredStream(byte[]? source, int blockSize, int outputSize = 0) : Stream
{
    private readonly TaskCompletionSource<int>[] completions = Enumerable.Range(0, (source?.Length ?? outputSize) / blockSize + 3)
        .Select(_ => new TaskCompletionSource<int>()).ToArray();
    private int operation, position, pendingSize;
    internal int Operations => operation;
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
    internal bool Complete(Exception? fault = null)
    {
        var completion = pending;
        if (completion == null) return false;
        pending = null;
        if (fault == null) completion.SetResult(pendingSize);
        else completion.SetException(fault);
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
#if NETFRAMEWORK
        for (int i = 0; i < count; i++)
            if (buffer[offset + i] != expected[Compared + i])
                throw new InvalidDataException("JPEG byte difference.");
#else
        if (!buffer.AsSpan(offset, count).SequenceEqual(expected.AsSpan(Compared, count)))
            throw new InvalidDataException("JPEG byte difference.");
#endif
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
