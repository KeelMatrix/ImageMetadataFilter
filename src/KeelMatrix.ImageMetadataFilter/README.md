# KeelMatrix.ImageMetadataFilter

Filter supported JPEG and still PNG metadata through caller-owned streams without re-encoding compressed image data.

```sh
dotnet add package KeelMatrix.ImageMetadataFilter --version 0.1.0
```

```csharp
using KeelMatrix.ImageMetadataFilter;

using var staged = new MemoryStream(); // small upload
var result = await ImageMetadataFilter.FilterAsync(input, staged, cancellationToken: token);
if (!result.Succeeded) return; // reject and discard staged
staged.Position = 0;
await staged.CopyToAsync(destination);
```

Stage privately and discard all output after refusal, cancellation or I/O failure. You own the streams and final flush. APNG, WebP, unknown carriers and conflicting presentation can refuse. ICC data, selected EXIF fields and visible pixels remain. Decoding and storage privacy are separate caller responsibilities. Includes net10.0 and netstandard2.0 assets with no external runtime packages or telemetry. [Supported formats, limits and error categories](https://github.com/KeelMatrix/ImageMetadataFilter/blob/main/README.md)
