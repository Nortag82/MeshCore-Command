#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
$version = '4.7.2'
$archiveHash = '8553bc6c5c6032e8debf99c017e98f58fed7e07e7c25d04815dc3e8bbe3304c7'
$artifacts = Join-Path $PSScriptRoot 'artifacts'
$output = Join-Path $artifacts 'hamlib'
New-Item -ItemType Directory -Path $output -Force | Out-Null
$archive = Join-Path $artifacts "hamlib-w64-$version.zip"
if (!(Test-Path -LiteralPath $archive) -or (Get-FileHash -LiteralPath $archive).Hash -ne $archiveHash) {
    $download = "$archive.download"
    try {
        Invoke-WebRequest "https://github.com/Hamlib/Hamlib/releases/download/$version/hamlib-w64-$version.zip" -OutFile $download
        if ((Get-FileHash -LiteralPath $download).Hash -ne $archiveHash) { throw 'Hamlib archive digest mismatch.' }
        [IO.File]::Move($download, $archive, $true)
    } finally {
        if (Test-Path -LiteralPath $download) { Remove-Item -LiteralPath $download }
    }
}
$zip = [IO.Compression.ZipFile]::OpenRead($archive)
try {
    $files = @('bin/rigctl.exe', 'bin/libhamlib-4.dll', 'bin/libgcc_s_seh-1.dll', 'bin/libusb-1.0.dll',
        'bin/libwinpthread-1.dll', 'COPYING.txt', 'COPYING.LIB.txt', 'LICENSE.txt', 'AUTHORS.txt')
    foreach ($file in $files) {
        $entry = $zip.GetEntry("hamlib-w64-$version/$file")
        if (!$entry) { throw "Missing Hamlib package file $file" }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $output ([IO.Path]::GetFileName($file))), $true)
    }
} finally { $zip.Dispose() }
$models = & (Join-Path $output 'rigctl.exe') --list
if ($LASTEXITCODE -or !$models) { throw 'Hamlib radio catalog generation failed.' }
$serialModels = foreach ($row in $models) {
    if ($row -notmatch '^\s*(\d{4,})\s') { continue }
    $modelId = $Matches[1]
    $capabilities = & (Join-Path $output 'rigctl.exe') --model=$modelId --dump-caps 2>$null
    if ($LASTEXITCODE -eq 0 -and ($capabilities -match '^Port type:\s+RS-232\s*$')) { $row }
}
if (!$serialModels) { throw 'Hamlib did not report any serial radio models.' }
$serialModels | Set-Content -LiteralPath (Join-Path $output 'models.txt') -Encoding utf8
Write-Output "Hamlib $version staged for MeshCore Command."
