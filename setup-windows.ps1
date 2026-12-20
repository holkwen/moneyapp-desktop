# Adds shortcuts and opens .moneyapp files with MoneyApp Desktop, for the current Windows user only.
#   powershell -ExecutionPolicy Bypass -File setup-windows.ps1            set up (repeat after moving the folder)
#   powershell -ExecutionPolicy Bypass -File setup-windows.ps1 -Remove    undo
param([switch]$Remove)
$ErrorActionPreference = 'Stop'

$exe = 'MoneyAppDesktop.exe', 'publish\MoneyAppDesktop.exe' | ForEach-Object { Join-Path $PSScriptRoot $_ } | Where-Object { Test-Path $_ } | Select-Object -First 1
$links = 'Desktop', 'Programs' | ForEach-Object { Join-Path ([Environment]::GetFolderPath($_)) 'MoneyApp Desktop.lnk' }
$classes = 'HKCU:\Software\Classes'
$type = 'MoneyAppDesktop.File'

if ($Remove) {
    $links | Where-Object { Test-Path $_ } | Remove-Item
    if (Test-Path "$classes\$type") { Remove-Item "$classes\$type" -Recurse }
    if ((Test-Path "$classes\.moneyapp") -and (Get-Item "$classes\.moneyapp").GetValue('') -eq $type) { Remove-Item "$classes\.moneyapp" -Recurse }
}
else {
    if (-not $exe) { throw 'MoneyAppDesktop.exe was not found next to this script or in the publish folder.' }
    $shell = New-Object -ComObject WScript.Shell
    foreach ($path in $links) {
        $link = $shell.CreateShortcut($path)
        $link.TargetPath = $exe
        $link.WorkingDirectory = Split-Path $exe
        $link.Description = 'Your MoneyApp data'
        $link.Save()
    }
    $values = [ordered]@{
        "$classes\$type"                    = 'MoneyApp data'
        "$classes\$type\DefaultIcon"        = "`"$exe`",0"
        "$classes\$type\shell\open\command" = "`"$exe`" `"%1`""
        "$classes\.moneyapp"                = $type
    }
    foreach ($key in $values.Keys) {
        if (-not (Test-Path $key)) { New-Item $key -Force | Out-Null }
        Set-Item $key $values[$key]
    }
}

# tell Explorer that file types changed, so icons update without signing out
Add-Type -Namespace Win32 -Name Shell -MemberDefinition '[DllImport("shell32.dll")] public static extern void SHChangeNotify(int id, uint flags, IntPtr a, IntPtr b);'
[Win32.Shell]::SHChangeNotify(0x08000000, 0, [IntPtr]::Zero, [IntPtr]::Zero)
if ($Remove) { 'Removed.' } else { 'Done.' }
