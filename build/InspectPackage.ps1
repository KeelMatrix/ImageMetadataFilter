param([Parameter(Mandatory)][string]$Feed, [Parameter(Mandatory)][string]$Version, [switch]$DevelopmentPackage, [switch]$ForRelease)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/RepositoryChecks.ps1"
$id = 'KeelMatrix.ImageMetadataFilter'
$root = (Resolve-Path "$PSScriptRoot/..").Path
$sha = git -C $root rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'A source commit is required for package provenance.' }
$base = "$id.$Version"
$files = @(Get-ChildItem $Feed -File -Name)
if (Compare-Object @("$base.nupkg","$base.snupkg") $files -CaseSensitive) { throw 'Unexpected artifact set.' }

function Get-Hash($stream) {
    try { [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
    finally { $stream.Dispose() }
}

foreach ($ext in @('nupkg','snupkg')) {
    $archive = [IO.Compression.ZipFile]::OpenRead((Join-Path $Feed "$base.$ext"))
    try {
        $expected = @('_rels/.rels',"$id.nuspec",'[Content_Types].xml')
        $parts = @($archive.Entries.FullName | Where-Object { $_ -cmatch '^package/services/metadata/core-properties/[^/]+\.psmdcp$' })
        if ($parts.Count -ne 1) { throw 'Expected one package properties part.' }
        $expected += $parts
        $payloads = if ($ext -eq 'nupkg') { @('dll','xml') } else { @('pdb') }
        foreach ($tfm in @('net10.0','netstandard2.0')) {
            foreach ($suffix in $payloads) { $expected += "lib/$tfm/$id.$suffix" }
        }
        if ($ext -eq 'nupkg') {
            $expected += 'README.md','LICENSE'
            if (!$DevelopmentPackage) { $expected += 'icon.png' }
        }
        if (Compare-Object $expected @($archive.Entries.FullName) -CaseSensitive) { throw "Unexpected $ext contents." }
        $reader = [IO.StreamReader]::new($archive.GetEntry("$id.nuspec").Open())
        try { $meta = ([xml]$reader.ReadToEnd()).package.metadata } finally { $reader.Dispose() }
        $url = 'https://github.com/KeelMatrix/ImageMetadataFilter'
        if ($meta.id -cne $id -or $meta.version -cne $Version -or
            $meta.repository.url -cne $url -or $meta.repository.commit -cne $sha -or $meta.projectUrl -cne $url) {
            throw "Invalid $ext identity or source metadata."
        }
        if ($ext -eq 'snupkg') {
            if ($meta.packageTypes.packageType.name -cne 'SymbolsPackage') { throw 'Expected symbols package metadata.' }
            foreach ($entry in $archive.Entries | Where-Object FullName -like '*.pdb') {
                $memory = [IO.MemoryStream]::new()
                $stream = $entry.Open()
                try { $stream.CopyTo($memory) } finally { $stream.Dispose() }
                $memory.Position = 0
                $provider = [Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream($memory)
                try {
                    $md = $provider.GetMetadataReader()
                    $urls = @(foreach ($handle in $md.CustomDebugInformation) {
                        $record = $md.GetCustomDebugInformation($handle)
                        if ($md.GetGuid($record.Kind) -eq [guid]'cc110556-a091-4d38-9fec-25ab9a351a6a') {
                            $links = [Text.Encoding]::UTF8.GetString($md.GetBlobBytes($record.Value)) | ConvertFrom-Json -AsHashtable
                            $links.documents.Values
                        }
                    })
                    if (!$urls -or @($urls | Where-Object { $_ -cne "https://raw.githubusercontent.com/KeelMatrix/ImageMetadataFilter/$sha/*" }).Count) {
                        throw "Invalid SourceLink in $($entry.FullName)."
                    }
                } finally { $provider.Dispose(); $memory.Dispose() }
            }
            continue
        }
        if ($meta.readme -cne 'README.md' -or $meta.authors -cne 'KeelMatrix' -or
            $meta.license.InnerText -cne 'MIT' -or $meta.license.type -cne 'expression') { throw 'Invalid package README, authors or license.' }
        $projectFile = "$root/src/$id/$id.csproj"
        $props = ([xml](Get-Content -Raw $projectFile)).Project.PropertyGroup
        if ($meta.description -cne $props.Description -or $meta.tags -cne $props.PackageTags.Replace(';',' ')) { throw 'Packed discovery metadata differs.' }
        Assert-DependencyGroups $meta
        if ($ForRelease) {
            $reader = [IO.StreamReader]::new($archive.GetEntry($meta.readme).Open())
            try { Assert-ReleaseReadme $reader.ReadToEnd() 'Packed README.md' } finally { $reader.Dispose() }
        }
        foreach ($pair in @(@('README.md',"src/$id/README.md"),@('LICENSE','LICENSE'))) {
            if ((Get-Hash $archive.GetEntry($pair[0]).Open()) -ne (Get-FileHash "$root/$($pair[1])").Hash) { throw "Packed $($pair[0]) differs." }
        }
        if (!$DevelopmentPackage) {
            $icon = Get-Item -LiteralPath "$root/icon.png"
            $header = [byte[]]::new(24)
            $stream = $icon.OpenRead()
            try { $stream.ReadExactly($header) } finally { $stream.Dispose() }
            if ($meta.icon -cne 'icon.png' -or $icon.Length -gt 200KB -or
                [Convert]::ToHexString($header) -cne '89504E470D0A1A0A0000000D494844520000020000000200' -or
                (Get-Hash $archive.GetEntry('icon.png').Open()) -ne (Get-FileHash $icon.FullName).Hash) { throw 'Invalid package icon.' }
        } elseif ($meta.icon) { throw 'Development artifact references a missing icon.' }
    } finally { $archive.Dispose() }
}
Write-Output "Verified $base package and symbols for $sha."
