namespace KeelMatrix.ImageMetadataFilter;

/// <summary>Filters supported JPEG and PNG metadata without decoding compressed image data.</summary>
public static class ImageMetadataFilter
{
    /// <summary>Filters one image from current positions. Only publish the destination on success.</summary>
    /// <remarks>Supply distinct non-overlapping streams. The caller owns flushing and disposal.</remarks>
    public static ImageFilterResult Filter(Stream input, Stream output, ImageFilterOptions? options = null)
    {
        Validate(input, output);
        return new Operation(input, output, options ?? ImageFilterOptions.Default, false, default).Run().GetAwaiter().GetResult();
    }

    /// <summary>Filters with asynchronous stream I/O. Discard output on refusal, cancellation or error.</summary>
    public static Task<ImageFilterResult> FilterAsync(Stream input, Stream output, ImageFilterOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        Validate(input, output);
        cancellationToken.ThrowIfCancellationRequested();
        return new Operation(input, output, options ?? ImageFilterOptions.Default, true, cancellationToken).Run();
    }

    private static void Validate(Stream input, Stream output)
    {
        if (input == null) throw new ArgumentNullException(nameof(input));
        if (output == null) throw new ArgumentNullException(nameof(output));
        if (ReferenceEquals(input, output)) throw new ArgumentException("Use non-overlapping streams.", nameof(output));
        if (!input.CanRead) throw new ArgumentException("The input must be readable.", nameof(input));
        if (!output.CanWrite) throw new ArgumentException("The output must be writable.", nameof(output));
    }
}
