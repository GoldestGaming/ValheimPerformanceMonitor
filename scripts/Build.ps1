# Builds the plugin, the preloader patcher and the example tool with the Visual Studio Roslyn compiler.
# Works in Windows PowerShell 5.1. Outputs go to outputs\plugin unless -Out names another folder.
# Run: powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Build.ps1 [-Out <folder>]
param(
    [string]$GamePath = 'E:\Program Files\Steam\steamapps\common\Valheim',
    [string]$Csc = 'C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe',
    [string]$Out = ''
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$managed = Join-Path $GamePath 'valheim_Data\Managed'
$core = Join-Path $root 'references\BepInEx\core'
$out = if ($Out) { $Out } else { Join-Path $root 'outputs\plugin' }
[IO.Directory]::CreateDirectory($out) | Out-Null

function Sources([string]$folder) { @(Get-ChildItem (Join-Path $root "src\$folder") -Recurse -Filter *.cs | Where-Object FullName -NotMatch '\\(obj|bin)\\' | ForEach-Object FullName) }
function Compile([string]$name, [string[]]$sources, [string[]]$refs) {
    $dll = Join-Path $out "$name.dll"
    & $Csc /nologo /noconfig /nostdlib+ /target:library /optimize+ /langversion:7.3 /nowarn:1701,1702 "/out:$dll" @($refs | ForEach-Object { "/reference:$_" }) $sources | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$name failed to compile." }
    Write-Host "Built $dll"
    return $dll
}

$unity = 'mscorlib','System','System.Core','netstandard','UnityEngine','UnityEngine.CoreModule','UnityEngine.IMGUIModule','UnityEngine.InputLegacyModule','UnityEngine.TextRenderingModule','UnityEngine.UIModule','UnityEngine.UI','Unity.TextMeshPro','Newtonsoft.Json','assembly_utils','assembly_valheim','UnityEngine.AssetBundleModule','UnityEngine.AudioModule','UnityEngine.PhysicsModule','UnityEngine.ParticleSystemModule','UnityEngine.AnimationModule','System.IO.Compression' |
    ForEach-Object { Join-Path $managed "$_.dll" } | Where-Object { Test-Path $_ }
$bepinex = (Join-Path $core 'BepInEx.dll'), (Join-Path $core '0Harmony.dll')

$plugin = Compile 'ValheimPerformanceMonitor' ((Sources 'ValheimPerformanceMonitor.Core') + (Sources 'ValheimPerformanceMonitor.Plugin')) ($unity + $bepinex)
& (Join-Path $PSScriptRoot 'Strip-ParameterNames.ps1') -Dll $plugin -Cecil (Join-Path $core 'Mono.Cecil.dll')
$base = 'mscorlib','System','System.Core' | ForEach-Object { Join-Path $managed "$_.dll" }
Compile 'ValheimPerformanceMonitor.Preloader' (Sources 'ValheimPerformanceMonitor.Preloader') ($base + (Join-Path $core 'BepInEx.dll') + (Join-Path $core 'Mono.Cecil.dll')) | Out-Null
Compile 'VpmExampleTool' (Sources 'VpmExampleTool') ($unity + $bepinex + $plugin) | Out-Null
