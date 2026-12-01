namespace KeelMatrix.ImageMetadataFilter;

/// <summary>Outcome of container filtering.</summary>
public enum ImageFilterFailure
{
    /// <summary>Filtering succeeded.</summary>
    None = 0,
    /// <summary>Unrecognized image format.</summary>
    UnsupportedFormat = 1,
    /// <summary>Recognized feature outside the supported profile.</summary>
    UnsupportedFeature = 2,
    /// <summary>Invalid framing, truncation or invalid required field.</summary>
    MalformedContainer = 3,
    /// <summary>Recognized presentation signals conflict.</summary>
    AmbiguousPresentation = 4,
    /// <summary>Input exceeded the byte limit.</summary>
    InputLimitExceeded = 5,
    /// <summary>Metadata exceeded a byte limit.</summary>
    MetadataLimitExceeded = 6,
    /// <summary>Structure or decoded XML exceeded a limit.</summary>
    ContainerLimitExceeded = 7,
}
