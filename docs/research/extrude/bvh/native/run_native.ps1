param([string]$Label, [string]$Yak, [string]$Only = '', [int]$Runs = 4, [string]$Script = 'bench.py')
$yakExe = 'C:\Program Files\Rhino 9\System\Yak.exe'
$pkg = "$env:APPDATA\McNeel\Rhinoceros\packages\9.0\Freppuccino"
if ($Yak) {
    & $yakExe uninstall freppuccino *> $null
    & $yakExe install $Yak *> $null
}
$rhp = Get-ChildItem $pkg -Recurse -Filter Freppuccino.rhp | Select-Object -First 1
$env:FREPPUCCINO_BENCH_LABEL = $Label
$env:FREPPUCCINO_BENCH_EXIT = '1'
$env:FREPPUCCINO_BENCH_ONLY = $Only
$env:FREPPUCCINO_BENCH_RUNS = "$Runs"
$script = Join-Path $PSScriptRoot $Script
$out = Join-Path $PSScriptRoot "results\$Label"
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force $out | Out-Null
"yak=$(Split-Path -Leaf $Yak) rhp=$($rhp.FullName) sha256=$((Get-FileHash $rhp.FullName).Hash)" | Set-Content "$out\package.txt"
$p = Start-Process -FilePath 'C:\Program Files\Rhino 9\System\Rhino.exe' -ArgumentList '/nosplash', "/runscript=`"_-RunPythonScript $script`"" -PassThru
$sampled = $false
$t = [Diagnostics.Stopwatch]::StartNew()
while (-not (Test-Path "$out\results.json") -and -not $p.HasExited) {
    Start-Sleep 5
    if (-not $sampled -and $t.Elapsed.TotalSeconds -gt 90) { nvidia-smi | Set-Content "$out\nvidia-smi.txt"; $sampled = $true }
}
Start-Sleep 5
if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }
"$Label done"
