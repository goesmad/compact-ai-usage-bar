$ErrorActionPreference = 'Stop'
$exe = Get-Item -LiteralPath (Join-Path $PSScriptRoot 'bin\CompactAiUsageBar.exe')
$programs = [Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)
$shortcutPath = Join-Path $programs 'Compact AI Usage Bar.lnk'
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $exe.FullName
$shortcut.WorkingDirectory = $exe.DirectoryName
$shortcut.IconLocation = $exe.FullName + ',0'
$shortcut.Description = 'Compact desktop usage overlay for Codex and Claude Code'
$shortcut.Save()

$appPaths = 'Software\Microsoft\Windows\CurrentVersion\App Paths'
$appPath = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey("$appPaths\CompactAiUsageBar.exe")
try {
    $appPath.SetValue('', $exe.FullName, [Microsoft.Win32.RegistryValueKind]::String)
} finally {
    $appPath.Dispose()
}

$oldShortcut = Join-Path $programs 'Token Spend Watcher.lnk'
$oldExe = Join-Path (Join-Path (Split-Path -Parent $PSScriptRoot) 'token-spend-watcher') 'bin\TokenSpendWatcher.exe'
if ((Test-Path -LiteralPath $oldShortcut) -and $shell.CreateShortcut($oldShortcut).TargetPath -eq $oldExe) {
    Remove-Item -LiteralPath $oldShortcut
}
$oldKey = "$appPaths\TokenSpendWatcher.exe"
if ([Microsoft.Win32.Registry]::GetValue("HKEY_CURRENT_USER\$oldKey", '', $null) -eq $oldExe) {
    [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKey($oldKey, $false)
}

Get-Item -LiteralPath $shortcutPath
