# Dot-source from a test script. Compiles C# sources with the Visual Studio Roslyn compiler and loads
# the result, so the tests run in Windows PowerShell 5.1 (whose Add-Type compiler only knows C# 5).
$script:RoslynCsc = 'C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe'
$script:GameManaged = 'E:\Program Files\Steam\steamapps\common\Valheim\valheim_Data\Managed'
$script:TestRoot = Split-Path $PSScriptRoot -Parent

# -Json references and loads the game's Newtonsoft.Json.
function Add-RoslynType {
    param([string[]]$Path = @(), [string]$TypeDefinition = '', [string[]]$Reference = @(), [switch]$Json)
    $out = Join-Path $script:TestRoot ('outputs\ps-tests\' + [Guid]::NewGuid().ToString('N'))
    [IO.Directory]::CreateDirectory($out) | Out-Null
    $sources = @($Path)
    if ($TypeDefinition.Length -gt 0) {
        $inline = Join-Path $out 'Inline.cs'
        [IO.File]::WriteAllText($inline, $TypeDefinition)
        $sources += $inline
    }
    $netstandard = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'netstandard.dll'
    $refs = @('System.Core.dll', $netstandard) + $Reference
    if ($Json) {
        $jsonDll = Join-Path $out 'Newtonsoft.Json.dll'
        Copy-Item (Join-Path $script:GameManaged 'Newtonsoft.Json.dll') $jsonDll
        $refs += $jsonDll
        [Reflection.Assembly]::LoadFrom($jsonDll) | Out-Null
    }
    $dll = Join-Path $out 'Tests.dll'
    & $script:RoslynCsc /nologo /target:library /langversion:7.3 /nowarn:1701,1702 "/out:$dll" @($refs | ForEach-Object { "/r:$_" }) $sources | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Test sources failed to compile.' }
    [Reflection.Assembly]::LoadFrom($dll) | Out-Null
}
