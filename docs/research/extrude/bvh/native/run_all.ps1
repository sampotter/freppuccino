param([string]$YakDir)
$runs = @(
    @('v030_1', 'freppuccino-0.3.0-rh9_0-any.yak'),
    @('cand', 'freppuccino-0.3.1-bvh.1-rh9_0-any.yak'),
    @('notree', 'freppuccino-0.3.1-notree.1-rh9_0-any.yak'),
    @('noprecise', 'freppuccino-0.3.1-noprecise.1-rh9_0-any.yak'),
    @('neither', 'freppuccino-0.3.1-neither.1-rh9_0-any.yak'),
    @('v030_2', 'freppuccino-0.3.0-rh9_0-any.yak')
)
foreach ($r in $runs) { & (Join-Path $PSScriptRoot 'run_native.ps1') -Label $r[0] -Yak (Join-Path $YakDir $r[1]) }
