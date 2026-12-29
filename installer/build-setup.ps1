# Builds Setup.exe from a finished build of the app, with the compiler that ships with Windows.
#   build-setup.ps1 -App <folder of build.ps1> -Out <folder> [-Design A] [-Publisher 'Contoso']
param([Parameter(Mandatory)][string]$App, [Parameter(Mandatory)][string]$Out, [string]$Design, [string]$Publisher = '', [switch]$Test)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot; $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
New-Item -ItemType Directory -Force $Out | Out-Null; $Out = (Resolve-Path -LiteralPath $Out).ProviderPath
$work = Join-Path $Out 'parts'; if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }; New-Item -ItemType Directory $work | Out-Null
$designs = @(Get-ChildItem -LiteralPath "$here\designs" -Filter '*.cs' | Where-Object { -not $Design -or $_.BaseName -eq $Design })
if ($designs.Count -ne 1) { throw "One design is needed, found $($designs.Count). Use -Design." }
$art = $designs[0].FullName

# The parts that go into the setup.
$code = [IO.File]::ReadAllText("$here\App.cs"); $version = [regex]::Match($code, 'Version = "([\d.]+)"').Groups[1].Value
$real = (Get-Item -LiteralPath "$App\M365Offboarder.exe").VersionInfo.FileVersion
if ($real -ne "$version.0") { throw "App.cs says version $version, the app is $real." }
if ($Publisher -match '["\\\r\n]') { throw 'The publisher name has a character that is not allowed.' }
[IO.File]::WriteAllText("$work\App.cs", $code.Replace('Publisher = ""', "Publisher = `"$Publisher`""))
Copy-Item -LiteralPath "$App\M365Offboarder.exe", "$App\README.txt", "$App\FIRST-REAL-TEST.txt" -Destination $work
$terms = [IO.File]::ReadAllText("$here\TERMS.txt").Replace("`r`n", "`n").Replace("`n", "`r`n")
if ($Publisher) { $terms = $terms.Replace('and the publisher of M365 Offboarder (the', "and $Publisher, the publisher of M365 Offboarder (the"); if (-not $terms.Contains("and $Publisher, the publisher")) { throw 'The agreement has no place for the publisher.' } }
[IO.File]::WriteAllText("$work\LICENSE.txt", $terms)
$manifest = [IO.File]::ReadAllText("$here\setup.manifest"); if ($Test) { $manifest = $manifest.Replace('requireAdministrator', 'asInvoker') }
[IO.File]::WriteAllText("$work\setup.manifest", $manifest)

function Invoke-Csc([string]$Exe, [string[]]$More) {
    $say = & $csc /nologo /optimize+ /warn:3 /warnaserror+ /platform:anycpu "/out:$Exe" '/r:System.dll,System.Core.dll,System.Drawing.dll,System.Windows.Forms.dll' @More
    if ($LASTEXITCODE) { $say | Out-Host; throw "Building $(Split-Path $Exe -Leaf) failed." }
}
Invoke-Csc "$work\makeicon.exe" @("$work\App.cs", "$here\Look.cs", "$here\IconFile.cs", $art)
& "$work\makeicon.exe" "$work\setup.ico" | Out-Null; if ($LASTEXITCODE) { throw 'Writing the icon failed.' }
$both = @('/target:winexe', "/win32icon:$work\setup.ico", "/win32manifest:$work\setup.manifest", "$work\App.cs", "$here\Look.cs", "$here\Wizard.cs", "$here\Work.cs", "$here\Boot.cs", $art)
if ($Test) { $both += '/define:TEST', "$here\..\tests\installer\Sandbox.cs" }
Invoke-Csc "$work\Uninstall.exe" ($both + "$here\Uninstall.cs")
$payload = 'M365Offboarder.exe', 'README.txt', 'FIRST-REAL-TEST.txt', 'LICENSE.txt', 'Uninstall.exe' | ForEach-Object { "/resource:$work\$_,$_" }
Invoke-Csc "$Out\Setup.exe" ($both + "$here\Setup.cs" + $payload)
"SETUP OK  {0}  {1:N0} KB" -f "$Out\Setup.exe", ((Get-Item -LiteralPath "$Out\Setup.exe").Length / 1KB)
