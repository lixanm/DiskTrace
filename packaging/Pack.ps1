[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = ([xml](Get-Content -LiteralPath "$root/Directory.Build.props" -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid version: $version" }
$commit = git -C $root rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[a-f0-9]{40}$') { throw 'A Git checkout is required.' }
$payload = "$root/release/DiskTrace-$version-win-x64"
$installer = "DiskTrace-$version-x64.msi"
$package = "$root/release/DiskTrace.$version.nupkg"
if ((Get-Item "$payload/DiskTrace.exe").VersionInfo.FileVersion -ne "$version.0") {
    throw 'Rebuild the release before packing.'
}
$hashes = @(Get-Content -LiteralPath "$payload/SHA256.txt")
if ($hashes.Count -ne 2) { throw 'Expected two SHA-256 checksums.' }
foreach ($name in 'DiskTrace.exe', $installer) {
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath "$payload/$name").Hash
    if ($hashes -notcontains "$hash  $name") { throw "Invalid checksum: $name" }
}

$null = New-Item -ItemType Directory -Path "$root/work/nuget" -Force
Copy-Item -LiteralPath "$payload/使用说明.txt" -Destination "$root/work/nuget/README.md" -Force
& dotnet pack "$PSScriptRoot/DiskTrace.nuspec" "--property:version=$version" "--property:commit=$commit" -o "$root/release"
if ($LASTEXITCODE -ne 0) { throw 'NuGet packing failed.' }

# Check the entire archive, including files that NuGet adds automatically.
$files = @{
    'tools/DiskTrace.exe' = 'DiskTrace.exe'
    "tools/$installer" = $installer
    'tools/NOTICE.txt' = 'NOTICE.txt'
    'tools/SHA256.txt' = 'SHA256.txt'
    'README.md' = '使用说明.txt'
}
$archive = [IO.Compression.ZipFile]::OpenRead($package)
try {
    foreach ($entry in $archive.Entries) {
        $path = $entry.FullName
        if ($path -cmatch '^(_rels/\.rels|DiskTrace\.nuspec|\[Content_Types\]\.xml|package/services/metadata/core-properties/(nuget|[0-9a-f]{32})\.psmdcp)$') {
            continue
        }
        if (!$files.ContainsKey($path)) { throw "Unexpected package entry: $path" }
        $source = Get-FileHash -LiteralPath "$payload/$($files[$path])" -Algorithm SHA256
        $stream = $entry.Open()
        try { $packed = Get-FileHash -InputStream $stream -Algorithm SHA256 }
        finally { $stream.Dispose() }
        if ($source.Hash -ne $packed.Hash) { throw "Content mismatch: $path" }
        Write-Host "Verified $path  $($packed.Hash)"
        $files.Remove($path)
    }
    if ($files.Count) { throw "Missing files: $($files.Keys -join ', ')" }
    $reader = [IO.StreamReader]::new($archive.GetEntry('DiskTrace.nuspec').Open())
    try { $meta = ([xml]$reader.ReadToEnd()).package.metadata }
    finally { $reader.Dispose() }
    if ($meta.id -cne 'DiskTrace' -or $meta.version -ne $version -or
        $meta.repository.url -ne 'https://github.com/lixanm/DiskTrace' -or $meta.repository.commit -ne $commit) {
        throw 'Package metadata mismatch.'
    }
}
finally { $archive.Dispose() }
Write-Host "DiskTrace $version SHA256: $((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash)"
