namespace KeelMatrix.ImageMetadataFilter;

/// <summary>Completed removals from original carriers.</summary>
public sealed class ImageMetadataRemovalCounts
{
    internal ImageMetadataRemovalCounts(Operation op)
    {
        ExifContainers = op.ExifContainers;
        XmpPackets = op.XmpPackets;
        JpegComments = op.JpegComments;
        PngTextChunks = op.PngTextChunks;
        PngTimeChunks = op.PngTimeChunks;
        JfifThumbnails = op.JfifThumbnails;
    }

    /// <summary>Original EXIF carriers, including those replaced by reconstructed EXIF.</summary>
    public int ExifContainers { get; }

    /// <summary>Recognized standard XMP packets.</summary>
    public int XmpPackets { get; }

    /// <summary>JPEG comment segments.</summary>
    public int JpegComments { get; }

    /// <summary>PNG text chunks other than recognized XMP.</summary>
    public int PngTextChunks { get; }

    /// <summary>PNG timestamp chunks.</summary>
    public int PngTimeChunks { get; }

    /// <summary>Nonempty embedded JFIF thumbnails.</summary>
    public int JfifThumbnails { get; }
}
