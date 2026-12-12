# KeelMatrix.ImageMetadataFilter

Filter supported JPEG and still PNG metadata through caller-owned streams without re-encoding compressed image data.

```sh
dotnet add package KeelMatrix.ImageMetadataFilter --version 0.1.0
```

In a new .NET 10 console app, save the [MIT-licensed test JPEG](https://github.com/KeelMatrix/ImageMetadataFilter/blob/main/tests/KeelMatrix.ImageMetadataFilter.Tests/Fixtures/base.jpg) as `sample.jpg` in the working directory. Use this code in `Program.cs`. A successful run writes `sample.filtered.jpg`.

```csharp
using KeelMatrix.ImageMetadataFilter;

using var input = File.OpenRead("sample.jpg");
using var staged = new MemoryStream();
var result = await ImageMetadataFilter.FilterAsync(input, staged);
if (!result.Succeeded)
{
    var location = result.FailureOffset is long offset ? $" at byte {offset}" : "";
    Console.Error.WriteLine($"Upload refused ({result.Failure}){location}.");
    return;
}
staged.Position = 0;
using var published = File.Create("sample.filtered.jpg");
await staged.CopyToAsync(published);
```

Stage privately and discard all output after refusal, cancellation or I/O failure. You own the streams and final flush. JPEG tables, restart interval headers and marker fill use bounded working storage even when asynchronous writes pause. Each marker counts once toward the container limit regardless of fill length. If a JPEG includes JFIF, its header must immediately follow the start marker, and the frame must use component ID 1 for grayscale or IDs 1, 2, 3 in order for color. APNG, WebP, unknown carriers and conflicting presentation can refuse. ICC data, selected EXIF fields and visible pixels remain. Decoding and storage privacy are separate caller responsibilities. See the [supported formats and EXIF refusal rules](https://github.com/KeelMatrix/ImageMetadataFilter/blob/main/README.md#formats-and-presentation) and [limits and error categories](https://github.com/KeelMatrix/ImageMetadataFilter/blob/main/README.md#refusals-and-limits).

Includes net10.0 and netstandard2.0 assets with no external runtime packages or telemetry. Report vulnerabilities privately using the [security policy](https://github.com/KeelMatrix/ImageMetadataFilter/blob/main/SECURITY.md).
