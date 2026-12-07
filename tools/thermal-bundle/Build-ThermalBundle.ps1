param(
    [Parameter(Mandatory)]
    [string]$UnityEditor,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../../WTT-CAG.Client/Bundles')
)

$ErrorActionPreference = 'Stop'
$editorPath = (Get-Item -LiteralPath $UnityEditor).FullName
$UnityVersion = '6000.5.7f1'
$bundleName = 'thermaltraceoverlay.bundle'
$shaderSource = Join-Path $PSScriptRoot '../../WTT-CAG.Client/Shaders'
$temporaryParent = (Get-Item -LiteralPath (Join-Path ([IO.Path]::GetTempPath()) '.')).FullName
$projectName = "WTT-CAG-ThermalBundle-$([Guid]::NewGuid().ToString('N'))"
$projectPath = (New-Item -ItemType Directory -Path (Join-Path $temporaryParent $projectName)).FullName
$logPath = Join-Path $projectPath 'Editor.log'

New-Item -ItemType Directory -Path @(
    (Join-Path $projectPath 'Assets/Editor')
    (Join-Path $projectPath 'Assets/Thermals')
    (Join-Path $projectPath 'Packages')
    (Join-Path $projectPath 'ProjectSettings')
) | Out-Null

Set-Content -LiteralPath (Join-Path $projectPath 'Packages/manifest.json') -Value '{"dependencies":{"com.unity.modules.assetbundle":"1.0.0"}}'
Set-Content -LiteralPath (Join-Path $projectPath 'ProjectSettings/ProjectVersion.txt') -Value "m_EditorVersion: $UnityVersion"
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ThermalBundleBuild.cs') -Destination (Join-Path $projectPath 'Assets/Editor')

$shaders = [ordered]@{
    'FusionNVG.shader' = '444e7f77dbc848b9af3400299484b246'
    'ThermalTraceOverlay.shader' = '7fcfbebfafde4bdd97d50ca11dce251b'
}
foreach ($shader in $shaders.GetEnumerator()) {
    $targetPath = Join-Path $projectPath "Assets/Thermals/$($shader.Key)"
    Copy-Item -LiteralPath (Join-Path $shaderSource $shader.Key) -Destination $targetPath
    Set-Content -LiteralPath "$targetPath.meta" -Value @('fileFormatVersion: 2', "guid: $($shader.Value)")
}

$unity = Start-Process -FilePath $editorPath -WindowStyle Hidden -Wait -PassThru -ArgumentList @(
    '-batchmode', '-quit', '-buildTarget', 'Win64', '-force-d3d11',
    '-projectPath', ('"{0}"' -f $projectPath),
    '-logFile', ('"{0}"' -f $logPath),
    '-executeMethod', 'ThermalBundleBuild.Build'
)

$bundlePath = Join-Path $projectPath "AssetBundles/$bundleName"
if ($unity.ExitCode -ne 0 -or !(Test-Path -LiteralPath $bundlePath -PathType Leaf) -or
    !(Select-String -LiteralPath $logPath -SimpleMatch 'CAG thermal bundle verified.')) {
    if (Test-Path -LiteralPath $logPath) { Get-Content -LiteralPath $logPath -Tail 45 | Write-Host }
    throw "Unity did not build and verify $bundleName. The project and log are at $projectPath"
}

$destination = (New-Item -ItemType Directory -Path $OutputDirectory -Force).FullName
$destinationPath = Join-Path $destination $bundleName
$stagedBundle = Join-Path $destination "$projectName.bundle"
try {
    Copy-Item -LiteralPath $bundlePath -Destination $stagedBundle
    if ([IO.File]::Exists($destinationPath)) {
        [IO.File]::Replace($stagedBundle, $destinationPath, [NullString]::Value)
    }
    else {
        [IO.File]::Move($stagedBundle, $destinationPath)
    }
}
finally {
    [IO.File]::Delete($stagedBundle)
}
Write-Output $destinationPath

$temporaryProject = Get-Item -LiteralPath $projectPath
if ($temporaryProject.Parent.FullName -eq $temporaryParent -and $temporaryProject.Name -eq $projectName) {
    Remove-Item -LiteralPath $temporaryProject.FullName -Recurse -Force
}
