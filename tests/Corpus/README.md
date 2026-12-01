# Photo qualification

Use Windows with the .NET SDK selected by `global.json`, the .NET Framework 4.8.1 Developer Pack and runtime, PowerShell 7.4 or later, and Python 3.11 or later with Pillow. Run the commands in one PowerShell session from the root of a clean checkout of the candidate revision.

## Select the candidate package

Build the local feed with `pwsh ./build/Validate.ps1 -DevelopmentPackage` as described in [Contributing](../../CONTRIBUTING.md#validation). If you already have the candidate archive, set `$feed` to its directory and `$version` to its exact NuGet version below. Each run gets a fresh package cache and an empty output directory.

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$feed = (Resolve-Path ./artifacts/packages).Path
$project = './tests/Corpus/Corpus.csproj'
$version = (dotnet msbuild $project -getProperty:Version).Trim()
$work = [IO.Directory]::CreateTempSubdirectory('imf-photos-').FullName
New-Item -ItemType Directory "$work/output" | Out-Null

dotnet restore $project "-p:Version=$version" --source $feed --packages "$work/packages" `
    --configfile ./NuGet.config --lock-file-path "$work/packages.lock.json"
```

The checker targets .NET Framework 4.8.1. In `tests/Corpus/obj/project.assets.json`, the runtime asset for `KeelMatrix.ImageMetadataFilter/<version>` should be `lib/netstandard2.0/KeelMatrix.ImageMetadataFilter.dll`.

## Prepare the inputs

For representative-photo qualification, use the archive from the [TensorFlow image loading tutorial](https://www.tensorflow.org/tutorials/load_data/images). The script verifies the archive digest, keeps 100 original JPEGs and converts 25 other credited photos to RGB or indexed PNG with removable text. Keep `credits.tsv` with local copies for the photographer, Flickr source, CC BY 2.0 license and hashes. The photos stay outside the package.

```powershell
$archive = "$work/flower_photos.tgz"
Invoke-WebRequest https://storage.googleapis.com/download.tensorflow.org/example_images/flower_photos.tgz -OutFile $archive
python ./tests/Corpus/photos.py $work --archive $archive
```

For a quick check of the commands, use this input block in place of the archive block. Both [synthetic controls](../KeelMatrix.ImageMetadataFilter.Tests/Fixtures.md) should succeed with identical source and filtered file hashes.

```powershell
$fixtures = './tests/KeelMatrix.ImageMetadataFilter.Tests/Fixtures'
New-Item -ItemType Directory "$work/input" | Out-Null
Copy-Item "$fixtures/base.jpg","$fixtures/rgb.png" "$work/input"
```

## Run the checker and review the report

```powershell
dotnet run --project $project -c Release --no-restore "-p:Version=$version" -- "$work/input" "$work/output" |
    Tee-Object -FilePath "$work/outcomes.tsv"
python ./tests/Corpus/photos.py $work
Get-Content "$work/hashes.tsv"
```

Review one outcome per input in `outcomes.tsv`. A `None` in the failure column means the checker compared decoded pixels with Windows GDI+ and wrote the output. Account for each refusal separately. Expect one data row in `hashes.tsv` per successful output. Python checks that the dimensions, Pillow RGBA pixels and retained JPEG or PNG data match before writing each row. Removing metadata can change the whole-file hash. Keep the reports you need before removing the temporary directory shown by `$work`.
