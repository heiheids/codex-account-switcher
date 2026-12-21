param([ValidateSet('build','test')][string]$Task = 'build', [string]$DotNet = 'dotnet')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'build'
$sdk = & $DotNet --list-sdks | Select-Object -Last 1
if ($sdk -notmatch '^([\d.\w-]+) \[(.+)\]') { throw 'Install a .NET SDK with Roslyn (8 or newer recommended).' }
$compiler = Join-Path $Matches[2] "$($Matches[1])\Roslyn\bincore\csc.dll"
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$refs = 'mscorlib','System','System.Core','System.Drawing','System.Windows.Forms','System.Web.Extensions','System.Security','System.Net.Http' |
    ForEach-Object { "/r:$fx\$_.dll" }
$sources = 'Program','Quota','Api','ApiConfig','OutputRelay','RequestHealth','History','HistoryDialog','Help' | ForEach-Object { "$root\src\$_.cs" }
$options = '/nologo','/langversion:latest','/noconfig','/nostdlib+','/platform:x64','/optimize+',
    "/win32icon:$root\src\app.ico", "/win32manifest:$root\src\app.manifest",
    "/resource:$root\src\app.ico,CodexAccountSwitcher.app.ico", "/resource:$root\THIRD-PARTY-NOTICES.md,ThirdPartyNotices"
New-Item -ItemType Directory -Force -Path $out | Out-Null
if ($Task -eq 'build') {
    & $DotNet $compiler @options /target:winexe "/out:$out\CodexAccountSwitcher.exe" @refs @sources
    exit $LASTEXITCODE
}
# Keep tests and all synthetic data separate from the portable account store.
$testDir = Join-Path $out ('fixture-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testDir | Out-Null
try {
    & $DotNet $compiler @options /target:exe /main:QuotaTests "/out:$testDir\QuotaTests.exe" @refs @sources "$root\tests\QuotaTests.cs"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & "$testDir\QuotaTests.exe"
    exit $LASTEXITCODE
} finally {
    $resolved = (Resolve-Path -LiteralPath $testDir).Path
    if ($resolved -eq $testDir -and (Split-Path $resolved -Parent) -eq $out -and (Split-Path $resolved -Leaf) -match '^fixture-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
