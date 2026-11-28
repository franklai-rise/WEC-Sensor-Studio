param([string]$OutputPath)
$ErrorActionPreference = 'Stop'
if (-not $OutputPath) { $OutputPath = Join-Path (Split-Path $PSScriptRoot -Parent) 'WEC_Sensor_Studio_v1.2_Windows.zip' }
$exe = Join-Path $PSScriptRoot 'WEC_Sensor_Studio.exe'
if ((Get-Item -LiteralPath $exe).VersionInfo.FileVersion -ne '1.2.0.0') { throw 'Build version 1.2 before packaging.' }
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$files = [ordered]@{'WEC_Sensor_Studio.exe'=$exe; 'README.md'=(Join-Path $PSScriptRoot 'README.md')}
if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'workbench-preview.png')) { $files['workbench-preview.png'] = Join-Path $PSScriptRoot 'workbench-preview.png' }
foreach ($f in (Get-ChildItem -File -LiteralPath $PSScriptRoot | Where-Object { $_.Name -match '\.(cs|manifest|ico)$' -or $_.Name -eq 'build.ps1' })) { $files[('source/'+$f.Name)]=$f.FullName }
foreach ($f in (Get-ChildItem -File -LiteralPath (Join-Path $PSScriptRoot 'tests') | Where-Object { $_.Extension -in '.cs','.py' })) { $files[('source/tests/'+$f.Name)]=$f.FullName }
$stream = [IO.File]::Open($OutputPath,[IO.FileMode]::CreateNew)
try {
    $zip = [IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Create,$true)
    try { foreach ($name in $files.Keys) { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$files[$name],$name,[IO.Compression.CompressionLevel]::Optimal) } }
    finally { $zip.Dispose() }
} finally { $stream.Dispose() }
# Check every archived member against the source bytes, including the executable and test harness.
$zip=[IO.Compression.ZipFile]::OpenRead($OutputPath)
try {
    if ($zip.Entries.Count -ne $files.Count) { throw 'Unexpected number of package members.' }
    foreach ($entry in $zip.Entries) {
        $h=[Security.Cryptography.SHA256]::Create();$inside=$entry.Open();$original=[IO.File]::OpenRead($files[$entry.FullName]);
        try { if ([Convert]::ToBase64String($h.ComputeHash($inside)) -ne [Convert]::ToBase64String($h.ComputeHash($original))) { throw ('Archive member mismatch: '+$entry.FullName) } }
        finally { $inside.Dispose();$original.Dispose();$h.Dispose() }
    }
} finally { $zip.Dispose() }
Get-Item -LiteralPath $OutputPath | Select-Object Name,Length
Get-FileHash -Algorithm SHA256 -LiteralPath $OutputPath | Select-Object Algorithm,Hash | Format-List
