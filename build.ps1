# Builds the mod and installs it into the game (close the game first).
# Usage: powershell -ExecutionPolicy Bypass -File build.ps1 -Game "C:\path\to\GR" [-NoInstall]
param([string]$Game = "C:\Program Files (x86)\Steam\steamapps\common\GR", [switch]$NoInstall)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$m = "$game\GR_Data\Managed"
$b = "$game\BepInEx\core"
$refs = @('mscorlib','netstandard','System','System.Core','UnityEngine','UnityEngine.CoreModule',
          'UnityEngine.IMGUIModule','UnityEngine.TextRenderingModule','UnityEngine.MathematicsModule','UnityEngine.UIElementsModule','ProjectAssembly','GlobalAssembly','MapSystem','Unity.Localization','Unity.ResourceManager','BuildingSystem','Unity.Addressables','UnityEngine.ImageConversionModule','UnityEngine.PhysicsModule','UnityEngine.AnimationModule','AstarPathfindingProject','PackageTools','Drawing') |
        ForEach-Object { "/r:$m\$_.dll" }
$refs += "/r:$b\BepInEx.dll"
$refs += "/r:$b\0Harmony.dll"
$out = "$here\GSSI.ChiefDispatch.dll"
& C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /nostdlib /noconfig /target:library `
    /utf8output /codepage:65001 "/out:$out" @refs "$here\ChiefDispatch.cs" "$here\MapTiles.cs" "$here\RuLang.cs" "$here\BaseRooms.cs" "$here\Wards.cs" "$here\Props.cs" "$here\Access.cs" "$here\Staff.cs" "$here\Roads.cs" "$here\Parking.cs" "$here\Walkways.cs" "$here\Rounds.cs" "$here\Remote.cs"
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
if ($NoInstall) { Write-Host "Built: $out"; exit 0 }
if (Get-Process GR -ErrorAction SilentlyContinue) { Write-Host 'The game is running: close it to update the mod.'; exit 1 }
New-Item -ItemType Directory -Force "$game\BepInEx\plugins" | Out-Null
Copy-Item $out "$game\BepInEx\plugins\" -Force
New-Item -ItemType Directory -Force "$game\BepInEx\plugins\GSSI_ru" | Out-Null
if (Test-Path "$here\ru.tsv") { Copy-Item "$here\ru.tsv" "$game\BepInEx\plugins\GSSI_ru\" -Force }
if (Test-Path "$here\features.tsv") { Copy-Item "$here\features.tsv" "$game\BepInEx\plugins\GSSI_ru\" -Force }
New-Item -ItemType Directory -Force "$game\BepInEx\plugins\GSSI_icons" | Out-Null
Copy-Item "$here\icons\gr_*.png" "$game\BepInEx\plugins\GSSI_icons\" -Force
New-Item -ItemType Directory -Force "$game\BepInEx\plugins\GSSI_models" | Out-Null
Copy-Item "$here\models\*.grm" "$game\BepInEx\plugins\GSSI_models\" -Force
New-Item -ItemType Directory -Force "$game\BepInEx\plugins\GSSI_wards" | Out-Null
Copy-Item "$here\severity.tsv" "$game\BepInEx\plugins\GSSI_wards\" -Force
Write-Host 'Done: the mod is installed in BepInEx\plugins'
