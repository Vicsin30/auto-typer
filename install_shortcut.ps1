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
    Write-Host "Copying project files from $sourceDir to $destDir ..."
    $items = Get-ChildItem -LiteralPath $sourceDir -Force | Where-Object {
        $_.Name -notin @('.git', '自动打字.exe', '自动打字.old.exe')
    }
    foreach ($item in $items) {
        Copy-Item -LiteralPath $item.FullName -Destination $destDir -Recurse -Force
    }

    $oldBackup = Join-Path $destDir '自动打字.old.exe'
    if (Test-Path -LiteralPath $oldBackup) {
        Remove-Item -LiteralPath $oldBackup -Force -ErrorAction SilentlyContinue
    }

    $srcExe = Join-Path $sourceDir '自动打字.exe'
    $dstExe = Join-Path $destDir '自动打字.exe'
    if (Test-Path -LiteralPath $srcExe) {
        try {
            Copy-Item -LiteralPath $srcExe -Destination $dstExe -Force
        }
        catch {
            if (Test-Path -LiteralPath $dstExe) {
                Move-Item -LiteralPath $dstExe -Destination $oldBackup -Force
                Copy-Item -LiteralPath $srcExe -Destination $dstExe -Force
                Write-Host "NOTE: Old running exe was renamed to 自动打字.old.exe; close old window and reopen v1.1." -ForegroundColor Yellow
            }
            else {
                throw
            }
        }
    }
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
