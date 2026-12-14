#!/bin/bash
cd "$(dirname "$0")"
powershell -NoProfile -Command "Get-CimInstance Win32_Process -Filter \"Name='chrome.exe'\" | Where-Object { \$_.CommandLine -like '*fable-chrome-prof*' } | ForEach-Object { Stop-Process -Id \$_.ProcessId -Force -ErrorAction SilentlyContinue }" > /dev/null 2>&1
(node server.mjs "$1" $(( $3 * 1000 )) > "server_$1.log" 2>&1 &)
sleep 1
UD="$(cygpath -w "$TEMP")\fable-chrome-prof"
"/c/Program Files/Google/Chrome/Application/chrome.exe" --headless=new --user-data-dir="$UD" --no-first-run --enable-gpu --ignore-gpu-blocklist --use-angle=d3d11 --disable-gpu-vsync --disable-frame-rate-limit --disable-background-timer-throttling "http://127.0.0.1:8791/bench.html?$2" > /dev/null 2>&1 &
for i in $(seq 1 $(( $3 / 2 ))); do sleep 2; if grep -q "RESULT WRITTEN\|TIMEOUT\|Error" "server_$1.log"; then break; fi; done
powershell -NoProfile -Command "Get-CimInstance Win32_Process -Filter \"Name='chrome.exe'\" | Where-Object { \$_.CommandLine -like '*fable-chrome-prof*' } | ForEach-Object { Stop-Process -Id \$_.ProcessId -Force -ErrorAction SilentlyContinue }" > /dev/null 2>&1
cut -c1-900 "server_$1.log"
