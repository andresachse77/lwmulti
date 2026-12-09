# Baut LastWarMulti.exe (C#, .NET Framework 4 - auf jedem Windows vorhanden) und legt
# einen Startmenue-Eintrag "Last War Multi" an, den man per Rechtsklick anheften kann.
param([switch]$Desktop)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc  = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$out  = Join-Path $root 'LastWarMulti.exe'
$ico  = Join-Path $env:LOCALAPPDATA 'FunFly\Last War-Survival Game\icon.ico'

$iconArg = @()
if (Test-Path $ico) { Copy-Item $ico (Join-Path $root 'src\app.ico') -Force }
if (Test-Path (Join-Path $root 'src\app.ico')) { $iconArg = @("/win32icon:$(Join-Path $root 'src\app.ico')") }

& $csc /nologo /optimize+ /target:winexe /platform:anycpu "/out:$out" @iconArg `
    /r:System.Management.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    (Join-Path $root 'src\LastWarMulti.cs')
if ($LASTEXITCODE -ne 0) { throw "Kompilieren fehlgeschlagen" }
Write-Host "Gebaut: $out"

$shell = New-Object -ComObject WScript.Shell
$targets = @([Environment]::GetFolderPath('Programs'))
if ($Desktop) { $targets += [Environment]::GetFolderPath('Desktop') }
foreach ($dir in $targets) {
    $lnk = $shell.CreateShortcut((Join-Path $dir 'Last War Multi.lnk'))
    $lnk.TargetPath = $out
    $lnk.WorkingDirectory = $root
    $lnk.Description = 'Mehrere Last-War-Accounts gleichzeitig starten'
    $lnk.IconLocation = "$out,0"
    $lnk.Save()
    Write-Host "Verknuepfung: $(Join-Path $dir 'Last War Multi.lnk')"
}
