# Contributing

Use the SDK selected by `global.json` and PowerShell 7.4 or later. On Windows the consumer checks also run on .NET Framework 4.8.1. Install the Developer Pack and use a Windows x64 Python 3.13 environment with the pinned Pillow wheel. From the repository root, run

```powershell
python -m pip install --only-binary=:all: --require-hashes -r tests/Corpus/requirements-windows.txt
```

## Making changes

Add a small synthetic regression for behavior changes and update the repository and package READMEs when consumer instructions change. Maintain the baseline pair in `src/KeelMatrix.ImageMetadataFilter`. Record new declarations in `PublicAPI.Unshipped.txt` and promote the reviewed release surface to `PublicAPI.Shipped.txt` when preparing a release.

## Validation

From the repository root, run `dotnet test -c Release` for behavior changes. Run `pwsh ./build/Validate.ps1 -DevelopmentPackage` to build, inspect and install the package locally, including in a checkout without the release icon. The normal shipping path, `pwsh ./build/Validate.ps1`, requires the root package icon. For the allocation and memory checks, add `-MeasureResources`.

GitHub runs shipping validation for pushes to `main` and pull requests targeting `main`. Each Windows, Ubuntu and Intel macOS job builds the package and tests it from a clean install. Windows and Ubuntu also run the allocation and memory checks. Maintainers can run the same matrix manually.

Windows validation builds [synthetic inputs](tests/KeelMatrix.ImageMetadataFilter.Tests/Fixtures.md) from [recipes](tests/Corpus/recipes.py) with known outcomes. An independent reader checks the original bytes before filtering and again against the recorded facts after the installed package runs. An unclassified input stops validation. The tests include forged predictions, false reports and damaged outputs. Successful cases compare retained bytes, metadata and pixels from GDI+ and Pillow.

Run [Photo qualification](tests/Corpus/README.md) separately to check a specific package against 200 credited photographs with known container profiles. CI does not download the photo archive.

The resource checks run a warmed 1, 10, 50 and 200 MiB series. JPEG cases vary table density, values, restart intervals and placement across scans. The restart checks on .NET 10 and Windows .NET Framework 4.8.1 compare equal-length images with fill at the end, spread across restart markers or aligned to split markers and stuffed pairs. They compare each output byte and measure synchronous calls and pending 4 or 64 KiB reads with pending 64 KiB writes. The 1 MiB allocation ceiling excludes caller buffers and completion objects. The separate metadata test samples live managed memory.

Keep the root README's unreleased badge, notice and coming-soon installation heading during development and first-release review. The package embeds the README beside the library project.

After the first-release candidate passes review and is accepted for finalization, remove the badge and notice, restore `## Install`, and check the install command and links. In the same pre-tag commit, date the target CHANGELOG.md entry and describe the first release's capabilities under Added. Keep pending publication status and development repair history out of that entry.

Set `$tag` to `v` followed by the exact package version and run `./build/Validate.ps1 -ReleaseTag $tag` in PowerShell. An empty, null or mismatched tag fails before restore or pack, as does combining the option with `-DevelopmentPackage`. Omit `-ReleaseTag` for ordinary validation. Push the finalized commit, obtain independent verification, green CI and explicit tag authorization for that exact commit. The tag workflow rechecks the changelog, root README and README inside the shipping package before authenticating to NuGet.

If first publication is postponed, abandoned or fails, check NuGet.org. Restore the three markers on `main` if the package is still unpublished and the release is suspended. If it is published but installation fails, document the installation problem. Preserve existing release tags.

Include the relevant commands and results in your pull request. Follow the [Code of Conduct](CODE_OF_CONDUCT.md) for community participation. Send vulnerability reports privately using the [security policy](SECURITY.md).
