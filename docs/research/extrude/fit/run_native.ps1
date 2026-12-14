param([string]$Label, [string]$Yak, [string]$Script = 'native_check.py')
$yakExe = 'C:\Program Files\Rhino 9\System\Yak.exe'
$pkg = "$env:APPDATA\McNeel\Rhinoceros\packages\9.0\Freppuccino"
if (Get-Process Rhino -ErrorAction SilentlyContinue) { throw 'Rhino is running' }
if ($Yak) {
    & $yakExe uninstall freppuccino *> $null
    & $yakExe install $Yak *> $null
}
$rhp = Get-ChildItem $pkg -Recurse -Filter Freppuccino.rhp | Select-Object -First 1
$env:FREPPUCCINO_FIT_LABEL = $Label
$env:FREPPUCCINO_FIT_EXIT = '1'
$script = Join-Path $PSScriptRoot $Script
$out = Join-Path $PSScriptRoot "native\$Label"
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force $out | Out-Null
"yak=$(Split-Path -Leaf $Yak) rhp=$($rhp.FullName) sha256=$((Get-FileHash $rhp.FullName).Hash)" | Set-Content "$out\package.txt"
$p = Start-Process -FilePath 'C:\Program Files\Rhino 9\System\Rhino.exe' -ArgumentList '/nosplash', "/runscript=`"_-RunPythonScript $script`"" -PassThru
while (-not (Test-Path "$out\results.json") -and -not $p.HasExited) { Start-Sleep 5 }
Start-Sleep 5
if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }
"$Label done"
