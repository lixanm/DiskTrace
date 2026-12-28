[CmdletBinding()]
param(
    [switch]$WithoutMsi,
    [switch]$SkipNtfs,
    [switch]$RunBenchmarks,
    [switch]$TestOnly
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
Set-Location -LiteralPath $root
$env:DOTNET_CLI_HOME = Join-Path $root 'work\dotnet'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$version = ([xml](Get-Content -Raw -LiteralPath 'Directory.Build.props')).Project.PropertyGroup.Version
$release = Join-Path $root "release\DiskTrace-$version-win-x64"
$reports = Join-Path $root 'work\reports'
$stage = Join-Path $root 'work\stage'
$wix = Join-Path $root 'work\tools\wix\wix.exe'
$common = @('-c','Release','--disable-build-servers','-m:1','-p:TargetPlatformMoniker=Windows%2CVersion%3D7.0')
$null = New-Item -Path $reports -ItemType Directory -Force
function Confirm-DiskTraceStep([string]$description) {
    if ($LASTEXITCODE -ne 0) { throw "$description failed with exit code $LASTEXITCODE" }
}
function Invoke-DiskTraceTest([string]$reportName, [string]$assembly, [string[]]$flags = @()) {
    & dotnet $assembly @flags | Tee-Object -FilePath (Join-Path $reports "$reportName.txt")
    Confirm-DiskTraceStep $reportName
}
& dotnet build DiskTrace.slnx @common
Confirm-DiskTraceStep 'Build'
$engine = 'tests\DiskTrace.Tests\bin\Release\net10.0-windows\DiskTrace.Tests.dll'
$ui = 'tests\DiskTrace.UiTests\bin\Release\net10.0-windows\win-x64\DiskTrace.UiTests.dll'
if ($SkipNtfs) { Invoke-DiskTraceTest 'fixtures' $engine @('--fixtures') }
else { Invoke-DiskTraceTest 'core' $engine }
Invoke-DiskTraceTest 'ui' $ui
if ($RunBenchmarks) {
    Invoke-DiskTraceTest 'synthetic' $engine @('--benchmark')
    if (!$SkipNtfs) { Invoke-DiskTraceTest 'ntfs' $engine @('--native-benchmark') }
}
if ($TestOnly) { return }
$null = New-Item -Path $release -ItemType Directory -Force
& dotnet publish src\DiskTrace\DiskTrace.csproj @common -r win-x64 --self-contained true '-p:PublishSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:EnableCompressionInSingleFile=true' '-p:DebugType=None' '-p:DebugSymbols=false' -o $stage
Confirm-DiskTraceStep 'Self-contained publish'
$assets = Get-Content -LiteralPath 'src\DiskTrace\obj\project.assets.json' -Raw | ConvertFrom-Json
$packages = $assets.packageFolders.PSObject.Properties.Name | Select-Object -First 1
function Find-DiskTraceRuntime([string]$name) {
    $path = Join-Path $packages $name
    return (Get-ChildItem -LiteralPath $path -Directory | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1).FullName
}
$core = Find-DiskTraceRuntime 'microsoft.netcore.app.runtime.win-x64'
$desktop = Find-DiskTraceRuntime 'microsoft.windowsdesktop.app.runtime.win-x64'
$licenses = @((Join-Path $core 'LICENSE.TXT'), (Join-Path $desktop 'LICENSE'), (Join-Path $core 'THIRD-PARTY-NOTICES.TXT'))
Get-Content -LiteralPath $licenses -Encoding UTF8 | Set-Content -LiteralPath (Join-Path $stage 'NOTICE.txt') -Encoding UTF8
Copy-Item -LiteralPath 'packaging\使用说明.txt' -Destination $stage -Force
foreach ($file in 'DiskTrace.exe','NOTICE.txt','使用说明.txt') {
    Copy-Item -LiteralPath (Join-Path $stage $file) -Destination $release -Force
}
if (!$WithoutMsi) {
    if (!(Test-Path -LiteralPath $wix)) {
        & dotnet tool install wix --version 4.0.6 --tool-path work\tools\wix --source https://api.nuget.org/v3/index.json
        Confirm-DiskTraceStep 'WiX tool restore'
    }
    & $wix build packaging\DiskTrace.wxs -arch x64 -d "Version=$version" -d "Payload=$stage" -intermediateFolder work\wixobj -pdbtype none -o (Join-Path $release "DiskTrace-$version-x64.msi")
    Confirm-DiskTraceStep 'Windows Installer build'
}
$portable = Join-Path $root "release\DiskTrace-$version-win-x64.zip"
$files = @('DiskTrace.exe','NOTICE.txt','使用说明.txt') | ForEach-Object { Join-Path $release $_ }
Compress-Archive -LiteralPath $files -DestinationPath $portable -CompressionLevel NoCompression -Force
$hashes = Get-ChildItem -LiteralPath $release -File | Where-Object { $_.Extension -in '.exe','.msi' } | Get-FileHash -Algorithm SHA256
$hashes | ForEach-Object { $_.Hash + '  ' + [IO.Path]::GetFileName($_.Path) } | Set-Content -LiteralPath (Join-Path $release 'SHA256.txt') -Encoding Ascii
Write-Host "Release: $release"
