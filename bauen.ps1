#requires -Version 7
<#
.SYNOPSIS
    Baut sendhelp-server-<Version>-linux-x64.tar.gz nach ausgabe, mit -Windows stattdessen
    sendhelp-server-<Version>-win-x64.zip für IIS. Benötigt nur das .NET 10 SDK.
.PARAMETER Version
    Sonst gilt die Version aus dem Projekt.
.PARAMETER Ausgabe
    Zielordner.
.PARAMETER Windows
    Baut das Paket für Windows mit IIS.
#>
param(
    [string]$Version,
    [switch]$Windows,
    [string]$Ausgabe = (Join-Path $PSScriptRoot 'ausgabe')
)

$ErrorActionPreference = 'Stop'
$projekt = Join-Path $PSScriptRoot 'src\SendHelp.Server\SendHelp.Server.csproj'
if (-not $Version) { $Version = ([xml](Get-Content $projekt -Raw)).SelectSingleNode('//Version').InnerText }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Ungültige Version '$Version'. Erwartet wird die Form 1.0.0." }

$ausgabe = (New-Item $Ausgabe -ItemType Directory -Force).FullName
$bau = Join-Path ([IO.Path]::GetTempPath()) "sendhelp-bau-$([guid]::NewGuid().ToString('n'))"
try {
    if ($Windows) {
        dotnet publish $projekt -c Release -r win-x64 --self-contained true `
            "-p:Version=$Version" -o "$bau\programm" --nologo -v quiet
        if ($LASTEXITCODE -ne 0) { throw 'Der Dienst ließ sich nicht bauen.' }
        New-Item "$bau\betrieb" -ItemType Directory | Out-Null
        Copy-Item (Join-Path $PSScriptRoot 'betrieb\windows\*') "$bau\betrieb"
        Copy-Item (Join-Path $PSScriptRoot 'LICENSE'), (Join-Path $PSScriptRoot 'README.md') $bau
        $paket = Join-Path $ausgabe "sendhelp-server-$Version-win-x64.zip"
        if (Test-Path $paket) { Remove-Item $paket }
        [IO.Compression.ZipFile]::CreateFromDirectory($bau, $paket)
        Get-Item $paket | Select-Object FullName, Length
        return
    }
    dotnet publish $projekt -c Release -r linux-x64 --self-contained true `
        "-p:Version=$Version" -o "$bau\programm" --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'Der Dienst ließ sich nicht bauen.' }

    # Windows kennt keine Linux-Rechte. Deshalb stehen sie hier ausdrücklich, sonst wäre nach dem Auspacken nichts ausführbar.
    $name = "sendhelp-server-$Version-linux-x64"
    $paket = Join-Path $ausgabe "$name.tar.gz"
    $ausfuehrbar = 'programm/sendhelp-server', 'programm/createdump', 'betrieb/verwalten', 'betrieb/sendhelp-tresor'
    $dateien = @(
        Get-ChildItem "$bau\programm" -File -Recurse | ForEach-Object { , ($_.FullName, "programm/$([IO.Path]::GetRelativePath("$bau\programm", $_.FullName).Replace('\', '/'))") }
        Get-ChildItem (Join-Path $PSScriptRoot 'betrieb') -File | ForEach-Object { , ($_.FullName, "betrieb/$($_.Name)") }
        , ((Join-Path $PSScriptRoot 'LICENSE'), 'LICENSE')
        , ((Join-Path $PSScriptRoot 'README.md'), 'README.md')
    )
    $strom = [IO.Compression.GZipStream]::new([IO.File]::Create($paket), [IO.Compression.CompressionLevel]::Optimal)
    try {
        $tar = [Formats.Tar.TarWriter]::new($strom)
        foreach ($d in $dateien) {
            $eintrag = [Formats.Tar.PaxTarEntry]::new([Formats.Tar.TarEntryType]::RegularFile, "$name/$($d[1])")
            $eintrag.Mode = [IO.UnixFileMode][Convert]::ToInt32($(if ($d[1] -in $ausfuehrbar) { '755' } else { '644' }), 8)
            $eintrag.ModificationTime = (Get-Item $d[0]).LastWriteTimeUtc
            $inhalt = [IO.File]::OpenRead($d[0])
            try { $eintrag.DataStream = $inhalt; $tar.WriteEntry($eintrag) } finally { $inhalt.Dispose() }
        }
        $tar.Dispose()
    } finally { $strom.Dispose() }
} finally {
    if (Test-Path $bau) { Remove-Item $bau -Recurse -Force }
}
Get-Item $paket | Select-Object FullName, Length
