namespace KeelMatrix.ImageMetadataFilter;

/// <summary>Presentation information retained on success.</summary>
[Flags]
public enum ImagePresentationFields
{
    /// <summary>No selected fields.</summary>
    None = 0,
    /// <summary>Resolved orientation.</summary>
    Orientation = 1,
    /// <summary>Embedded profile bytes.</summary>
    IccProfile = 2,
    /// <summary>EXIF color space.</summary>
    ExifColorSpace = 4,
    /// <summary>EXIF gamma rational.</summary>
    ExifGamma = 8,
    /// <summary>Interoperability index.</summary>
    ExifInteropIndex = 16,
    /// <summary>Horizontal resolution rational.</summary>
    ExifXResolution = 32,
    /// <summary>Vertical resolution rational.</summary>
    ExifYResolution = 64,
    /// <summary>Resolution unit.</summary>
    ExifResolutionUnit = 128,
    /// <summary>Chroma positioning.</summary>
    ExifYCbCrPositioning = 256,
}
