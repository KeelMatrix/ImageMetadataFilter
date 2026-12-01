param([string]$ScratchRoot = [IO.Path]::GetTempPath())
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/RepositoryChecks.ps1"
$root = (Resolve-Path "$PSScriptRoot/..").Path
function Expect-Failure([scriptblock]$test, [string]$message = 'Invalid repository state was accepted.') {
    try { & $test } catch { return }
    throw $message
}
$open = "## [Unreleased]`n`n### Changed`n`n- Planned work.`n`n"
$title = '## [1.2.3] - 2025-01-31'
$added = "### Added`n`n- Filters JPEG metadata."
$good = "$open$title`n`n$added"
Assert-ReleaseEntry 'v1.2.3' '1.2.3' $good
Expect-Failure { Assert-ReleaseEntry 'v1.2.4' '1.2.3' $good }
foreach ($invalid in $open, $good.Replace('1.2.3','1.2.4'), $good.Replace('1.2.3]','1.2.3'),
    $good.Replace('2025-01-31','2025-02-30'), $good.Replace('2025-01-31','2999-01-01'),
    "$good`n$title`n$added", "$good`n## 1.2.3 - Planned", "$good`n### Added`n- More.",
    "$good`n### Fixed`n- Another entry.", "$title`n- Outside Added.`n### Added",
    "$title`n### Added`n$open", "~~~markdown`n$good`n~~~", "$title`n### Added`n~~~text`n- Example only.`n~~~",
    "<!--`n$good`n-->") {
    Expect-Failure { Assert-ReleaseEntry 'v1.2.3' '1.2.3' $invalid }
}
foreach ($status in 'Draft','TBD','Pending','Planned','Unreleased','Unpublished','Not yet published','Not released','Undecided') {
    Expect-Failure { Assert-ReleaseEntry 'v1.2.3' '1.2.3' ($good.Replace($title, "$title`nRelease status: $status.")) }
}

# Put each spelling in both a paragraph and a list item beside a real capability.
$formats = @('Release status: {0}.', '**Release status:** {0}.', 'Release status: **{0}**.',
    '*Release status*: __{0}__.', '__Release status: {0}.__', '{0}', '**{0}**', '_{0}_.')
foreach ($ending in "`n", "`r`n") {
    foreach ($format in $formats) {
        foreach ($state in 'Final','Draft','Pending') {
            $marker = $format -f $state
            foreach ($entry in "$open$title`n`n$marker`n`n$added", "$good`n- $marker") {
                $inputText = $entry.Replace("`n", $ending)
                if ($state -eq 'Final') {
                    Assert-ReleaseEntry 'v1.2.3' '1.2.3' $inputText
                } else {
                    Expect-Failure { Assert-ReleaseEntry 'v1.2.3' '1.2.3' $inputText } "Accepted provisional entry: $inputText"
                }
            }
        }
    }
}
foreach ($marker in 'Finalized','Released','Published') {
    Assert-ReleaseEntry 'v1.2.3' '1.2.3' "$good`n- **Release status:** _${marker}_."
}
foreach ($marker in '**Release status:**', '**Release status:** _Uncertain_.', '**TBD**.', '_Not yet published_.',
    '**Pending publication**.', 'Draft release.', 'Release status: **Draft**.') {
    Expect-Failure { Assert-ReleaseEntry 'v1.2.3' '1.2.3' "$good`n- $marker" }
}
Expect-Failure { Assert-ReleaseEntry 'v1.2.3' '1.2.3' "$title`n### Added`n- **Release status:** Final." }
Expect-Failure { Assert-ReleaseEntry 'v1.2.3' '1.2.3' "$good  `n**Pending**" }
Expect-Failure { Assert-ReleaseEntry 'v1.2.3' '1.2.3' "$good`n- **Release`n  status:** [Draft](https://example.org)." }
Assert-ReleaseEntry 'v1.2.3' '1.2.3' "$good`n- Reports edits that are`n  pending.`n- **Release`n  status:** [Final](https://example.org)."
Assert-ReleaseEntry 'v1.2.3' '1.2.3' "$good`n- Draft release notes can contain unpublished edits.`n- Reports previously pending decisions."
Assert-ReleaseEntry 'v1.2.3' '1.2.3' "$good`n`n~~~text`nRelease status: Draft.`n~~~`n`n## [1.2.2] - 2025-01-01`n`n**Pending**"
foreach ($line in '**Status:** Planned.', 'This release is not yet published.', 'The package remains a draft.', 'The release is still pending. Details follow.',
    'Fixed previously incorrect JPEG orientation.', 'Now **preserves** PNG transparency.', 'No longer drops ICC data.',
    'Previously ignored transparency.', 'Formerly accepted wrong versions.', 'Used to reject palette images.',
    'The filter fixes a parsing error.', 'Corrected the scan order.', 'Resolved missing profiles.',
    'Addressed an orientation bug.', 'This removes the old workaround.', 'This fixes handling of text.',
    'Changed from whole-image buffering.', 'PNG transparency is now retained.', 'This release has not yet been published.') {
    foreach ($entry in "$title`n`n$line`n`n$added", "$good`n- $line") {
        Expect-Failure { Assert-ReleaseEntry 'v1.2.3' '1.2.3' $entry }
    }
}
Assert-ReleaseEntry 'v1.2.3' '1.2.3' "$good`n- Reads fixed-size fields.`n`n## 1.2.2 - 2025-01-01`nFixed an old defect."

