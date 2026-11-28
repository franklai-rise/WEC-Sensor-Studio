param([switch]$Test, [string]$OutputPath)
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET'
$compiler = Join-Path $framework 'Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { $compiler = Join-Path $framework 'Framework\v4.0.30319\csc.exe' }
$chartsDir = Join-Path $framework 'assembly\GAC_MSIL\System.Windows.Forms.DataVisualization'
$chart = Get-ChildItem -LiteralPath $chartsDir -Filter System.Windows.Forms.DataVisualization.dll -Recurse | Select-Object -First 1
if (-not $chart) { throw 'Install .NET Framework 4.8 with Windows Forms first.' }
$inputs = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | ForEach-Object FullName)
$flags = @('/target:winexe', "/win32manifest:$(Join-Path $PSScriptRoot 'app.manifest')", "/win32icon:$(Join-Path $PSScriptRoot 'workbench.ico')")
if ($Test) {
    $inputs += @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'tests') -Filter '*.cs' -File | ForEach-Object FullName)
    $flags = @('/target:exe', '/main:WecStudio.BenchTests')
    if (-not $OutputPath) { $OutputPath = Join-Path ([IO.Path]::GetTempPath()) ('WecStudio-tests-' + [guid]::NewGuid().ToString('N') + '.exe') }
} elseif (-not $OutputPath) { $OutputPath = Join-Path $PSScriptRoot 'WEC_Sensor_Studio.exe' }
& $compiler /nologo /codepage:65001 /platform:anycpu /optimize+ @flags "/out:$OutputPath" /r:System.dll /r:System.Core.dll /r:System.Xml.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll "/r:$($chart.FullName)" @inputs
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }
if ($Test) { & $OutputPath; if ($LASTEXITCODE -ne 0) { throw 'Self-test failed.' } }
else { Get-Item -LiteralPath $OutputPath | Select-Object Name,Length }
