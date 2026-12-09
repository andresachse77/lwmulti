# Einmalige Einrichtung: legt den lokalen Windows-Benutzer fuer eine weitere
# Last-War-Instanz an und gibt ihm Lesezugriff auf Spiel und Spieldaten.
# Muss als Administrator laufen (das Skript fragt per UAC selbst nach).
param(
    [string]$UserName = 'LastWar2',
    [string]$GameRoot = (Join-Path $env:LOCALAPPDATA 'FunFly\Last War-Survival Game'),
    [string]$DataRoot = (Join-Path ([Environment]::GetFolderPath('UserProfile')) 'AppData\LocalLow\FunFly\Last War-Survival Game'),
    [switch]$HideFromLogin
)
$ErrorActionPreference = 'Stop'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    # Pfade explizit mitgeben, damit sie auch bei einem anderen Admin-Konto stimmen.
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"",
        '-UserName', $UserName, '-GameRoot', "`"$GameRoot`"", '-DataRoot', "`"$DataRoot`"")
    if ($HideFromLogin) { $argList += '-HideFromLogin' }
    Start-Process powershell.exe -Verb RunAs -ArgumentList ($argList -join ' ') -Wait
    return
}

try {
    if (-not (Test-Path (Join-Path $GameRoot 'Game\LastWar.exe'))) { throw "LastWar.exe nicht gefunden unter $GameRoot\Game" }
    if (-not (Test-Path $DataRoot)) { throw "Spieldaten nicht gefunden: $DataRoot (Spiel einmal normal starten)" }

    $account = "$env:COMPUTERNAME\$UserName"
    if (Get-LocalUser -Name $UserName -ErrorAction SilentlyContinue) {
        Write-Host "Benutzer $UserName existiert schon, wird weiterverwendet."
    } else {
        Write-Host "Lege lokalen Windows-Benutzer '$UserName' an."
        do {
            $pw1 = Read-Host "Neues Passwort fuer $UserName" -AsSecureString
            $pw2 = Read-Host "Passwort wiederholen" -AsSecureString
            $same = ([Net.NetworkCredential]::new('', $pw1).Password -ceq [Net.NetworkCredential]::new('', $pw2).Password) -and $pw1.Length -gt 0
            if (-not $same) { Write-Host "Passwoerter leer oder ungleich, nochmal." -ForegroundColor Yellow }
        } until ($same)
        New-LocalUser -Name $UserName -Password $pw1 -FullName "Last War $UserName" `
            -Description 'Weitere Last-War-Instanz' -PasswordNeverExpires | Out-Null
        $usersGroup = Get-LocalGroup -SID 'S-1-5-32-545'   # "Benutzer"
        Add-LocalGroupMember -Group $usersGroup -Member $UserName
    }

    # Spielordner: Aendern (der Launcher schreibt dort Log/Lock/Updates).
    # Spieldaten des Hauptkontos: nur Lesen (zum Kopieren von Tabellen/Skripten/Bildern).
    # Login-Daten werden NICHT kopiert, siehe LastWar2-Inner.ps1.
    foreach ($pair in @(@($GameRoot, 'M'), @($DataRoot, 'RX'))) {
        Write-Host "Rechte $($pair[1]) fuer $UserName auf: $($pair[0])"
        & icacls.exe $pair[0] /grant "${account}:(OI)(CI)$($pair[1])" | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "icacls fehlgeschlagen fuer $($pair[0])" }
    }

    if ($HideFromLogin) {
        $key = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\SpecialAccounts\UserList'
        New-Item -Path $key -Force | Out-Null
        New-ItemProperty -Path $key -Name $UserName -Value 0 -PropertyType DWord -Force | Out-Null
        Write-Host "$UserName wird auf dem Anmeldebildschirm ausgeblendet."
    }

    Write-Host "`nFertig. Account jetzt in Last War Multi starten." -ForegroundColor Green
} catch {
    Write-Host "FEHLER: $_" -ForegroundColor Red
}
Read-Host "Enter zum Schliessen"
