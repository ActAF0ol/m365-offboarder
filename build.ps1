# Builds M365Offboarder.exe from this tree with the compiler that ships with Windows. No SDK needed.
param([string]$Out = (Join-Path $PSScriptRoot 'dist'))
$ErrorActionPreference = 'Stop'
$msbuild = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe'
$proj = Join-Path $PSScriptRoot 'src\M365Offboarder.csproj'
$obj = Join-Path $PSScriptRoot 'src\obj'
if (Test-Path -LiteralPath $obj) { Remove-Item -LiteralPath $obj -Recurse -Force }
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$outArg = $Out.TrimEnd('\') + '\\'
& $msbuild $proj /nologo /v:m /nr:false "/p:OutDir=$outArg" | Where-Object { $_ -notmatch 'MSB3644|MSB3270' }
$code = $LASTEXITCODE
if (Test-Path -LiteralPath $obj) { Remove-Item -LiteralPath $obj -Recurse -Force -ErrorAction SilentlyContinue }
if ($code -ne 0) { Write-Host "BUILD FAILED ($code)"; exit $code }
# Client files next to the exe are imported on the first start.
$clients = Join-Path $PSScriptRoot 'Clients'
if (Test-Path -LiteralPath $clients) {
    New-Item -ItemType Directory -Force -Path (Join-Path $Out 'Clients') | Out-Null
    Get-ChildItem -LiteralPath $clients -Filter '*.json' | Copy-Item -Destination (Join-Path $Out 'Clients') -Force
}
foreach ($guide in 'README.txt', 'FIRST-REAL-TEST.txt') {
    $file = Join-Path $PSScriptRoot $guide
    if (Test-Path -LiteralPath $file) { Copy-Item -LiteralPath $file -Destination $Out -Force }
}
Write-Host ("BUILD OK  {0}  {1:N0} KB" -f (Join-Path $Out 'M365Offboarder.exe'), ((Get-Item -LiteralPath (Join-Path $Out 'M365Offboarder.exe')).Length / 1KB))
