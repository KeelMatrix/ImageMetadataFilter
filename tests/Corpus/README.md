# Photo qualification

Use a clean checkout on Windows x64, the SDK selected by `global.json`, the .NET Framework 4.8.1 Developer Pack and runtime, PowerShell 7.4 or later and Python 3.13. Install the pinned Pillow wheel and build the shipping package as described in [Contributing](../../CONTRIBUTING.md#validation). Run the commands below in one PowerShell session from the repository root. Keep the images and reports outside the repository.

## Select the candidate package

Start with an empty cache for each candidate. If you already have the exact archive, set `$feed` and `$version` to its directory and version.

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$feed = (Resolve-Path ./artifacts/packages).Path
$project = './tests/Corpus/Corpus.csproj'
$version = (dotnet msbuild $project -getProperty:Version).Trim()
$work = [IO.Directory]::CreateTempSubdirectory('imf-photos-').FullName
Get-FileHash "$feed/KeelMatrix.ImageMetadataFilter.$version.nupkg"
dotnet restore $project "-p:Version=$version" --source $feed --packages "$work/packages" `
    --configfile ./NuGet.config --lock-file-path "$work/packages.lock.json"
```

The checker targets .NET Framework 4.8.1. In `tests/Corpus/obj/project.assets.json`, confirm the runtime asset for `KeelMatrix.ImageMetadataFilter/<version>` is `lib/netstandard2.0/KeelMatrix.ImageMetadataFilter.dll`.

## Prepare 200 distinct photographs

The [TensorFlow image loading tutorial](https://www.tensorflow.org/tutorials/load_data/images) uses this archive. The script checks its digest and license notice, then selects 40 credited photographs from each of five classes in filename order. It keeps the first 20 JPEGs in each class unchanged, encodes the next ten as RGB or indexed PNG with Pillow and removable text, and encodes the last ten as PNG with Windows GDI+. Original camera models are unknown. Keep `credits.tsv` with local copies for the photographer, Flickr source, CC BY 2.0 license, encoding and hashes.

```powershell
$archive = "$work/flower_photos.tgz"
Invoke-WebRequest https://storage.googleapis.com/download.tensorflow.org/example_images/flower_photos.tgz -OutFile $archive
python -B ./tests/Corpus/photos.py $work --archive $archive
```

Before running the consumer, inspect `expectations.tsv`. Preparation reads each input independently and records its SHA-256, expected outcome and reason. JPEG and PNG framing, carrier placement, presentation fields and conflicts determine eligibility. A refusal needs an identified rule. An unclassified reader error stops preparation. Keep every selected input, including refusals.

## Run the checker

```powershell
dotnet run --project $project -c Release --no-restore "-p:Version=$version" -- $work
python -B ./tests/Corpus/photos.py $work
Get-Content "$work/outcomes.tsv"
```

The checker classifies the originals again when reconciling `outcomes.tsv`. Changed source bytes, incorrect predictions, unexpected results, missing or extra files, duplicate rows and output for a refusal fail validation. Keep both reports, `credits.tsv`, `checks.json`, the source commit and the package hash together.

For each success, `checks.json` includes both decoders' input and output pixel hashes, retained byte hashes, carrier counts, tags, fields, removals and preservation flags. Compare each decoder with itself. GDI+ and Pillow use different pixel layouts. The independent reader checks JPEG markers and scans, PNG chunks and CRCs, JFIF thumbnail removal, XMP orientation and all eight EXIF fields including exact rational pairs. It checks the reconstructed tag set, directory links and fixed versions. Use this checker only on the trusted qualification inputs. These comparisons do not establish identical rendering in every color-managed viewer.

## Repeat the synthetic checks separately

Use a new work directory from the package selection step. The Windows controls cover both TIFF byte orders, excluded [EXIF and XMP fields](../../README.md#formats-and-presentation), matching and conflicting signals, unrelated namespaces and metadata before and after image data. Each case has a known outcome to check the reader's prediction before the package runs.

The last command pairs excluded inputs with plausible successful outputs and matching false reports. It also tests missing outputs, changed fields, forbidden metadata, damaged retained bytes and unexpected refusals. Only run these controls on the disposable synthetic set. Both decoders compare the grayscale JPEG samples with different fill positions against the same image with all extra fill before the end marker.

```powershell
$fixtures = './tests/KeelMatrix.ImageMetadataFilter.Tests/Fixtures'
$resources = './tests/Resources/Resources.csproj'
dotnet restore $resources "-p:Version=$version" --source $feed --packages "$work/packages" `
    --configfile ./NuGet.config --lock-file-path "$work/resources.lock.json"
dotnet run --project $resources -c Release -f net10.0 --no-restore "-p:Version=$version" -- $fixtures --samples "$work/headers"
python -B ./tests/Corpus/controls.py $work --fixtures $fixtures --headers "$work/headers"
dotnet run --project $project -c Release --no-restore "-p:Version=$version" -- $work
python -B ./tests/Corpus/photos.py $work
python -B ./tests/Corpus/controls.py $work
```
