param(
    [string]$TargetDir = 'D:\ai_apps\auto-typer'
)

$ErrorActionPreference = 'Stop'

$sourceDir = (Resolve-Path -LiteralPath $PSScriptRoot).Path.TrimEnd('\')
$destDir = $TargetDir.TrimEnd('\')

if ($sourceDir -ne $destDir) {
    if (-not (Test-Path -LiteralPath $destDir)) {
        New-Item -ItemType Directory -Path $destDir -Force | Out-Null
    }
    Write-Host "Copying files from $sourceDir to $destDir ..."
    Copy-Item -Path (Join-Path $sourceDir '*') -Destination $destDir -Recurse -Force
}

$exePath = Join-Path $destDir '自动打字.exe'
if (-not (Test-Path -LiteralPath $exePath)) {
    throw "Executable not found: $exePath"
}

$desktop = [Environment]::GetFolderPath('Desktop')
$shortcutPath = Join-Path $desktop '自动打字.lnk'

$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $exePath
$shortcut.WorkingDirectory = $destDir
$shortcut.IconLocation = "$exePath,0"
$shortcut.Description = 'AutoTyper - Remote Desktop Keyboard Input Tool'
$shortcut.Save()

Write-Host "Installed folder: $destDir" -ForegroundColor Green
Write-Host "Desktop shortcut: $shortcutPath" -ForegroundColor Green
