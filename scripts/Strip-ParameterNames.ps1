# Removes parameter names the plugin never needs at run time, to shrink the DLL.
# Kept: constructors (JSON may bind by name), externally visible methods (the VpmApi surface that
# tool authors compile against), and every method of a type that holds Harmony patches, because
# Harmony matches patch arguments (__instance, __result, original argument names) by name.
# Run by Build.ps1 after compiling; works in Windows PowerShell 5.1.
param([Parameter(Mandatory = $true)][string]$Dll, [Parameter(Mandatory = $true)][string]$Cecil)
$ErrorActionPreference = 'Stop'
[Reflection.Assembly]::LoadFrom($Cecil) | Out-Null

# Types whose methods Harmony binds by name; GameHooks, ServerStats, DiagnoseProfiler, ImpactGate and F2Replacement register
# theirs with new HarmonyMethod(...), the rest carry [HarmonyPatch].
$harmonyTypes = @('GameHooks', 'ServerStats', 'DiagnoseProfiler', 'ImpactGate', 'F2Replacement')

function Test-Visible($method) {
    if (-not ($method.IsPublic -or $method.IsFamily -or $method.IsFamilyOrAssembly)) { return $false }
    $t = $method.DeclaringType
    while ($t -ne $null) {
        if (-not ($t.IsPublic -or $t.IsNestedPublic -or $t.IsNestedFamily -or $t.IsNestedFamilyOrAssembly)) { return $false }
        $t = $t.DeclaringType
    }
    return $true
}
function Test-Harmony($type) {
    for ($t = $type; $t -ne $null; $t = $t.DeclaringType) {
        if ($harmonyTypes -contains $t.Name) { return $true }
        foreach ($a in $t.CustomAttributes) { if ($a.AttributeType.Name -like 'Harmony*') { return $true } }
        foreach ($m in $t.Methods) { foreach ($a in $m.CustomAttributes) { if ($a.AttributeType.Name -like 'Harmony*') { return $true } } }
    }
    return $false
}
function Get-AllTypes($types) { foreach ($t in $types) { $t; if ($t.HasNestedTypes) { Get-AllTypes $t.NestedTypes } } }

$bytes = [IO.File]::ReadAllBytes($Dll)
$module = [Mono.Cecil.ModuleDefinition]::ReadModule((New-Object IO.MemoryStream (, $bytes)))
$stripped = 0
foreach ($type in (Get-AllTypes $module.Types)) {
    if (Test-Harmony $type) { continue }
    foreach ($method in $type.Methods) {
        if ($method.IsConstructor -or -not $method.HasParameters -or (Test-Visible $method)) { continue }
        foreach ($p in $method.Parameters) {
            if ($p.Name -and -not $p.HasConstant -and -not $p.HasCustomAttributes) { $p.Name = ''; $stripped++ }
        }
    }
}
$module.Write($Dll)
$module.Dispose()
Write-Host ("Stripped {0} parameter names: {1:N1} kB -> {2:N1} kB" -f $stripped, ($bytes.Length / 1kb), ((Get-Item $Dll).Length / 1kb))
