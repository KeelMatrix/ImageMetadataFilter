# KeelMatrix.ImageMetadataFilter

Remove descriptive metadata from supported still JPEG and PNG uploads in .NET. The filter reads and writes caller-owned streams, keeps compressed image data intact and rebuilds only selected presentation metadata. It can refuse an image. **Publish only after success. Discard the destination after refusal, cancellation or an I/O error.** Profiles and visible pixels can still identify people.

```sh
dotnet add package KeelMatrix.ImageMetadataFilter --version 0.1.0
```

### Filter a small upload

```csharp
using KeelMatrix.ImageMetadataFilter;

using var input = File.OpenRead("sample.jpg");
using var staged = new MemoryStream();
var result = await ImageMetadataFilter.FilterAsync(input, staged);
if (!result.Succeeded)
{
    Console.Error.WriteLine($"Upload refused ({result.Failure}, offset {result.FailureOffset}).");
    return;
}
staged.Position = 0;
using var published = File.Create("sample.filtered.jpg");
await staged.CopyToAsync(published);
```

For larger uploads, supply a private file or object and commit it after success. Use an empty staging destination or manage its existing suffix yourself. The runnable sample also handles a refusal and exercises both API entry points. [Upload sample](https://github.com/KeelMatrix/ImageMetadataFilter/tree/main/samples/Upload)

### Stream contract

`Filter(input, output, options)` is synchronous. `FilterAsync(input, output, options, cancellationToken)` uses asynchronous reads and writes with the supplied token. Both start at the current positions, require readable and writable non-overlapping streams, and consume one image followed by EOF. Calls on separate streams can share options. The library never seeks, truncates, closes or flushes the caller's streams. A successful return means writes completed. The caller handles flushing, durable storage and publication. Cancellation and caller I/O exceptions propagate. A stream that ignores cancellation can still block.

`InputBytesConsumed` includes read-ahead. `FailureOffset` is a logical position relative to the starting byte, when known. `OutputBytesWritten` counts completed writes, including a possible prefix on refusal. At the input limit the filter may read one byte to distinguish EOF from overflow. On refusal, orientation is null and preservation flags are empty.

### Formats and presentation

* **JPEG** admits 8-bit baseline and progressive DCT with one or three components. Retained codec segments, entropy, stuffing, marker fill, restart bytes, standard ICC segments and Adobe transform data pass through. JFIF retains density and aspect, dropping its thumbnail. Comments, original EXIF and standard XMP are removed. Unknown APP segments, MPF/MPO, gain maps, extended XMP, CMYK/YCCK, unsupported coding modes and metadata after scan data refuse.
* **PNG** admits still grayscale, RGB, indexed, gray-alpha and RGBA, including legal bit depths and interlace. The filter checks chunk CRCs, order and framing. It keeps IDAT boundaries and bytes, palette, transparency, ICC, sRGB, gamma, chromaticities, significant bits, background and physical dimensions. Text and timestamps are removed. APNG, HDR extensions, authentication chunks, unknown chunks, raw profiles, compressed XMP and metadata after IDAT refuse.
* **EXIF** is rebuilt from orientation, X/Y resolution, resolution unit, YCbCr positioning, color space, gamma and interoperability index. Rational values retain their numerator and denominator. The reader follows only IFD0, ExifIFD and InteropIFD. GPS, MakerNotes, thumbnails, private tags and trailing directories are discarded. Standard XMP TIFF orientation may supply the value. Matching values collapse. Conflicting values, duplicate carriers, unsupported presentation tables and recognized additional XMP presentation fields refuse.
* **Color** preserves ICC bytes, which can contain identifying strings. PNG iCCP and sRGB together refuse. If sRGB is present, gAMA and cHRM must agree with the standard sRGB values. ICC with fallback gamma or chromaticities is retained. The filter does not decode pixels, inflate image data or validate the semantics of a profile. A decoder still needs its own memory, format and security limits. Appearance can vary across renderers.

### Refusals and limits

| Outcome | Meaning |
| --- | --- |
| None | The staged output is complete. |
| UnsupportedFormat | Empty or unrecognized input. |
| UnsupportedFeature | The image uses an excluded feature such as APNG. Reject it or deliberately use a broader processor. |
| MalformedContainer | Invalid framing, checksum, required field, XML or trailing bytes. |
| AmbiguousPresentation | Recognized presentation signals disagree. |
| InputLimitExceeded | Input exceeds the configured byte ceiling. |
| MetadataLimitExceeded | A source metadata carrier, profile or aggregate byte ceiling was exceeded. |
| ContainerLimitExceeded | Container, directory, XML node, depth or decoded character ceiling was exceeded. |

Every `ImageFilterOptions` constructor argument accepts a positive value up to its default below. Independent ceilings intersect. All count per operation except the per-carrier and per-document limits indicated.

| Option | Default | Applies to |
| --- | ---: | --- |
| MaxInputBytes | 268435456 | Physical input, plus a single EOF/overflow probe |
| MaxMetadataCarrierBytes | 8388608 | Each JPEG APP/COM or PNG non-IDAT payload |
| MaxTotalMetadataBytes | 16777216 | Sum of those payloads, including retained metadata |
| MaxIccProfileBytes | 8388608 | Profile data excluding carrier wrappers |
| MaxContainerCount | 10000 | Markers or chunks |
| MaxExifDirectoryEntries | 4096 | All entries across followed directories |
| MaxXmpCarrierBytes | 262144 | Source bytes per XMP carrier |
| MaxXmpCharacters | 262144 | Decoded XML characters per document |
| MaxXmpDepth | 64 | Nested elements, root at one |
| MaxXmpNodesAndAttributes | 10000 | All reader nodes and attributes across packets |

A successful output grows by at most 1024 bytes. Result counters count removed original EXIF carriers, standard XMP packets, JPEG comments, other PNG text, PNG timestamps and nonempty JFIF thumbnails. Flags describe retained orientation, ICC and the seven other selected EXIF fields.

### Compatibility and alternatives

The package contains `net10.0` and `netstandard2.0` assets and uses only framework libraries at runtime. The test matrix targets .NET 10 on Windows, Linux and macOS and .NET Framework 4.8.1 on Windows. AOT, trimming, browser and mobile deployments are unqualified.

This library performs no file, process or network I/O of its own and sends no telemetry. Pixels, filenames, host logs and storage headers remain outside its scope. Use ExifTool when broader format support or configurable policies matter. Its stream command can remove metadata while copying orientation and color tags, and an integrating application owns the child process and partial output. Use a decoder when resizing or rotating pixels is part of the job. [ExifTool documentation](https://exiftool.org/exiftool_pod.html)
