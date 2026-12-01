# Changelog

This file records user-visible changes to KeelMatrix.ImageMetadataFilter.

## [Unreleased]

### Added

- Filter supported JPEG and still PNG streams with bounded resource use and typed refusals.
- Preserve compressed image bytes, selected presentation metadata and ICC profiles. Validate JFIF header placement and frame component identifiers in JPEG inputs.
- Report completed byte and removal counts for synchronous and asynchronous callers.
