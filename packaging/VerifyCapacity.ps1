[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$assembly = Join-Path $root 'tests\DiskTrace.Tests\bin\Release\net10.0-windows\DiskTrace.Tests.dll'
if (!(Test-Path -LiteralPath $assembly -PathType Leaf)) { throw 'Build the tests first with build.ps1 -TestOnly' }
$env:DOTNET_CLI_HOME = Join-Path $root 'work\dotnet'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
# No filesystem crawl. Report only the drive letter and numeric sizes, never volume labels or serials.
$measured = & dotnet $assembly --capacity-json
if ($LASTEXITCODE -ne 0) { throw 'DiskTrace capacity query failed' }
$rows = @($measured | ConvertFrom-Json)
if (!$rows.Count) { throw 'No supported NTFS volume available' }
Write-Output ("UTC " + [DateTime]::UtcNow.ToString("yyyy-MM-dd HH:mm:ss") + ' | sizes in bytes')
foreach ($item in $rows) {
    $letter = [char]$item.Drive
    $v = Get-Volume -DriveLetter $letter
    if ($null -eq $item.Total -or $null -eq $item.Free -or $null -eq $item.Used -or
        $item.Free -lt 0 -or $item.Used -lt 0 -or $item.Total -le 0 -or
        ($item.Used + $item.Free) -ne $item.Total -or $v.Size -ne $item.Total) {
        throw "Capacity mismatch on volume $letter"
    }
    Write-Output ("Volume {0} PASS   DiskTrace={1}   Get-Volume={2}" -f $letter,$item.Total,$v.Size)
    Write-Output ("Sample PASS     used={0}   free={1}   sum={2}" -f $item.Used,$item.Free,($item.Used + $item.Free))
    Write-Output ("Later Windows free-space sample={0} (subject to concurrent writes)" -f $v.SizeRemaining)
    if ($null -eq $item.Layout) {
        Write-Output 'SKIP no verified single extent from DiskTrace'
        continue
    }
    $parts = @(Get-Partition -DriveLetter $letter)
    if ($parts.Count -ne 1 -or $parts[0].DiskNumber -ne $item.Layout.Number -or
        $parts[0].Size -ne $item.Layout.ExtentBytes) {
        throw "Partition mismatch on volume $letter"
    }
    Write-Output ("Extent PASS     DiskTrace={0}   Get-Partition={1}" -f $item.Layout.ExtentBytes,$parts[0].Size)
    if ($null -eq $item.Layout.DiskBytes) {
        Write-Output 'SKIP disk size unavailable, only volume capacity should be displayed'
        continue
    }
    $d = Get-Disk -Number $parts[0].DiskNumber
    if ($d.Size -ne $item.Layout.DiskBytes) { throw "Physical disk mismatch on volume $letter" }
    Write-Output ("Disk {0} PASS     DiskTrace={1}   Get-Disk={2}" -f $d.Number,$item.Layout.DiskBytes,$d.Size)
}
