# Copyright (C) 2026 marchez-z
# SPDX-License-Identifier: GPL-3.0-or-later
# Builds dist\PCOptimizer.exe with the compiler that ships with Windows. -Test also runs the tests.
# -SignWith takes a code signing certificate, for example (Get-Item Cert:\CurrentUser\My\<thumbprint>). It asks a public time server for a time stamp.
param([switch]$Test, $SignWith, [string]$TestDir = (Join-Path $env:TEMP 'PCOptimizerTest'))
$ErrorActionPreference = 'Stop'
$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$refs = @('WPF\PresentationFramework.dll','WPF\PresentationCore.dll','WPF\WindowsBase.dll','System.Xaml.dll','System.Management.dll','System.Web.Extensions.dll') | ForEach-Object { "/r:$net\$_" }
$common = @('/nologo','/utf8output','/codepage:65001','/optimize+','/warnaserror+',"/resource:`"$PSScriptRoot\src\MainWindow.xaml`",MainWindow.xaml","/win32manifest:`"$PSScriptRoot\src\app.manifest`"","/win32icon:`"$PSScriptRoot\src\app.ico`"") + $refs + "`"$PSScriptRoot\src\*.cs`""
New-Item -ItemType Directory -Force "$PSScriptRoot\dist", $TestDir | Out-Null

# Starts every command at once, waits for all, prints each output whole. Returns $true when all succeeded.
function Invoke-Together($jobs) {
    $n = 0
    $running = foreach ($j in $jobs) {
        $log = Join-Path $TestDir "log-$((++$n)).txt"
        $p = Start-Process $j.Exe $j.Args -NoNewWindow -PassThru -RedirectStandardOutput $log
        $null = $p.Handle # keeps ExitCode readable
        @{ P = $p; Log = $log }
    }
    $ok = $true
    foreach ($r in $running) { $r.P.WaitForExit(); Get-Content $r.Log -Encoding UTF8 | Out-Host; if ($r.P.ExitCode) { $ok = $false } }
    $ok
}

$jobs = @(@{ Exe = "$net\csc.exe"; Args = @('/target:winexe','/main:PCOptimizer.Program',"/out:`"$PSScriptRoot\dist\PCOptimizer.exe`"") + $common })
if ($Test) { $jobs += @{ Exe = "$net\csc.exe"; Args = @('/target:exe','/main:TestStart',"/out:`"$TestDir\Tests.exe`"") + $common + "`"$PSScriptRoot\tests\*.cs`"" } }
if (-not (Invoke-Together $jobs)) { exit 1 }
if ($Test) {
    # Stand-ins for what a harmful download could leave next to the app: none may be loaded.
    foreach ($dll in 'mscoree','version','uxtheme','kernel.appcore','vcruntime140_clr0400','nvapi64','powrprof','dwmapi','cryptsp','cryptbase','profapi','winmm','d3d9','d3d11','dxgi','d3dcompiler_47','iphlpapi','dnsapi') { [IO.File]::WriteAllText("$TestDir\$dll.dll", 'not a library') }
    $parts = 'engine','scan','ram','cache','bench','dns','window','bench-page','dns-page','motion','shots-en','shots-it' | ForEach-Object { @{ Exe = "$TestDir\Tests.exe"; Args = @("`"$TestDir`"", $_) } }
    if (-not (Invoke-Together $parts)) { exit 1 }
}
if ($SignWith) {
    $s = Set-AuthenticodeSignature "$PSScriptRoot\dist\PCOptimizer.exe" -Certificate $SignWith -HashAlgorithm SHA256 -TimestampServer 'http://timestamp.digicert.com'
    if (-not $s.SignerCertificate) { throw "Signing failed: $($s.StatusMessage)" }
    "Signed by $($s.SignerCertificate.Subject): $($s.Status)"
}
Get-Item "$PSScriptRoot\dist\PCOptimizer.exe" | ForEach-Object { "$($_.Name): $([math]::Round($_.Length / 1KB)) KB" }
# What to send to a friend: the app, a short note and the licence, in one zip.
Compress-Archive -Path "$PSScriptRoot\dist\PCOptimizer.exe", "$PSScriptRoot\share\*.txt", "$PSScriptRoot\LICENSE.txt" -DestinationPath "$PSScriptRoot\dist\PCOptimizer.zip" -Force
"PCOptimizer.exe SHA256: $((Get-FileHash "$PSScriptRoot\dist\PCOptimizer.exe" -Algorithm SHA256).Hash)"
