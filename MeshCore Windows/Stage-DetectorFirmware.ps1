#Requires -Version 7.0
param(
    [Parameter(Mandatory)] [string] $BaseFirmware,
    [Parameter(Mandatory)] [string] $PlatformIoBuild,
    [Parameter(Mandatory)] [string] $BootApp0,
    [Parameter(Mandatory)] [string] $Destination
)
$ErrorActionPreference = 'Stop'
$basePath = (Resolve-Path -LiteralPath $BaseFirmware).Path
$buildPath = (Resolve-Path -LiteralPath $PlatformIoBuild).Path
$output = [IO.Path]::GetFullPath($Destination)
if ((Test-Path -LiteralPath $output) -or $output.StartsWith($basePath.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)) {
    throw 'Choose a new staging directory outside the base firmware directory.'
}
$manifest = Get-Content -LiteralPath (Join-Path $basePath 'manifest.json') -Raw | ConvertFrom-Json -AsHashtable
$images = [ordered]@{
    'v3-detector' = [ordered]@{
        'bootloader.bin' = Join-Path $buildPath 'meshcommand_v3_detector/bootloader.bin'
        'partitions.bin' = Join-Path $buildPath 'meshcommand_v3_detector/partitions.bin'
        'boot_app0.bin' = (Resolve-Path -LiteralPath $BootApp0).Path
        'firmware.bin' = Join-Path $buildPath 'meshcommand_v3_detector/firmware.bin'
    }
    't114-detector' = [ordered]@{
        'firmware.uf2' = Join-Path $buildPath 'meshcommand_t114_detector/firmware.uf2'
    }
}
foreach ($group in $images.Values) {
    foreach ($file in $group.Values) {
        if ((Get-Item -LiteralPath $file).Length -le 0) { throw "Firmware artifact is empty: $file" }
    }
}
Copy-Item -LiteralPath $basePath -Destination $output -Recurse
foreach ($target in $images.Keys) {
    $folder = Join-Path $output $target
    [void][IO.Directory]::CreateDirectory($folder)
    $manifest[$target] = [ordered]@{}
    foreach ($part in $images[$target].Keys) {
        $path = Join-Path $folder $part
        Copy-Item -LiteralPath $images[$target][$part] -Destination $path
        $manifest[$target][$part] = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
    }
}
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $output 'manifest.json') -Encoding utf8
Write-Output $output
