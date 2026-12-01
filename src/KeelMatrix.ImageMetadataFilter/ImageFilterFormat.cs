namespace KeelMatrix.ImageMetadataFilter;

/// <summary>Image format detected from the input prefix.</summary>
public enum ImageFilterFormat
{
    /// <summary>No recognized prefix.</summary>
    Unknown = 0,
    /// <summary>JPEG marker stream.</summary>
    Jpeg = 1,
    /// <summary>PNG chunk stream.</summary>
    Png = 2,
}
