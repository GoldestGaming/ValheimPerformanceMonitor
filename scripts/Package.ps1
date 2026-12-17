# Builds the Thunderstore package from outputs\plugin into outputs\release. Run Build.ps1 first.
# Run: powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Package.ps1
# Zip entries use forward slashes (Compress-Archive in Windows PowerShell 5.1 writes backslashes,
# which Thunderstore rejects). The example tool is not shipped: it is a developer sample.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$version = ([regex]::Match([IO.File]::ReadAllText((Join-Path $root 'src\ValheimPerformanceMonitor.Plugin\BenchmarkResult.cs')), 'Tool = "([0-9.]+)"')).Groups[1].Value
if (-not $version) { throw 'Version not found in BenchmarkResult.cs.' }
$plugin = Join-Path $root 'outputs\plugin'
$package = Join-Path $root 'package'
$manifest = [ordered]@{
    name = 'ValheimPerformanceMonitor'
    version_number = $version
    website_url = 'https://github.com/GoldestGaming/ValheimPerformanceMonitor'
    description = 'Benchmark and diagnose Valheim performance: frame times, hitches and their causes, per-mod cost, load times, server stats, errors and a shareable report.'
    dependencies = @('denikson-BepInExPack_Valheim-5.4.2350')
}
if ($manifest.description.Length -gt 250) { throw 'Thunderstore descriptions are limited to 250 characters.' }
$entries = [ordered]@{
    'manifest.json' = $null
    'README.md' = Join-Path $root 'docs\mod-page.md'
    'CHANGELOG.md' = Join-Path $package 'CHANGELOG.md'
    'icon.png' = Join-Path $package 'icon.png'
    'plugins/ValheimPerformanceMonitor.dll' = Join-Path $plugin 'ValheimPerformanceMonitor.dll'
    'patchers/ValheimPerformanceMonitor.Preloader.dll' = Join-Path $plugin 'ValheimPerformanceMonitor.Preloader.dll'
}
$out = Join-Path $root 'outputs\release'
[IO.Directory]::CreateDirectory($out) | Out-Null
$zip = Join-Path $out "ValheimPerformanceMonitor-$version.zip"
if (Test-Path $zip) { Remove-Item $zip }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
try {
    foreach ($name in $entries.Keys) {
        if ($name -eq 'manifest.json') {
            $entry = $archive.CreateEntry($name)
            $writer = New-Object IO.StreamWriter($entry.Open(), (New-Object Text.UTF8Encoding($false)))
            try { $writer.Write(($manifest | ConvertTo-Json)) } finally { $writer.Dispose() }
            continue
        }
        $source = $entries[$name]
        if (-not (Test-Path $source)) { throw "Missing $source" }
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $source, $name) | Out-Null
    }
} finally { $archive.Dispose() }
Write-Host "Packaged $zip"
