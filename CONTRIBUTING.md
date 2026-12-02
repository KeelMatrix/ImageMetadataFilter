# Contributing

Use the SDK selected by `global.json` and PowerShell 7.4 or later. On Windows the consumer checks also run on .NET Framework 4.8.1.

## Making changes

Add a small synthetic regression for behavior changes and update the repository and package READMEs when consumer instructions change. Maintain the baseline pair in `src/KeelMatrix.ImageMetadataFilter`. Record new declarations in `PublicAPI.Unshipped.txt` and promote the reviewed release surface to `PublicAPI.Shipped.txt` when preparing a release.

## Validation

From the repository root, run `dotnet test -c Release` for behavior changes. Run `pwsh ./build/Validate.ps1 -DevelopmentPackage` to build, inspect and install the package locally, including in a checkout without the release icon. The normal shipping path, `pwsh ./build/Validate.ps1`, requires the root package icon. For the allocation and memory checks, add `-MeasureResources`.

GitHub runs shipping validation for pushes to `main` and pull requests targeting `main`. Each Windows, Ubuntu and Intel macOS job builds the package and tests it from a clean install. Ubuntu also runs the allocation and memory checks. Maintainers can run the same matrix manually.

On Windows, the validator's corpus smoke checks that two clean synthetic fixtures, `base.jpg` and `rgb.png`, come back byte-for-byte identical. Their origin is documented in [Test fixtures](tests/KeelMatrix.ImageMetadataFilter.Tests/Fixtures.md). To qualify a specific package against representative photographs, follow [Photo qualification](tests/Corpus/README.md) and review the per-image outcomes and hash report.

For release preparation, set `$tag` to `v` followed by the exact package version and run `./build/Validate.ps1 -ReleaseTag $tag` in PowerShell. Supplying `-ReleaseTag` selects release validation. An empty, null or mismatched tag fails before restore or pack, as does combining the option with `-DevelopmentPackage`. Omit `-ReleaseTag` for ordinary validation. The tag workflow runs the same check. The target entry in CHANGELOG.md must have a release date and describe the capabilities of the first release under Added. Keep pending publication status and development repair history out of that entry.

Include the relevant commands and results in your pull request. Follow the [Code of Conduct](CODE_OF_CONDUCT.md) for community participation. Send vulnerability reports privately using the [security policy](SECURITY.md).
