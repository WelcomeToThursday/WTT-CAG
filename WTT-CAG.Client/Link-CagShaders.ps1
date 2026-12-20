# Links CAG's Shaders folder into the Unity project, so Unity sees every save without copying.
# Run once, with Unity closed:
#   powershell -ExecutionPolicy Bypass -File Link-CagShaders.ps1 -CagShaders "C:\path\to\WTT-CAG.Client\Shaders"
#
# What it does:
#   - For each shader in CAG's Shaders folder that Unity already has in the Unity folder, it copies
#     Unity's .meta next to CAG's shader (the .meta holds the asset's ID and its AssetBundle label),
#     then moves Unity's copy and .meta into a backup folder in the Unity project (nothing is deleted).
#   - Creates Assets\CAG\CAGShaders (or -UnityFolder\CAGShaders) as a junction to CAG's Shaders folder. No admin rights needed.
param(
    [string]$UnityProject = "C:\Users\ngerwing\Documents\SPTMOD\Development\WTT-SDK-2022",
    [Parameter(Mandatory = $true)][string]$CagShaders,
    [string]$UnityFolder = "Assets\CAG",
    [string]$LinkName = "CAGShaders"
)

$ErrorActionPreference = "Stop"

if (Get-Process -Name "Unity" -ErrorAction SilentlyContinue) {
    throw "Close Unity first. If it's open while the shaders move, it drops their .meta (ID and bundle label)."
}

$cag = (Resolve-Path $CagShaders).Path
$thermals = Join-Path $UnityProject $UnityFolder
$link = Join-Path $thermals $LinkName

if (Test-Path $link) {
    Write-Host "Already linked: $link"
    return
}

New-Item -ItemType Directory -Force -Path $thermals | Out-Null
$backup = Join-Path $UnityProject ("ShaderBackup-" + (Get-Date -Format "yyyyMMdd-HHmmss"))

foreach ($shader in Get-ChildItem -Path $cag -Filter "*.shader") {
    $old = Join-Path $thermals $shader.Name
    if (-not (Test-Path $old)) { continue }

    $meta = "$old.meta"
    $cagMeta = Join-Path $cag ($shader.Name + ".meta")
    if ((Test-Path $meta) -and -not (Test-Path $cagMeta)) { Copy-Item $meta $cagMeta }

    New-Item -ItemType Directory -Force -Path $backup | Out-Null
    Move-Item $old $backup
    if (Test-Path $meta) { Move-Item $meta $backup }

    Write-Host "Moved Unity's $($shader.Name) to $backup; its .meta now sits next to CAG's copy."
}

New-Item -ItemType Junction -Path $link -Target $cag | Out-Null
Write-Host "Linked $link -> $cag"
Write-Host "Open Unity. Shaders that were already there keep their bundle label; give any new one (FootprintDecal) the same label."
