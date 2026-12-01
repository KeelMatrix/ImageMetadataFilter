namespace KeelMatrix.ImageMetadataFilter;

/// <summary>Immutable per-image ceilings. Each argument can be lowered to any positive value.</summary>
public sealed class ImageFilterOptions
{
    internal static readonly ImageFilterOptions Default = new();

    /// <summary>Configures the independent byte and structure budgets.</summary>
    public ImageFilterOptions(
        long maxInputBytes = 268435456,
        int maxMetadataCarrierBytes = 8388608,
        long maxTotalMetadataBytes = 16777216,
        int maxIccProfileBytes = 8388608,
        int maxContainerCount = 10000,
        int maxExifDirectoryEntries = 4096,
        int maxXmpCarrierBytes = 262144,
        long maxXmpCharacters = 262144,
        int maxXmpDepth = 64,
        int maxXmpNodesAndAttributes = 10000)
    {
        if (maxInputBytes is <= 0 or > 268435456) throw new ArgumentOutOfRangeException(nameof(maxInputBytes));
        MaxInputBytes = maxInputBytes;
        if (maxMetadataCarrierBytes is <= 0 or > 8388608) throw new ArgumentOutOfRangeException(nameof(maxMetadataCarrierBytes));
        MaxMetadataCarrierBytes = maxMetadataCarrierBytes;
        if (maxTotalMetadataBytes is <= 0 or > 16777216) throw new ArgumentOutOfRangeException(nameof(maxTotalMetadataBytes));
        MaxTotalMetadataBytes = maxTotalMetadataBytes;
        if (maxIccProfileBytes is <= 0 or > 8388608) throw new ArgumentOutOfRangeException(nameof(maxIccProfileBytes));
        MaxIccProfileBytes = maxIccProfileBytes;
        if (maxContainerCount is <= 0 or > 10000) throw new ArgumentOutOfRangeException(nameof(maxContainerCount));
        MaxContainerCount = maxContainerCount;
        if (maxExifDirectoryEntries is <= 0 or > 4096) throw new ArgumentOutOfRangeException(nameof(maxExifDirectoryEntries));
        MaxExifDirectoryEntries = maxExifDirectoryEntries;
        if (maxXmpCarrierBytes is <= 0 or > 262144) throw new ArgumentOutOfRangeException(nameof(maxXmpCarrierBytes));
        MaxXmpCarrierBytes = maxXmpCarrierBytes;
        if (maxXmpCharacters is <= 0 or > 262144) throw new ArgumentOutOfRangeException(nameof(maxXmpCharacters));
        MaxXmpCharacters = maxXmpCharacters;
        if (maxXmpDepth is <= 0 or > 64) throw new ArgumentOutOfRangeException(nameof(maxXmpDepth));
        MaxXmpDepth = maxXmpDepth;
        if (maxXmpNodesAndAttributes is <= 0 or > 10000) throw new ArgumentOutOfRangeException(nameof(maxXmpNodesAndAttributes));
        MaxXmpNodesAndAttributes = maxXmpNodesAndAttributes;
    }

    /// <summary>Maximum input bytes.</summary>
    public long MaxInputBytes { get; }

    /// <summary>Maximum payload bytes per metadata carrier.</summary>
    public int MaxMetadataCarrierBytes { get; }

    /// <summary>Maximum aggregate metadata payload bytes.</summary>
    public long MaxTotalMetadataBytes { get; }

    /// <summary>Maximum combined JPEG ICC data bytes or compressed PNG iCCP data bytes, excluding wrappers.</summary>
    public int MaxIccProfileBytes { get; }

    /// <summary>Maximum container markers or chunks.</summary>
    public int MaxContainerCount { get; }

    /// <summary>Maximum entries across traversed TIFF directories.</summary>
    public int MaxExifDirectoryEntries { get; }

    /// <summary>Maximum bytes per XMP carrier.</summary>
    public int MaxXmpCarrierBytes { get; }

    /// <summary>Maximum decoded characters per XML document.</summary>
    public long MaxXmpCharacters { get; }

    /// <summary>Maximum nested elements including the root.</summary>
    public int MaxXmpDepth { get; }

    /// <summary>Maximum XML nodes and attributes across packets.</summary>
    public int MaxXmpNodesAndAttributes { get; }
}
