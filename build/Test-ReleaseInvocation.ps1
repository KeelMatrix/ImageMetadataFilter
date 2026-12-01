param([Parameter(Mandatory)][string]$FixtureRoot)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/..").Path
$id = 'KeelMatrix.ImageMetadataFilter'
$projectDir = New-Item -ItemType Directory "$FixtureRoot/src/$id"
$buildDir = New-Item -ItemType Directory "$FixtureRoot/build"
Copy-Item "$root/src/$id/$id.csproj" $projectDir
Copy-Item "$root/global.json","$root/Directory.Build.props","$root/keelmatrix.website.json" $FixtureRoot
Copy-Item "$PSScriptRoot/Validate.ps1","$PSScriptRoot/RepositoryChecks.ps1" $buildDir

# Stop the fixture at the first ordinary build step, before restore or pack.
$checkpoint = 'Reached ordinary build checks.'
Set-Content "$buildDir/Test-Guards.ps1" "throw '$checkpoint'"
$version = dotnet msbuild "$projectDir/$id.csproj" '-getProperty:Version'
if ($LASTEXITCODE -or !$version) { throw 'Cannot determine the fixture package version.' }
$tag = "v$version"
$tagError = 'Release tag and package version disagree.'
$modeError = 'Release validation requires the complete package.'
$notesError = 'Expected one finalized entry for the tagged version at the top of the release history.'

function Check-Invocation([hashtable]$options, [string]$expected) {
    $outcome = 'Validation completed.'
    try { & "$buildDir/Validate.ps1" @options | Out-Null }
    catch { $outcome = $_.Exception.Message }
    if ($outcome -cne $expected) { throw "Expected '$expected' for $($options | ConvertTo-Json -Compress), got '$outcome'." }
}

$notes = "$FixtureRoot/CHANGELOG.md"
Set-Content $notes '## [Unreleased]'
Check-Invocation @{} $checkpoint
Check-Invocation @{DevelopmentPackage = $true} $checkpoint
Check-Invocation @{ReleaseTag = ''} $tagError
Check-Invocation @{ReleaseTag = $null} $tagError
Check-Invocation @{ReleaseTag = ' '} $tagError
Check-Invocation @{ReleaseTag = "$tag-other"} $tagError
Check-Invocation @{ReleaseTag = $tag} $notesError
Check-Invocation @{ReleaseTag = ''; DevelopmentPackage = $true} $modeError
Check-Invocation @{ReleaseTag = $tag; DevelopmentPackage = $true} $modeError

Set-Content $notes "## [$version] - 2025-01-01`n`n### Added`n`n- Filters image metadata."
Check-Invocation @{ReleaseTag = $tag} $checkpoint
