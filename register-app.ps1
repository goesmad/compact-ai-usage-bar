$ErrorActionPreference = 'Stop'
$exe = Get-Item -LiteralPath (Join-Path $PSScriptRoot 'bin\TokenSpendWatcher.exe')
$programs = [Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)
$shortcutPath = Join-Path $programs 'Token Spend Watcher.lnk'
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $exe.FullName
$shortcut.WorkingDirectory = $exe.DirectoryName
$shortcut.IconLocation = $exe.FullName + ',0'
$shortcut.Description = 'Codex token usage and quota overlay'
$shortcut.Save()

$appPath = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey(
    'Software\Microsoft\Windows\CurrentVersion\App Paths\TokenSpendWatcher.exe')
try {
    $appPath.SetValue('', $exe.FullName, [Microsoft.Win32.RegistryValueKind]::String)
} finally {
    $appPath.Dispose()
}

Get-Item -LiteralPath $shortcutPath
