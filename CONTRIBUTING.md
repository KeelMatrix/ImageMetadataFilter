# Contributing

Use the SDK selected by `global.json` and PowerShell 7.4 or later. On Windows the consumer checks also run on .NET Framework 4.8.1.

## Making changes

Add a small synthetic regression for behavior changes and update the repository and package READMEs when consumer instructions change. Maintain the baseline pair in `src/KeelMatrix.ImageMetadataFilter`. Record new declarations in `PublicAPI.Unshipped.txt` and promote the reviewed release surface to `PublicAPI.Shipped.txt` when preparing a release.

## Validation

From the repository root, run `dotnet test -c Release` for behavior changes. Run `pwsh ./build/Validate.ps1 -DevelopmentPackage` to build, inspect and install the package locally, including in a checkout without the release icon. The normal shipping path, `pwsh ./build/Validate.ps1`, requires the root package icon. For the allocation and memory checks, add `-MeasureResources`.

Include the relevant commands and results in your pull request. Follow the [Code of Conduct](CODE_OF_CONDUCT.md) for community participation and use the [security policy](SECURITY.md) for private vulnerability reports.
