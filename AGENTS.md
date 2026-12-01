# Working in this repository

The shipping library lives in `src/KeelMatrix.ImageMetadataFilter`. Start with the public API and the parser for the affected format. Run focused cases from `tests/KeelMatrix.ImageMetadataFilter.Tests`, then run `pwsh ./build/Validate.ps1` for shared behavior or package changes. Keep both frameworks, package documentation and the upload sample aligned. Include the commands and results when submitting changes.
