using Xunit;
using static KeelMatrix.ImageMetadataFilter.Tests.Images;
using static KeelMatrix.ImageMetadataFilter.ImageFilterFailure;

namespace KeelMatrix.ImageMetadataFilter.Tests;

public class StreamTests
{
    // Wrap a stream at a nonzero position. Every forbidden call fails immediately.
    private sealed class Guard(Stream inner, bool read, bool asyncOnly, bool seekable, int block, CancellationToken expected = default) : Stream
    {
        internal Action? AfterRead;
        internal Exception? WriteError;
        internal long Bytes;
        public override bool CanRead => read;
        public override bool CanWrite => !read;
        public override bool CanSeek => seekable;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        protected override void Dispose(bool disposing) => throw new NotSupportedException();
        private int Take(byte[] b, int o, int n)
        {
            int r = inner.Read(b, o, Math.Min(n, block)); Bytes += r; AfterRead?.Invoke(); return r;
        }
        private void Send(byte[] b, int o, int n)
        {
            if (WriteError != null) throw WriteError;
            inner.Write(b, o, n); Bytes += n;
        }
        public override int Read(byte[] b, int o, int n) { Assert.False(asyncOnly); return Take(b, o, n); }
        public override void Write(byte[] b, int o, int n) { Assert.False(asyncOnly); Send(b, o, n); }
        public override async Task<int> ReadAsync(byte[] b, int o, int n, CancellationToken t)
        {
            Assert.True(asyncOnly); Assert.Equal(expected, t); await Task.Yield(); return Take(b, o, n);
        }
        public override async Task WriteAsync(byte[] b, int o, int n, CancellationToken t)
        {
            Assert.True(asyncOnly); Assert.Equal(expected, t); await Task.Yield(); Send(b, o, n);
        }
    }

    [Fact]
    public async Task CurrentPositionsAndStreamOwnership()
    {
        foreach (bool asyncIO in new[] { true, false })
            foreach (bool seekIn in new[] { true, false })
                foreach (bool seekOut in new[] { true, false })
                    foreach (var file in new[] { "rgb.png", "fill-rst.jpg" })
                    {
                        var bytes = Fixture(file);
                        using var source = new MemoryStream(Join([22, 23], bytes)); source.Position = 2;
                        using var target = new MemoryStream(); target.WriteByte(42);
                        var i = new Guard(source, true, asyncIO, seekIn, 1); var o = new Guard(target, false, asyncIO, seekOut, 1);
                        var r = asyncIO ? await ImageMetadataFilter.FilterAsync(i, o) : ImageMetadataFilter.Filter(i, o);
                        Assert.True(r.Succeeded);
                        Assert.Equal(bytes.Length, i.Bytes);
                        Assert.Equal(bytes.Length, o.Bytes);
                        Assert.Equal(Join([42], bytes), target.ToArray());
                    }
    }

    [Theory]
    [InlineData("base.jpg")]
    [InlineData("progressive.jpg")]
    [InlineData("restart-base.jpg")]
    [InlineData("fill-rst.jpg")]
    public async Task EntropyLocationsAreRelativeAndIndependentOfReadSize(string file)
    {
        byte[] scan = Fixture(file)[..^2];
        foreach (byte[] tail in new byte[][] { [], [255, 0], [255, 255], [255, 255, 0xd7] })
        {
            bool wrongRestart = tail.LastOrDefault() == 0xd7;
            byte[] source = Join([42, 43], scan, tail);
            foreach (int block in new[] { 1, 7, 65536 })
                foreach (bool asyncIO in new[] { false, true })
                {
                    using var memory = new MemoryStream(source) { Position = 2 };
                    var input = new Guard(memory, true, asyncIO, false, block);
                    var result = asyncIO ? await ImageMetadataFilter.FilterAsync(input, Stream.Null) :
                        ImageMetadataFilter.Filter(input, Stream.Null);
                    Assert.Equal(MalformedContainer, result.Failure);
                    Assert.Equal(scan.Length + (wrongRestart ? 0 : tail.Length), result.FailureOffset);
                }
        }
    }

