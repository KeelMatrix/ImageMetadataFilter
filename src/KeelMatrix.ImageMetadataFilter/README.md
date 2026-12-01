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

Stage privately and discard all output after refusal, cancellation or I/O failure. You own the streams and final flush. APNG, WebP, unknown carriers and conflicting presentation can refuse. ICC data, selected EXIF fields and visible pixels remain. Decoding and storage privacy are separate caller responsibilities. Includes net10.0 and netstandard2.0 assets with no external runtime packages or telemetry. [Supported formats, limits and error categories](https://github.com/KeelMatrix/ImageMetadataFilter/blob/main/README.md)
