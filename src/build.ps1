# Builds RuLocRuntime.dll with the .NET Framework 4 csc.exe that ships with Windows (C# 5).
#   powershell -ExecutionPolicy Bypass -File src\build.ps1 -KspDir "D:\Games\Kerbal Space Program" [-Install]
# Requires Harmony (GameData\000_Harmony\0Harmony.dll). -Install copies the DLL and the mod files to
# GameData\WLAXID_RuLocalization (the game must be closed).
param(
    [string]$KspDir = $env:KSP_GAME_DIR,
    [switch]$Install
)
$ErrorActionPreference = 'Stop'
if (-not $KspDir) { $KspDir = Join-Path ${env:ProgramFiles(x86)} 'Steam\steamapps\common\Kerbal Space Program' }
$managed = Join-Path $KspDir 'KSP_x64_Data\Managed'
if (-not (Test-Path (Join-Path $managed 'Assembly-CSharp.dll'))) { throw "KSP not found in '$KspDir' (pass -KspDir or set KSP_GAME_DIR)" }
$harmony = Join-Path $KspDir 'GameData\000_Harmony\0Harmony.dll'
if (-not (Test-Path $harmony)) { throw "Harmony not found: $harmony" }
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = Split-Path -Parent $here
$mod = Join-Path $repo 'GameData\WLAXID_RuLocalization'
$out = Join-Path $mod 'Plugins\RuLocRuntime.dll'
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null
$refs = 'Assembly-CSharp', 'UnityEngine', 'UnityEngine.CoreModule', 'UnityEngine.IMGUIModule', 'UnityEngine.UI',
        'UnityEngine.UIModule', 'UnityEngine.TextRenderingModule'
$cscArgs = @('/nologo', '/target:library', '/optimize+', "/out:$out", "/r:$harmony")
$cscArgs += $refs | ForEach-Object { '/r:' + (Join-Path $managed "$_.dll") }
$cscArgs += Join-Path $here 'RuLocRuntime.cs'
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "csc failed with exit code $LASTEXITCODE" }
Write-Host "Built: $out"

if ($Install) {
    if (Get-Process KSP_x64 -ErrorAction SilentlyContinue) { throw 'KSP is running: close it before installing' }
    $dst = Join-Path $KspDir 'GameData\WLAXID_RuLocalization'
    New-Item -ItemType Directory -Force $dst | Out-Null
    Copy-Item (Join-Path $mod '*') $dst -Recurse -Force
    Write-Host "Installed: $dst"
}