    [Fact]
    public async Task CancellationAndWriteFaultsPropagate()
    {
        var cts = new CancellationTokenSource(); var bytes = Fixture("base.jpg");
        var i = new Guard(new MemoryStream(bytes), true, true, false, 1, cts.Token);
        var o = new Guard(new MemoryStream(), false, true, false, 1, cts.Token);
        i.AfterRead = () => { if (i.Bytes == 90) cts.Cancel(); };
        var e = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ImageMetadataFilter.FilterAsync(i, o, cancellationToken: cts.Token));
        Assert.Equal(cts.Token, e.CancellationToken);
        long prior = i.Bytes;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ImageMetadataFilter.FilterAsync(i, o, cancellationToken: cts.Token));
        Assert.Equal(prior, i.Bytes);
        var error = new IOException("caller stream failure");
        o = new Guard(new MemoryStream(), false, true, false, 1) { WriteError = error };
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => ImageMetadataFilter.FilterAsync(new MemoryStream(bytes), o)));
    }

    [Fact]
    public void ReadAheadLimitAndIndependentBudgets()
    {
        var bytes = Fixture("rgb.png");
        var exact = new ImageFilterOptions(maxInputBytes: bytes.Length, maxContainerCount: 3, maxTotalMetadataBytes: 13, maxMetadataCarrierBytes: 13);
        Assert.True(Filter(bytes, exact).result.Succeeded);
        var overflow = Filter(Join(bytes, [0, 0, 0]), exact).result;
        Assert.Equal(InputLimitExceeded, overflow.Failure);
        Assert.Equal(bytes.Length + 1, overflow.InputBytesConsumed);
        var trailer = Filter(Join(bytes, [0, 0, 0])).result;
        Assert.Equal(MalformedContainer, trailer.Failure); Assert.Equal(bytes.Length, trailer.FailureOffset);
        Assert.Equal(bytes.Length + 3, trailer.InputBytesConsumed);
        Assert.Equal(ContainerLimitExceeded, Filter(bytes, new(maxContainerCount: 2)).result.Failure);
        Assert.Equal(MetadataLimitExceeded, Filter(bytes, new(maxTotalMetadataBytes: 12)).result.Failure);
        Assert.Equal(MetadataLimitExceeded, Filter(bytes, new(maxMetadataCarrierBytes: 12)).result.Failure);
        Assert.Equal(UnsupportedFormat, Filter([]).result.Failure);
        foreach (int len in new[] { 1, 2, 7 }) Assert.Equal(MalformedContainer, Filter(bytes[..len]).result.Failure);
        Assert.Throws<ArgumentException>(() => { using var s = new MemoryStream(); ImageMetadataFilter.Filter(s, s); });
    }

    [Fact]
    public void SmallInputBudgetPreventsSpeculativeCarrierAllocation()
    {
        var prefix = Join(Fixture("rgb.png")[..33], new byte[] { 0, 128, 0, 0 }, "eXIf"u8.ToArray());
        var options = new ImageFilterOptions(maxInputBytes: prefix.Length + 8);
        Filter(prefix, options);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var truncated = Filter(prefix, options).result;
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1024 * 1024);
        Assert.Equal(MalformedContainer, truncated.Failure);
        Assert.Equal(InputLimitExceeded, Filter(Join(prefix, new byte[9]), options).result.Failure);
    }

    [Fact]
    public async Task InterruptedImageDataRequiresDiscardingAlreadyWrittenBytes()
    {
        var raw = Fixture("rgb.png");
        var source = Join(raw[..33], Chunk("IDAT", new byte[180000]), raw[^12..]);
        var damaged = (byte[])source.Clone(); damaged[^13] ^= 1;
        var (refused, prefix) = Filter(damaged);
        Assert.Equal(MalformedContainer, refused.Failure);
        Assert.InRange(refused.OutputBytesWritten, 65536, source.Length - 1);
        Assert.Equal(refused.OutputBytesWritten, prefix.Length);
        Assert.Null(refused.Orientation);
        using var cts = new CancellationTokenSource();
        var input = new Guard(new MemoryStream(source), true, true, false, 16384, cts.Token);
        var output = new Guard(new MemoryStream(), false, true, false, 1, cts.Token);
        input.AfterRead = () => { if (input.Bytes > 100000) cts.Cancel(); };
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ImageMetadataFilter.FilterAsync(input, output, cancellationToken: cts.Token));
        Assert.Equal(cts.Token, error.CancellationToken);
        Assert.InRange(output.Bytes, 65536, source.Length - 1);
    }

    [Fact]
    public async Task OptionsAreIndependentAndShareable()
    {
        var constructor = Assert.Single(typeof(ImageFilterOptions).GetConstructors());
        var defaults = constructor.GetParameters().Select(p => p.DefaultValue).ToArray();
        for (int i = 0; i < defaults.Length; i++) foreach (long x in new[] { 0L, Convert.ToInt64(defaults[i]) + 1 })
        {
            var args = (object?[])defaults.Clone(); args[i] = Convert.ChangeType(x, defaults[i]!.GetType());
            var e = Assert.Throws<System.Reflection.TargetInvocationException>(() => constructor.Invoke(args));
            Assert.IsType<ArgumentOutOfRangeException>(e.InnerException);
        }
        var options = new ImageFilterOptions(maxContainerCount: 8); var source = Fixture("rgb.png");
        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => Filter(source, options).result)));
        Assert.All(results, r => Assert.True(r.Succeeded));
    }
}
