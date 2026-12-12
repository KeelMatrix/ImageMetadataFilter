# KeelMatrix.ImageMetadataFilter

![Status: Unreleased](https://img.shields.io/badge/Status-Unreleased-yellow)

Remove descriptive metadata from supported still JPEG and PNG uploads in .NET. The filter reads and writes caller-owned streams, keeps compressed image data intact and rebuilds only selected presentation metadata. It can refuse an image. **Publish only after success. Discard the destination after refusal, cancellation or an I/O error.** Retained ICC color profiles and visible pixels can still identify people.

> [!IMPORTANT]
> This project is currently under active development and has not yet
> been released. The NuGet package is not available at this time.
> Installation instructions are provided in anticipation of the first
> public release.

## Installation (Coming Soon)

```sh
dotnet add package KeelMatrix.ImageMetadataFilter --version 0.1.0
```

## Filter a small upload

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

For larger uploads, supply a private file or object and commit it after success. Use an empty staging destination or manage its existing suffix yourself. From a source checkout with the package available to restore, run the Upload sample with a JPEG and a PNG.

```sh
dotnet run --project samples/Upload -f net10.0 -- tests/KeelMatrix.ImageMetadataFilter.Tests/Fixtures/base.jpg tests/KeelMatrix.ImageMetadataFilter.Tests/Fixtures/rgb.png
```

It prints “Filtered JPEG and PNG. A refused upload published zero bytes.”

## Stream contract

`Filter(input, output, options)` is synchronous. `FilterAsync(input, output, options, cancellationToken)` uses asynchronous reads and writes with the supplied token. Both start at the current positions, require readable and writable non-overlapping streams, and consume one image followed by EOF. Calls on separate streams can share options. The library never seeks, truncates, closes or flushes the caller's streams. A successful return means writes completed. The caller handles flushing, durable storage and publication. Cancellation and caller I/O exceptions propagate. A stream that ignores cancellation can still block.

`InputBytesConsumed` includes read-ahead. `FailureOffset` is a logical position relative to the starting byte, when known. `OutputBytesWritten` counts completed writes, including a possible prefix on refusal. At the input limit the filter may read one byte to distinguish EOF from overflow. On refusal, orientation is null and preservation flags are empty.

## Formats and presentation

* **JPEG** admits 8-bit baseline and progressive DCT with one or three components. Retained codec segments, entropy, stuffing, marker fill, restart bytes, complete ICC segments and recognized Adobe APP14 data pass through. APP14 accepts version 100 or 101, optional blend-downsampling flag, zero required flags, and transform 0 or 1 consistent with the frame and JFIF. An optional JFIF APP0 must be the first segment after the start marker and can occur only once. With JFIF, the frame must use component ID 1 for grayscale or IDs 1, 2, 3 in that order for color. Misplaced or duplicate JFIF headers and mismatched IDs before scan data return `MalformedContainer`. Without JFIF, other consistent frame and scan IDs are accepted. The filter retains JFIF density and aspect and drops its thumbnail. Comments, original EXIF and standard XMP are removed. Unknown APP segments, MPF/MPO, gain maps, extended XMP, CMYK/YCCK, unsupported coding modes and metadata after scan data refuse.
* **PNG** admits still grayscale, RGB, indexed, gray-alpha and RGBA, including legal bit depths and interlace. The filter checks chunk CRCs, order and framing. It checks both physical dimension axes against 2³¹−1 and preserves the original sample words in transparency and background chunks, including unused high bits. It keeps IDAT boundaries and bytes, palette, transparency, ICC, sRGB, gamma, chromaticities, significant bits, background and physical dimensions. Text and timestamps are removed. APNG, HDR extensions, authentication chunks, unknown chunks, raw profiles, compressed XMP and metadata after IDAT refuse.
* **EXIF** in JPEG APP1 and PNG eXIf follows the same rules. The filter rebuilds orientation, X/Y resolution, resolution unit, YCbCr positioning, color space, gamma and interoperability index when present. Rational values retain their numerator and denominator. The reader follows only IFD0, ExifIFD and InteropIFD. It discards GPS, MakerNotes, thumbnails, private tags and trailing directories. A second EXIF carrier refuses even if identical.
  * In the first TIFF directory (IFD0), any of `TransferFunction`, `WhitePoint`, `PrimaryChromaticities`, `YCbCrCoefficients` or `ReferenceBlackWhite` causes `UnsupportedFeature`.
  * The filter returns `AmbiguousPresentation` when EXIF `ColorSpace` is sRGB (value 1) and `InteropIndex` is `R03`, or when Adobe RGB (nonstandard value 2) is paired with `R98`. It retains the pairs 1 with `R98` and 2 with `R03`.
* **XMP** can supply TIFF orientation through multiple standard UTF-8 packets. Matching values collapse and conflicting values refuse. PNG XMP uses uncompressed iTXt with empty language and translated keyword. Other valid localized iTXt is removed.
* **Color** preserves ICC bytes, which can contain identifying strings. JPEG ICC may span multiple APP2 segments in any order. Every sequence number from 1 through the declared total must appear once. PNG permits a single iCCP. PNG iCCP and sRGB together refuse. If sRGB is present, gAMA and cHRM must agree with the standard sRGB values. ICC with fallback gamma or chromaticities is retained. The filter does not decode pixels, inflate image data or validate the semantics of a profile. A decoder still needs its own memory, format and security limits. Appearance can vary across renderers.

The following XMP fields refuse as `UnsupportedFeature` whether written as attributes or elements. XML namespace prefixes can vary.

| Namespace URI | Local names |
| --- | --- |
| `http://ns.adobe.com/tiff/1.0/` | XResolution, YResolution, ResolutionUnit, YCbCrPositioning, YCbCrCoefficients, ReferenceBlackWhite, TransferFunction, WhitePoint, PrimaryChromaticities, PhotometricInterpretation |
| `http://ns.adobe.com/exif/1.0/` | ColorSpace |
| `http://cipa.jp/exif/1.0/` | Gamma |
| `http://ns.adobe.com/photoshop/1.0/` | ICCProfile |
| `http://ns.adobe.com/hdr-gain-map/1.0/` | All fields |
| `http://ns.adobe.com/xmp/note/` | HasExtendedXMP |

## Refusals and limits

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

Discard staged output on every refusal. Reject malformed inputs and conflicting presentation. For a limit refusal, compare the reported category with your configured ceilings. Retry with a fresh staging destination only if a larger limit fits your application policy and the library maximum. Profile limits measure stored bytes. A downstream decoder must set its own decompression budget.

Every `ImageFilterOptions` constructor argument accepts a positive value up to its default below. Independent ceilings intersect. All count per operation except the per-carrier and per-document limits indicated.

| Option | Default | Applies to |
| --- | ---: | --- |
| MaxInputBytes | 268435456 | Physical input, plus a single EOF/overflow probe |
| MaxMetadataCarrierBytes | 8388608 | Each JPEG APP/COM or PNG non-IDAT payload |
| MaxTotalMetadataBytes | 16777216 | Sum of those payloads, including retained metadata |
| MaxIccProfileBytes | 8388608 | Combined JPEG profile data across APP2 segments, or compressed profile bytes in PNG iCCP, excluding carrier wrappers |
| MaxContainerCount | 10000 | Markers or chunks |
| MaxExifDirectoryEntries | 4096 | All entries across followed directories |
| MaxXmpCarrierBytes | 262144 | Source bytes per XMP carrier |
| MaxXmpCharacters | 262144 | Decoded XML characters per document |
| MaxXmpDepth | 64 | Nested elements, root at one |
| MaxXmpNodesAndAttributes | 10000 | All reader nodes and attributes across packets |

JPEG quantization tables (DQT), Huffman tables (DHT) and restart intervals (DRI) use bounded working storage, including repeated definitions before and between scans. JPEG scan data and marker fill also use bounded storage when asynchronous writes pause. Each marker, including a restart, counts once toward `MaxContainerCount` regardless of fill length. Stuffed bytes in scan data do not count as markers. A quantization table used by a component must stay consistent across that component's scans. Your staging stream and downstream decoder need their own memory budgets.

When JPEG scan data ends without a terminal marker, the failure offset is the logical end of the input, including an unfinished marker prefix. An invalid restart reports its marker offset.

A successful output grows by at most 1024 bytes. Result counters count removed original EXIF carriers, standard XMP packets, JPEG comments, other PNG text, PNG timestamps and nonempty JFIF thumbnails. Flags describe retained orientation, ICC and the seven other selected EXIF fields.

## Compatibility and alternatives

The package contains `net10.0` and `netstandard2.0` assets and uses only framework libraries at runtime. The test matrix targets .NET 10 on Windows, Linux and macOS and .NET Framework 4.8.1 on Windows. AOT, trimming, browser and mobile deployments are unqualified.

This library performs no file, process or network I/O of its own and sends no telemetry. Pixels, filenames, host logs and storage headers remain outside its scope. Use ExifTool when broader format support or configurable policies matter. Its stream command can remove metadata while copying orientation and color tags, and an integrating application owns the child process and partial output. Use a decoder when resizing or rotating pixels is part of the job. [ExifTool documentation](https://exiftool.org/exiftool_pod.html)

See the [privacy policy](PRIVACY.md) for retained data and telemetry, and the [security policy](SECURITY.md) for private vulnerability reporting.
