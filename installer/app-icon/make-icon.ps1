# Draws the icon of the app again: make-icon.ps1, then build.ps1
$ErrorActionPreference = 'Stop'
$ico = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\src\Assets\app.ico')); $exe = Join-Path $env:TEMP ('make-icon-' + [guid]::NewGuid().ToString('N') + '.exe')
try {
    $say = & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo "/out:$exe" /r:System.dll,System.Core.dll,System.Drawing.dll "$PSScriptRoot\AppIcon.cs" "$PSScriptRoot\PackedBox.cs"
    if ($LASTEXITCODE) { $say; throw 'Building failed.' }
    & $exe $ico; if ($LASTEXITCODE) { throw 'Drawing failed.' }
    "ICON OK  $ico  $((Get-Item -LiteralPath $ico).Length) bytes"
} finally { Remove-Item -LiteralPath $exe -ErrorAction SilentlyContinue }
