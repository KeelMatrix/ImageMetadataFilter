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

# NuGet qualifies these elements with the nuspec schema namespace.
function Assert-DependencyGroups([System.Xml.XmlElement]$metadata) {
    $ns = [System.Xml.XmlNamespaceManager]::new($metadata.OwnerDocument.NameTable)
    $ns.AddNamespace('n', $metadata.NamespaceURI)
    $containers = $metadata.SelectNodes('n:dependencies', $ns)
    $groups = $metadata.SelectNodes('n:dependencies/n:group', $ns)
    if ($containers.Count -ne 1 -or $groups.Count -ne 2 -or
        $containers[0].SelectNodes('*').Count -ne 2 -or $metadata.SelectNodes('n:dependencies/n:group/*', $ns).Count) {
        throw 'Expected exactly two empty runtime dependency groups.'
    }
    $targets = @($groups | ForEach-Object { $_.GetAttribute('targetFramework') })
    if (Compare-Object @('.NETStandard2.0','net10.0') $targets -CaseSensitive) { throw 'Unexpected dependency framework groups.' }
}

function Assert-ReleaseReadme([string]$markdown, [string]$source, [switch]$RequireInstallHeading) {
    # Markdown block quotes can wrap across lines in either checkout line-ending style.
    $text = ($markdown -replace '(?m)^\s*>[ \t]?', ' ') -replace '\s+', ' '
    if ($text -match 'This project is currently under active development and has not yet been released\.|The NuGet package is not available at this time\.' -or
        $markdown -match 'img\.shields\.io/badge/Status-Unreleased-yellow|!\[Status: Unreleased\]' -or
        $markdown -match '(?im)^ {0,3}##[ \t]+Installation \(Coming Soon\)[ \t#]*\r?$') {
        throw "$source contains a first-release README marker."
    }
    if ($RequireInstallHeading) {
        foreach ($block in (ConvertFrom-Markdown -InputObject $markdown).Tokens) {
            if ($block -is [Markdig.Syntax.HeadingBlock] -and $block.Level -eq 2 -and
                $markdown.Substring($block.Span.Start, $block.Span.Length).Trim() -ceq '## Install') { return }
        }
        throw "$source requires an Install heading."
    }
}

# Read visible sentences and hard-separated lines, including those in list items.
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
        $writer.ToString() -split '\r?\n|(?<=[.!?])\s+'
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
    $repairVerb = '(?:fixed|fixes|corrected|corrects|repaired|repairs|resolved|resolves|addressed|addresses)'
    # A standalone repair term can follow any subject or auxiliary. Keep compounds such as "fixed-size".
    $transition = "(?<![\w\p{Pd}])$repairVerb(?![\w\p{Pd}])" +
        '|\b(?:now|no longer|changed from|this removes)\s+' +
        '|^(?:previously|formerly|used to)\s+|\b(?:previously|formerly)\s+(?:incorrect\w*|unsupported|missing|lost|failed|ignored|broken|dropped)\b' +
        '|\bused to (?:fail|drop|ignore|reject|accept|lose|return|require)\b'
    $state = '(?:draft|pending|planned|unreleased|unpublished|TBD)(?: (?:release|publication))?|not (?:yet )?(?:published|released)'
    $provisionalMarker = "^(?:$state)\.?$|\b(?:this|the) (?:release|version|package) (?:is|remains) (?:still )?(?:a )?(?:$state)\b" +
        '|\b(?:this|the) (?:release|version|package) has not (?:yet )?been (?:published|released)\b'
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
            if ($text -match '^(?:(?:Release|Publication) )?status\s*:\s*(.*)$') {
                if ($Matches[1] -notmatch $finalStatus) { throw 'Expected a final release status.' }
            } elseif ($text -match $provisionalMarker) {
                throw 'Expected a final release status.'
            } elseif ($text -match $transition) {
                throw 'Describe first-release capabilities without repair history.'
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
