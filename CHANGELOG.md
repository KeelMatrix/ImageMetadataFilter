# Changelog

This file records user-visible changes to [KeelMatrix.ImageMetadataFilter](README.md#install).

## [Unreleased]

## [0.1.0] - 2026-12-13

### Added

- Filter supported JPEG and still PNG uploads through synchronous or asynchronous .NET streams without decoding or re-encoding the image.
- Remove descriptive metadata such as EXIF GPS coordinates, JPEG comments and PNG text while preserving orientation, ICC profiles and other [selected presentation fields](README.md#formats-and-presentation).
- Inspect removal counts and [refusal reasons](README.md#refusals-and-limits) in `ImageFilterResult`. Publish the output only when `Succeeded` is true.
