# Changelog

This file records user-visible changes to KeelMatrix.ImageMetadataFilter.

## [Unreleased]

### Added

- Filter supported JPEG and still PNG streams with typed refusals and bounded working storage, including repeated JPEG tables, restart interval headers and fill before restart markers.
- Preserve compressed image bytes, selected presentation metadata and ICC profiles. Validate JFIF header placement and frame component identifiers in JPEG inputs.
- Report completed byte and removal counts for synchronous and asynchronous callers.
