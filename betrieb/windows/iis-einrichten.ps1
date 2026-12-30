#requires -Version 5.1
#requires -RunAsAdministrator
<#
.SYNOPSIS
    Richtet SendHelpWeb als Website im IIS ein. Vorher das Paket sendhelp-server-<Version>-win-x64.zip auspacken.
.DESCRIPTION
    Legt Anwendungspool und Website an, hält den Pool dauerhaft am Laufen und gibt ihm Schreibrechte auf den
    Datenordner. Dauerhaft laufen muss er, weil Alarmierung, Löschfristen und Terminreihen im Hintergrund arbeiten:
    Ein Pool, der nach 20 Minuten ohne Besucher endet, riefe nachts niemanden an.
    Gebraucht werden IIS mit "Anwendungsinitialisierung" und das ASP.NET Core Hosting Bundle (für das Modul;
    die Laufzeit bringt das Paket selbst mit).
.PARAMETER Programm
    Ordner "programm" aus dem Paket.
.PARAMETER Rechnername
    Name, unter dem die Website erreichbar ist, etwa hilfe.example.org.
.PARAMETER Daten
    Ordner für Datenbank, Zugriffsprotokoll und Formularschutz. Er liegt absichtlich außerhalb des Programms,
    damit ein Update ihn nicht berührt.
.PARAMETER Fingerabdruck
    Fingerabdruck eines Zertifikats aus "Lokaler Computer\Eigene Zertifikate". Ohne ihn entsteht nur die Bindung
    auf Port 80, und die Webübersicht leitet auf HTTPS um, das dann noch fehlt.
#>
param(
    [Parameter(Mandatory)][string]$Programm,
    [Parameter(Mandatory)][string]$Rechnername,
    [string]$Daten = (Join-Path $env:ProgramData 'SendHelp'),
    [string]$Fingerabdruck,
    [string]$Name = 'SendHelp'
)

$ErrorActionPreference = 'Stop'
Import-Module WebAdministration

$Programm = (Resolve-Path $Programm).Path
if (-not (Test-Path (Join-Path $Programm 'sendhelp-server.exe'))) { throw "In $Programm liegt kein sendhelp-server.exe." }
if (-not (Test-Path "$env:ProgramFiles\IIS\Asp.Net Core Module\V2\aspnetcorev2.dll")) { throw 'Das ASP.NET Core Hosting Bundle fehlt.' }
if ((Get-WindowsOptionalFeature -Online -FeatureName IIS-ApplicationInit).State -ne 'Enabled') {
    throw 'Die IIS-Funktion "Anwendungsinitialisierung" fehlt: Enable-WindowsOptionalFeature -Online -FeatureName IIS-ApplicationInit'
}

# Die Datenbank außerhalb des Programms. Diese Datei gehört nicht zum Paket und bleibt bei einem Update liegen.
New-Item $Daten -ItemType Directory -Force | Out-Null
$eigene = Join-Path $Programm 'appsettings.Production.json'
if (-not (Test-Path $eigene)) {
    @{ Datenbank = (Join-Path $Daten 'sendhelp.db') } | ConvertTo-Json | Set-Content $eigene -Encoding utf8
}

if (-not (Test-Path "IIS:\AppPools\$Name")) { New-WebAppPool $Name | Out-Null }
$pool = "IIS:\AppPools\$Name"
Set-ItemProperty $pool managedRuntimeVersion ''                       # Kein .NET Framework, das Programm bringt seine Laufzeit mit.
Set-ItemProperty $pool startMode AlwaysRunning
Set-ItemProperty $pool processModel.idleTimeout ([TimeSpan]::Zero)
Set-ItemProperty $pool recycling.periodicRestart.time ([TimeSpan]::Zero)
Set-ItemProperty $pool processModel.loadUserProfile $true            # Für den Ordner der Sprachausgabe und temporäre Dateien.

# Nur der Pool und Administratoren: In der Datenbank stehen die Geheimnisse der Betreuer.
$konto = "IIS AppPool\$Name"
icacls $Daten /inheritance:r /grant:r "${konto}:(OI)(CI)M" 'BUILTIN\Administrators:(OI)(CI)F' 'NT AUTHORITY\SYSTEM:(OI)(CI)F' | Out-Null
# Auch das Programm ohne geerbte Rechte: Unter C:\ dürften sonst alle angemeldeten Benutzer Dateien ersetzen, die später
# als SYSTEM laufen (Sicherung) oder als Administrator (Verwaltungsbefehle). Der Pool liest und führt aus, mehr nicht.
icacls $Programm /inheritance:r /grant:r "${konto}:(OI)(CI)RX" 'BUILTIN\Administrators:(OI)(CI)F' 'NT AUTHORITY\SYSTEM:(OI)(CI)F' | Out-Null

if (-not (Test-Path "IIS:\Sites\$Name")) {
    New-Website -Name $Name -PhysicalPath $Programm -ApplicationPool $Name -HostHeader $Rechnername -Port 80 | Out-Null
} else {
    Set-ItemProperty "IIS:\Sites\$Name" physicalPath $Programm
    Set-ItemProperty "IIS:\Sites\$Name" applicationPool $Name
}
Set-ItemProperty "IIS:\Sites\$Name" applicationDefaults.preloadEnabled $true
if ($Fingerabdruck -and -not (Get-WebBinding -Name $Name -Protocol https)) {
    New-WebBinding -Name $Name -Protocol https -Port 443 -HostHeader $Rechnername -SslFlags 1
    (Get-WebBinding -Name $Name -Protocol https).AddSslCertificate($Fingerabdruck, 'My')
}

Restart-WebAppPool $Name
@"
Eingerichtet. Als Nächstes in einer Eingabeaufforderung als Administrator:

  cd "$Programm"
  sendhelp-server.exe betreuer-anlegen "Dein Name"

Sicherung als geplante Aufgabe, etwa jede Nacht (der Zielordner gehört auf ein verschlüsseltes Laufwerk):

  schtasks /Create /TN "SendHelp Sicherung" /SC DAILY /ST 02:30 /RU SYSTEM ^
    /TR "\"$Programm\sendhelp-server.exe\" sichern D:\Sicherung\SendHelp"
"@
