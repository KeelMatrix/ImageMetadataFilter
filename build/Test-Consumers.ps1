#Requires -Version 7.4
param([Parameter(Mandatory)][string]$Feed, [string]$ScratchRoot = [IO.Path]::GetTempPath(), [switch]$MeasureResources)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = (Resolve-Path "$PSScriptRoot/..").Path
$scratch = (Resolve-Path -LiteralPath $ScratchRoot).Path
$work = (New-Item -ItemType Directory (Join-Path $scratch ("imf-consumer-" + [guid]::NewGuid().ToString('N')))).FullName
try {
    $config = [xml]'<configuration><packageSources><clear/><add key="local" value="."/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/></packageSources><packageSourceMapping><packageSource key="local"><package pattern="KeelMatrix.ImageMetadataFilter"/></packageSource><packageSource key="nuget.org"><package pattern="*"/></packageSource></packageSourceMapping></configuration>'
    $config.configuration.packageSources.add[0].SetAttribute('value', (Resolve-Path $Feed).Path)
    $config.Save("$work/NuGet.config")
    Copy-Item "$root/global.json","$root/Directory.Build.props" $work
    $Feed = (Resolve-Path -LiteralPath $Feed).Path
    $fixtures = "$root/tests/KeelMatrix.ImageMetadataFilter.Tests/Fixtures"
    $projects = @('samples/Upload')
    if ($MeasureResources -or $IsWindows) { $projects += 'tests/Resources' }
    if ($IsWindows) { $projects += 'tests/Corpus' }
    Push-Location $work
    try {
        foreach ($project in $projects) {
            $name = Split-Path -Leaf $project
            New-Item -ItemType Directory $name | Out-Null
            Copy-Item "$root/$project/*.cs","$root/$project/*.csproj" $name
            dotnet restore "$name/$name.csproj" --packages "$work/cache" --configfile "$work/NuGet.config"
            if ($name -eq 'Upload') {
                $targets = @('net10.0')
                if ($IsWindows) { $targets += 'net481' }
                foreach ($tfm in $targets) {
                    dotnet run --project "$name/$name.csproj" -c Release --no-restore -f $tfm -- "$fixtures/progressive.jpg" "$fixtures/rgb.png"
                }
            } elseif ($name -eq 'Corpus') {
                $tools = "$root/tests/Corpus"
                python -B "$tools/controls.py" qualification --fixtures $fixtures --headers qualification/headers
                $inventory = (Get-FileHash qualification/expectations.tsv).Hash
                dotnet run --project "$name/$name.csproj" -c Release --no-restore -- qualification
                if ($inventory -ne (Get-FileHash qualification/expectations.tsv).Hash) { throw 'Source evidence changed.' }
                python -B "$tools/photos.py" qualification
                python -B "$tools/controls.py" qualification
            } elseif ($name -eq 'Resources') {
                if ($IsWindows) {
                    dotnet run --project "$name/$name.csproj" -c Release --no-restore -f net10.0 -- $fixtures --samples qualification/headers
                }
                if ($MeasureResources) {
                    if ($IsWindows) {
                        dotnet run --project "$name/$name.csproj" -c Release --no-restore -f net481
                    }
                    dotnet run --project "$name/$name.csproj" -c Release --no-restore -f net10.0 -- $fixtures
                }
            }
        }
        # Compile the actual user-facing examples from both distribution surfaces.
        $archive = [IO.Compression.ZipFile]::OpenRead((Get-ChildItem -LiteralPath $Feed -Filter '*.nupkg').FullName)
        try {
            $reader = [IO.StreamReader]::new($archive.GetEntry('README.md').Open())
            try { $packedReadme = $reader.ReadToEnd() } finally { $reader.Dispose() }
        } finally { $archive.Dispose() }

        $examples = [ordered]@{ RootExample = (Get-Content -Raw "$root/README.md"); PackageExample = $packedReadme }
        foreach ($name in $examples.Keys) {
            dotnet new console --framework net10.0 --no-restore --output $name
            Push-Location $name
            try {
                $markdown = $examples[$name]
                $install = [regex]::Match($markdown, '(?m)^dotnet add package KeelMatrix\.ImageMetadataFilter --version (\d+\.\d+\.\d+)\s*$')
                $code = [regex]::Match($markdown, '(?ms)^```csharp\r?\n(.+?)^```\s*$')
                if (!$install.Success -or !$code.Success) { throw 'Expected the documented install command and C# example.' }
                $version = $install.Groups[1].Value
                dotnet add package KeelMatrix.ImageMetadataFilter --version $version --no-restore
                dotnet restore --packages "$work/cache" --configfile "$work/NuGet.config"
                $assets = Get-Content -Raw obj/project.assets.json | ConvertFrom-Json -AsHashtable
                if (!$assets.libraries.Contains("KeelMatrix.ImageMetadataFilter/$version")) { throw 'Package example restored a different version.' }
                [IO.File]::WriteAllText("$pwd/Program.cs", $code.Groups[1].Value)
                dotnet build -c Release --no-restore
                $dll = "$pwd/bin/Release/net10.0/$name.dll"
                Copy-Item "$fixtures/base.jpg" sample.jpg -Force
                dotnet $dll
                $expected = (Get-FileHash "$fixtures/base.jpg").Hash
                if ((Get-FileHash sample.filtered.jpg).Hash -ne $expected) { throw 'Example did not publish the complete JPEG.' }
                [IO.File]::WriteAllText("$pwd/sample.jpg", 'unrecognized input')
                $message = (dotnet $dll 2>&1 | Out-String).Trim()
                if ($message -ne 'Upload refused (UnsupportedFormat).' -or (Get-FileHash sample.filtered.jpg).Hash -ne $expected) {
                    throw 'Example mishandled a refusal without a known offset.'
                }
                $jpeg = [IO.File]::ReadAllBytes("$fixtures/base.jpg")
                $truncated = [byte[]]::new(131072)
                [Array]::Copy($jpeg, $truncated, $jpeg.Length - 2)
                [IO.File]::WriteAllBytes("$pwd/sample.jpg", $truncated)
                $message = (dotnet $dll 2>&1 | Out-String).Trim()
                if ($message -ne 'Upload refused (MalformedContainer) at byte 131072.' -or (Get-FileHash sample.filtered.jpg).Hash -ne $expected) {
                    throw 'Example published partial output or mishandled a late refusal.'
                }
            } finally { Pop-Location }
        }
    } finally { Pop-Location }
} finally {
    $resolved = (Resolve-Path -LiteralPath $work).Path
    if ((Split-Path -Parent $resolved) -eq $scratch.TrimEnd([IO.Path]::DirectorySeparatorChar) -and
        (Split-Path -Leaf $resolved) -match '^imf-consumer-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
