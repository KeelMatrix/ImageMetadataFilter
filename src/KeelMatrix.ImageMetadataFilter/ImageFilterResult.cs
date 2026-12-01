namespace KeelMatrix.ImageMetadataFilter;

/// <summary>Outcome and completed I/O counts. Discard the destination on any failure.</summary>
public sealed class ImageFilterResult
{
    internal ImageFilterResult(Operation op, ImageFilterFailure failure)
    {
        Failure = failure;
        Format = op.Format;
        FailureOffset = Succeeded || Format == ImageFilterFormat.Unknown ? null : op.Location;
        InputBytesConsumed = op.IO.Consumed;
        OutputBytesWritten = op.IO.Written;
        RemovedMetadata = new(op);
        if (Succeeded)
        {
            PreservedFields = op.Presentation.Fields;
            Orientation = op.Presentation.Orientation;
        }
    }

    /// <summary>True when the filtered output is complete.</summary>
    public bool Succeeded => Failure == ImageFilterFailure.None;
    /// <summary>Detected format.</summary>
    public ImageFilterFormat Format { get; }

    /// <summary>Failure category, or None on success.</summary>
    public ImageFilterFailure Failure { get; }

    /// <summary>Logical offset relative to the start of this image, when known.</summary>
    public long? FailureOffset { get; }

    /// <summary>Bytes returned by underlying reads, including read-ahead.</summary>
    public long InputBytesConsumed { get; }

    /// <summary>Bytes in completed underlying writes.</summary>
    public long OutputBytesWritten { get; }

    /// <summary>Resolved orientation, when present on success.</summary>
    public byte? Orientation { get; }

    /// <summary>Selected fields retained on success.</summary>
    public ImagePresentationFields PreservedFields { get; }

    /// <summary>Completed removal counts.</summary>
    public ImageMetadataRemovalCounts RemovedMetadata { get; }
}
