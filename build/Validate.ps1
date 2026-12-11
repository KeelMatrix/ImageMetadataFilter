#Requires -Version 7.4
[CmdletBinding()]
param([switch]$DevelopmentPackage, [switch]$MeasureResources, [string]$ReleaseTag,
      [string]$ScratchRoot = [IO.Path]::GetTempPath())

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$env:KEELMATRIX_NO_TELEMETRY = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$root = (Resolve-Path "$PSScriptRoot/..").Path
$id = 'KeelMatrix.ImageMetadataFilter'
$project = "$root/src/$id/$id.csproj"
$testProject = "$root/tests/$id.Tests/$id.Tests.csproj"
$solution = "$root/$id.slnx"
. "$PSScriptRoot/RepositoryChecks.ps1"

Push-Location $root
try {
    $sourceProjects = @(git ls-files --cached --others --exclude-standard -- '*.csproj')
    $properties = @(foreach ($file in $sourceProjects) {
        $evaluated = dotnet msbuild $file '-getProperty:IsPackable,PackageId,Version,RepositoryUrl,PackageProjectUrl,RepositoryType,PackageTags'
        ($evaluated | Out-String | ConvertFrom-Json).Properties
    })
    $manifest = Get-Content -Raw keelmatrix.website.json
    Assert-Classification $manifest $properties
    Assert-RepositoryIgnores $root
    $version = ($properties | Where-Object IsPackable -eq 'true').Version
    $forRelease = $PSBoundParameters.ContainsKey('ReleaseTag')
    if ($forRelease) {
        if ($DevelopmentPackage) { throw 'Release validation requires the complete package.' }
        Assert-ReleaseEntry $ReleaseTag $version (Get-Content -Raw CHANGELOG.md)
        Assert-ReleaseReadme (Get-Content -Raw README.md) 'Root README.md' -RequireInstallHeading
    }
    & "$PSScriptRoot/Test-Guards.ps1" -ScratchRoot $ScratchRoot
    # Isolate source builds from unrelated local feeds that may have populated the user's global cache.
    dotnet restore $solution --locked-mode --configfile NuGet.config --packages "$root/artifacts/dependencies" -p:NuGetAuditMode=all -warnaserror
    dotnet format $solution --no-restore --verify-no-changes
    dotnet build $solution -c Release --no-restore -p:ContinuousIntegrationBuild=true
    dotnet test $testProject -c Release --no-build --no-restore

    $report = dotnet list $solution package --vulnerable --include-transitive --no-restore --format json
    $audit = $report | Out-String | ConvertFrom-Json
    if (!$audit.projects -or $audit.problems) { throw 'Dependency audit did not complete.' }
    foreach ($item in $audit.projects.frameworks) {
        if ($item.topLevelPackages -or $item.transitivePackages) { throw 'A resolved dependency has a reported advisory.' }
    }

    $feed = (New-Item -ItemType Directory -Force "artifacts/packages").FullName
    $packArgs = @()
    if ($DevelopmentPackage -and !(Test-Path -LiteralPath "$root/icon.png")) { $packArgs += '-p:PackageIcon=' }
    dotnet pack $project -c Release --no-build --no-restore -p:ContinuousIntegrationBuild=true -o $feed @packArgs
    & "$PSScriptRoot/InspectPackage.ps1" -Feed $feed -Version $version -DevelopmentPackage:($packArgs.Count -gt 0) -ForRelease:$forRelease
    & "$PSScriptRoot/Test-ReleaseInvocation.ps1" -ScratchRoot $ScratchRoot -Feed $feed -Version $version -DevelopmentPackage:($packArgs.Count -gt 0)
    & "$PSScriptRoot/Test-Consumers.ps1" -Feed $feed -ScratchRoot $ScratchRoot -MeasureResources:$MeasureResources
} finally { Pop-Location }
