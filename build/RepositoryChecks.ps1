# Functions used by both ordinary package validation and tag validation.
function Assert-Classification([string]$manifestJson, $projects) {
    $id = 'KeelMatrix.ImageMetadataFilter'
    $url = 'https://github.com/KeelMatrix/ImageMetadataFilter'
    $packages = @($projects | Where-Object IsPackable -eq 'true')
    $document = [System.Text.Json.JsonDocument]::Parse($manifestJson)
    try {
        $manifest = $document.RootElement
        $map = $manifest.GetProperty('packages')
        $entry = $map.GetProperty($id)
        if (@($manifest.EnumerateObject()).Count -ne 2 -or $manifest.GetProperty('schemaVersion').GetInt32() -ne 1 -or
            @($map.EnumerateObject()).Count -ne 1 -or @($entry.EnumerateObject()).Count -ne 2 -or
            $entry.GetProperty('visibility').GetString() -cne 'public-product' -or $entry.GetProperty('role').GetString() -cne 'primary') {
            throw 'Unexpected package classification.'
        }
    } finally { $document.Dispose() }
    if ($packages.Count -ne 1 -or $packages[0].PackageId -cne $id) { throw 'Unexpected shipping project.' }
    $meta = $packages[0]
    $sentinels = @(($meta.PackageTags -split '[;\s]+') | Where-Object { $_ -in @(
        'keelmatrix-public-product','keelmatrix-internal-package','keelmatrix-primary','keelmatrix-component') })
    if ((Compare-Object @('keelmatrix-public-product','keelmatrix-primary') $sentinels -CaseSensitive) -or
        $meta.PackageProjectUrl -cne $url -or $meta.RepositoryUrl -cne $url -or $meta.RepositoryType -cne 'git') {
        throw 'Website classification or source repository disagrees with the shipping project.'
    }
}

# Read paragraphs, including those in list items, from the already-parsed entry.
function Get-ChangelogLines($block) {
    if ($block -is [Markdig.Syntax.ContainerBlock]) {
        foreach ($child in $block) { Get-ChangelogLines $child }
    } elseif ($block -is [Markdig.Syntax.ParagraphBlock]) {
        $writer = [IO.StringWriter]::new()
        $renderer = [Markdig.Renderers.HtmlRenderer]::new($writer)
        $renderer.EnableHtmlForInline = $false
        $renderer.EnableHtmlEscape = $false
        # A soft wrap continues the same text. Only a hard break starts a new visible line.
        $breaks = $renderer.ObjectRenderers.FindExact[Markdig.Renderers.Html.Inlines.LineBreakInlineRenderer]()
        $breaks.TryWriters.Add({
            param($renderer, $lineBreak)
            if ($lineBreak.IsHard) { return $false }
            [void]$renderer.Write(' ')
            return $true
        })
        [void]$renderer.Render($block.Inline)
        $writer.ToString() -split '\r?\n'
    }
}

function Assert-ReleaseEntry([string]$tag, [string]$version, [string]$changelog) {
    if ($tag -cne "v$version" -or $version -cnotmatch '^\d+\.\d+\.\d+$') { throw 'Release tag and package version disagree.' }
    $blocks = (ConvertFrom-Markdown -InputObject $changelog).Tokens
    $released = @(foreach ($block in $blocks) {
        if ($block.Level -ne 2) { continue }
        $heading = $changelog.Substring($block.Span.Start, $block.Span.Length).Trim()
        if ($heading -cnotmatch '^##[ \t]+(?:\[Unreleased\]|Unreleased)$') {
            [pscustomobject]@{ Heading = $heading; Block = $block }
        }
    })
    $escapedVersion = [regex]::Escape($version)
    $target = @($released | Where-Object { $_.Heading -match "(?<![\w.])$escapedVersion(?![\w.])" })
    $pattern = "^##[ \t]+(?:\[$escapedVersion\]|$escapedVersion) - (?<date>\d{4}-\d{2}-\d{2})$"
    if ($target.Count -ne 1 -or $target[0] -ne $released[0] -or $target[0].Heading -cnotmatch $pattern) {
        throw 'Expected one finalized entry for the tagged version at the top of the release history.'
    }
    $date = [datetime]::ParseExact($Matches.date, 'yyyy-MM-dd', [cultureinfo]::InvariantCulture)
    if ($date.Date -gt [datetime]::UtcNow.Date) { throw 'Release date lies in the future.' }
    $inAdded = $false
    $hasBullet = $false
    $finalStatus = '^(?:final|finalized|released|published)\.?$'
    $provisionalMarker = '^(?:(?:draft|pending|planned|unreleased|unpublished|TBD)(?: (?:release|publication))?|not (?:yet )?(?:published|released))\.?$'
    for ($i = $blocks.IndexOf($target[0].Block) + 1; $i -lt $blocks.Count; $i++) {
        $block = $blocks[$i]
        if ($block -is [Markdig.Syntax.HeadingBlock]) {
            if ($block.Level -le 2) { break }
            $content = $changelog.Substring($block.Span.Start, $block.Span.Length)
            if ($inAdded -or $content.Trim() -cne '### Added') { throw 'Expected a single Added section.' }
            $inAdded = $true
        } elseif ($block -is [Markdig.Syntax.ListBlock]) {
            if (!$inAdded -or $block.IsOrdered) { throw 'Expected capability bullets under Added.' }
        }
        foreach ($line in Get-ChangelogLines $block) {
            $text = ($line -replace '\s+', ' ').Trim()
            if ($text -match '^Release status\s*:\s*(.*)$') {
                if ($Matches[1] -notmatch $finalStatus) { throw 'Expected a final release status.' }
            } elseif ($text -match $provisionalMarker) {
                throw 'Expected a final release status.'
            } elseif ($block -is [Markdig.Syntax.ListBlock] -and $text -and $text -notmatch $finalStatus) {
                $hasBullet = $true
            }
        }
    }
    if (!$hasBullet) { throw 'Expected a nonempty capability list under Added.' }
}

function Assert-RepositoryIgnores([string]$root) {
    $paths = @('.vs/cache', '.vscode/settings.json', '.idea/workspace.xml', 'src/local.user', 'src/local.suo',
        'src/local.userprefs', 'tests/TestResults/run.trx', 'src/trace.log', 'src/local.cache', 'src/Properties/launchSettings.json',
        'output.nupkg', 'drop/package.nupkg', 'output.snupkg', 'drop/package.snupkg', 'local-feed/index.json',
        '.env', '.env.local', 'src/.env.production', 'keelmatrix.telemetry.json', 'src/keelmatrix.telemetry.json',
        'coverage/index.html', 'coverage.xml', 'tests/coverage.cobertura.xml', 'tests/coverage.json', 'lcov.info',
        'tests/run.coverage', 'run.coveragexml',
        '.DS_Store', 'src/.DS_Store', 'Thumbs.db', 'src/Desktop.ini')
    $visible = @('.env.example','samples/.env.example','src/KeelMatrix.ImageMetadataFilter/ImageMetadataFilter.cs')
    $ignored = @(git -C $root -c core.excludesFile= check-ignore --no-index -- @paths @visible)
    if ($LASTEXITCODE -ne 0 -or (Compare-Object $paths $ignored -CaseSensitive)) { throw 'Unexpected repository ignore rules.' }
}
