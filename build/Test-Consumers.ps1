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
    $fixtures = "$root/tests/KeelMatrix.ImageMetadataFilter.Tests/Fixtures"
    $projects = @('samples/Upload')
    if ($MeasureResources) { $projects += 'tests/Resources' }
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
            } else { dotnet run --project "$name/$name.csproj" -c Release --no-restore -- $fixtures }
        }
    } finally { Pop-Location }
} finally {
    $resolved = (Resolve-Path -LiteralPath $work).Path
    if ((Split-Path -Parent $resolved) -eq $scratch.TrimEnd([IO.Path]::DirectorySeparatorChar) -and
        (Split-Path -Leaf $resolved) -match '^imf-consumer-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
