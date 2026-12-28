[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$version = ([xml](Get-Content -Raw -LiteralPath (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
$dir = Join-Path $root "release\DiskTrace-$version-win-x64"
$msi = Join-Path $dir "DiskTrace-$version-x64.msi"
$work = Join-Path $root 'work'
$target = Join-Path $work ("unpack-" + [guid]::NewGuid().ToString('N'))
if (!(Test-Path -LiteralPath $msi -PathType Leaf)) { throw 'MSI not found' }
$exe = (Get-Item -LiteralPath (Join-Path $dir 'DiskTrace.exe')).VersionInfo
$manifest = [xml](Get-Content -Raw -LiteralPath (Join-Path $root 'src\DiskTrace\app.manifest'))
$manual = Get-Content -LiteralPath (Join-Path $dir '使用说明.txt') -First 1 -Encoding UTF8
if ($exe.FileVersion -ne "$version.0" -or ($exe.ProductVersion -split '\+')[0] -ne $version -or
    $manifest.assembly.assemblyIdentity.version -ne "$version.0" -or !$manual.Contains("DiskTrace $version ")) {
    throw "Version mismatch between build properties, executable, manifest or user guide. Expected $version"
}
Write-Output "Version $version verified in the application, manifest and user guide."
$null = New-Item -Path $target -ItemType Directory
try {
    $zipDir = Join-Path $target 'Zip'
    $msiDir = Join-Path $target 'Image'
    Expand-Archive -LiteralPath "$dir.zip" -DestinationPath $zipDir
    $log = Join-Path $target 'extract.log'
    # An administrative image only. This does not register the product or run a normal installation.
    $arguments = '/a "' + $msi + '" /qn /norestart TARGETDIR="' + $msiDir + '" /L*v "' + $log + '"'
    $process = Start-Process -FilePath 'msiexec.exe' -ArgumentList $arguments -PassThru -Wait -WindowStyle Hidden
    if ($process.ExitCode -ne 0) {
        if (Test-Path -LiteralPath $log) { Select-String -LiteralPath $log -Pattern 'Return value 3|error [0-9]+|错误 [0-9]+' -Context 2,1 }
        throw "MSI administrative extraction failed. Code $($process.ExitCode)"
    }
    foreach ($name in 'DiskTrace.exe','NOTICE.txt','使用说明.txt') {
        $original = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $dir $name)).Hash
        $zipped = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $zipDir $name)).Hash
        $payload = @(Get-ChildItem -LiteralPath $msiDir -Recurse -File | Where-Object { $_.Name -eq $name })
        if ($payload.Length -ne 1) { throw "Unexpected number of MSI files named $name" }
        $packed = (Get-FileHash -Algorithm SHA256 -LiteralPath $payload[0].FullName).Hash
        if ($original -ne $zipped -or $original -ne $packed) { throw "Package mismatch for $name" }
        Write-Output "ZIP / MSI / portable match  $name  $original"
    }
    foreach ($line in Get-Content -LiteralPath (Join-Path $dir 'SHA256.txt')) {
        $split = $line -split '  ',2
        $hash = Get-FileHash -LiteralPath (Join-Path $dir $split[1]) -Algorithm SHA256
        if ($hash.Hash -ne $split[0]) { throw 'Release checksum mismatch' }
    }
    Write-Output "DiskTrace $version package verification passed."
}
finally {
    $final = (Resolve-Path -LiteralPath $target).ProviderPath
    if ([IO.Path]::GetDirectoryName($final) -eq $work -and [IO.Path]::GetFileName($final) -match '^unpack-[a-fA-F0-9]{32}$' -and
        !((Get-Item -LiteralPath $final).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $final -Recurse -Force
    }
}