# The same visible words carry the same meaning in a paragraph and a capability list.
$decisions = @(
    @{ Line = 'Publication status: Pending.'; Accept = $false }
    @{ Line = '**Publication status:** _Not yet published_.'; Accept = $false }
    @{ Line = 'Retains ICC profiles. Publication status: Pending.'; Accept = $false }
    @{ Line = 'Publication status: Final.'; Accept = $true }
    @{ Line = 'Incorrect JPEG orientation was **fixed**.'; Accept = $false }
    @{ Line = 'This version fixes incorrect JPEG orientation.'; Accept = $false }
    @{ Line = 'The metadata reader corrected an orientation error.'; Accept = $false }
    @{ Line = 'Two orientation errors have been resolved.'; Accept = $false }
    @{ Line = 'Reads fixed-size fields and writes fixed-width values.'; Accept = $true }
    @{ Line = 'Preserves JPEG orientation.'; Accept = $true }
)
foreach ($case in $decisions) {
    foreach ($entry in "$title`n`n$($case.Line)`n`n$added", "$good`n- $($case.Line)") {
        if ($case.Accept) { Assert-ReleaseEntry 'v1.2.3' '1.2.3' $entry }
        else { Expect-Failure { Assert-ReleaseEntry 'v1.2.3' '1.2.3' $entry } "Accepted: $($case.Line)" }
    }
}
Assert-ReleaseEntry 'v1.2.3' '1.2.3' "$good`n`n~~~text`nPublication status: Pending.`n~~~`n`n## 1.2.2 - 2025-01-01`nIncorrect orientation was fixed."

$framework = '<group targetFramework="net10.0"/>'
$standard = '<group targetFramework=".NETStandard2.0"/>'
$dependency = '<dependency id="Other" version="1.0.0"/>'
function Check-Groups([string]$groups) {
    $doc = [xml]"<metadata xmlns='http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd'><dependencies>$groups</dependencies></metadata>"
    Assert-DependencyGroups $doc.DocumentElement
}
Check-Groups "$standard$framework"
foreach ($invalid in '', $standard, $framework, "$standard$standard", "$standard$framework$dependency",
    "$standard<group targetFramework='net9.0'/>", "$framework<group/>",
    "$standard<group targetFramework='net10.0'>$dependency</group>",
    "$framework<group targetFramework='.NETStandard2.0'>$dependency</group>") {
    Expect-Failure { Check-Groups $invalid }
}
$manifest = Get-Content -Raw "$root/keelmatrix.website.json"
$meta = [pscustomobject]@{ IsPackable = 'true'; PackageId = 'KeelMatrix.ImageMetadataFilter'; RepositoryType = 'git'
    PackageProjectUrl = 'https://github.com/KeelMatrix/ImageMetadataFilter'; RepositoryUrl = 'https://github.com/KeelMatrix/ImageMetadataFilter'
    PackageTags = 'keelmatrix-public-product;keelmatrix-primary' }
Assert-Classification $manifest @($meta)
foreach ($field in 'schemaVersion','visibility','role') {
    $data = $manifest | ConvertFrom-Json -AsHashtable
    $owner = if ($field -eq 'schemaVersion') { $data } else { $data.packages[$meta.PackageId] }
    $valid = $owner[$field]
    $owner.Remove($field)
    Expect-Failure { Assert-Classification (ConvertTo-Json $data -Depth 8) @($meta) }
    $wrongType = if ($field -eq 'schemaVersion') { '1' } else { 1 }
    foreach ($invalid in $null, $true, $wrongType, @(), @($valid), @($valid,$valid), @{}, 'unknown', 2) {
        $owner[$field] = $invalid
        Expect-Failure { Assert-Classification (ConvertTo-Json $data -Depth 8) @($meta) }
    }
}
Expect-Failure { Assert-Classification "[$manifest]" @($meta) }
Expect-Failure { Assert-Classification ($manifest.Replace($meta.PackageId,'Other.Package')) @($meta) }
foreach ($bad in 'keelmatrix-primary','keelmatrix-public-product;keelmatrix-component',
    'keelmatrix-primary;keelmatrix-public-product;keelmatrix-internal-package',
    'keelmatrix-primary;keelmatrix-public-product;keelmatrix-component',
    'keelmatrix-primary;keelmatrix-primary;keelmatrix-public-product','keelmatrix-primary;KeelMatrix-Public-Product') {
    $meta.PackageTags = $bad
    Expect-Failure { Assert-Classification $manifest @($meta) }
}

$scratch = (Resolve-Path -LiteralPath $ScratchRoot).Path
$dir = (New-Item -ItemType Directory (Join-Path $scratch ("imf-guard-" + [guid]::NewGuid().ToString('N')))).FullName
try {
    git init --quiet $dir
    if ($LASTEXITCODE) { throw 'Cannot prepare generated-file check.' }
    Copy-Item "$root/.gitignore" "$dir/.gitignore"
    Assert-RepositoryIgnores $dir
    & "$PSScriptRoot/Test-ReleaseInvocation.ps1" -FixtureRoot $dir
    (Get-Content "$dir/.gitignore") | Where-Object { $_ -ne '*.suo' } | Set-Content "$dir/.gitignore"
    Expect-Failure { Assert-RepositoryIgnores $dir }
} finally {
    $resolved = (Resolve-Path -LiteralPath $dir).Path
    if ((Split-Path -Parent $resolved) -eq $scratch.TrimEnd([IO.Path]::DirectorySeparatorChar) -and
        (Split-Path -Leaf $resolved) -match '^imf-guard-[a-f0-9]{32}$') {
        Remove-Item -Recurse -Force -LiteralPath $resolved
    }
}
