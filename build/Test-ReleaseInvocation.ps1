param([Parameter(Mandatory)][string]$Feed, [Parameter(Mandatory)][string]$Version,
      [string]$ScratchRoot = [IO.Path]::GetTempPath(), [switch]$DevelopmentPackage)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/..").Path
$id = 'KeelMatrix.ImageMetadataFilter'
$scratch = (Resolve-Path -LiteralPath $ScratchRoot).Path
$fixtureRoot = (New-Item -ItemType Directory (Join-Path $scratch ("imf-release-" + [guid]::NewGuid().ToString('N')))).FullName
try {
    git init --quiet $fixtureRoot
    if ($LASTEXITCODE) { throw 'Cannot prepare release validation fixture.' }
    Copy-Item "$root/.gitignore" $fixtureRoot
    $projectDir = New-Item -ItemType Directory "$FixtureRoot/src/$id"
    $buildDir = New-Item -ItemType Directory "$FixtureRoot/build"
    Copy-Item "$root/src/$id/$id.csproj" $projectDir
    Copy-Item "$root/global.json","$root/Directory.Build.props","$root/keelmatrix.website.json" $FixtureRoot
    Copy-Item "$PSScriptRoot/Validate.ps1","$PSScriptRoot/RepositoryChecks.ps1" $buildDir

    # Stop the fixture at the first ordinary build step, before restore or pack.
    $checkpoint = 'Reached ordinary build checks.'
    Set-Content "$buildDir/Test-Guards.ps1" "throw '$checkpoint'"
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

    $markers = @(
        "![Status: Unreleased](https://img.shields.io/badge/Status-Unreleased-yellow)"
        "> [!IMPORTANT]`n> This project is currently under active development and has not yet`n> been released. The NuGet package is not available at this time.`n> Installation instructions are provided in anticipation of the first`n> public release."
        '## Installation (Coming Soon)'
    )
    $readme = "$FixtureRoot/README.md"
    $install = "## Install`n`ndotnet add package $id --version $version"
    Set-Content $readme ($markers -join "`n`n")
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
    foreach ($marker in $markers) {
        Set-Content $readme "$marker`n`n$install"
        Check-Invocation @{ReleaseTag = $tag} 'Root README.md contains a first-release README marker.'
    }
    Set-Content $readme "~~~markdown`n## Install`n~~~"
    Check-Invocation @{ReleaseTag = $tag} 'Root README.md requires an Install heading.'
    Set-Content $readme "> [!IMPORTANT]`n> Discard partial output.`n`n$install"
    Check-Invocation @{ReleaseTag = $tag} $checkpoint

    # Inspect the same archive format and metadata that the tag workflow will publish.
    if (!$DevelopmentPackage) {
        $inspect = "$PSScriptRoot/InspectPackage.ps1"
        & $inspect -Feed $Feed -Version $Version -ForRelease
        $testFeed = New-Item -ItemType Directory "$FixtureRoot/packages"
        Copy-Item "$Feed/$id.$Version.snupkg" $testFeed
        $package = "$testFeed/$id.$Version.nupkg"
        foreach ($marker in $markers) {
            Copy-Item "$Feed/$id.$Version.nupkg" $package -Force
            $archive = [IO.Compression.ZipFile]::Open($package, [IO.Compression.ZipArchiveMode]::Update)
            try {
                $stream = $archive.GetEntry('README.md').Open()
                $writer = [IO.StreamWriter]::new($stream)
                try {
                    $stream.Seek(0, [IO.SeekOrigin]::End) | Out-Null
                    $writer.Write("`n`n$marker`n")
                } finally { $writer.Dispose() }
            } finally { $archive.Dispose() }
            try { & $inspect -Feed $testFeed -Version $Version -ForRelease }
            catch {
                if ($_.Exception.Message -cne 'Packed README.md contains a first-release README marker.') { throw }
                continue
            }
            throw 'Release inspection accepted an archive with a first-release README marker.'
        }
    }
} finally {
    $resolved = (Resolve-Path -LiteralPath $fixtureRoot).Path
    if ((Split-Path -Parent $resolved) -eq $scratch.TrimEnd([IO.Path]::DirectorySeparatorChar) -and
        (Split-Path -Leaf $resolved) -match '^imf-release-[a-f0-9]{32}$') {
        Remove-Item -Recurse -Force -LiteralPath $resolved
    }
}
