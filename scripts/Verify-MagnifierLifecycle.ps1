#Requires -Version 7.0
param([Parameter(Mandatory=$true)][string]$PublishDirectory)
$ErrorActionPreference='Stop'
$root=Join-Path ([IO.Path]::GetTempPath()) ('MagnifierLifecycle-'+[guid]::NewGuid().ToString('N'))
$children=@()
function Wait-Until([scriptblock]$condition,[string]$description) {
    $deadline=[DateTime]::UtcNow.AddSeconds(30)
    do {
        if(& $condition){return}
        Start-Sleep -Milliseconds 200
    } while([DateTime]::UtcNow -lt $deadline)
    throw ('Timeout: '+$description)
}
try {
    Copy-Item -LiteralPath (Resolve-Path $PublishDirectory).Path -Destination $root -Recurse
    $exe=Join-Path $root 'ScreenReaderAssist.exe'
    $viewerDir=Join-Path $root 'magnifier'
    $script=Join-Path $viewerDir 'DedicatedMagnifier.ps1'
    $ready=Join-Path $viewerDir 'ready.txt'
    $close=Join-Path $viewerDir 'close.txt'
    $log=Join-Path $root 'ScreenReaderAssist.log'
    # Substitute only the viewer in a disposable copy; exercise the exact
    # published GUI launcher and real reader application without physical screens.
    @'
$ErrorActionPreference='Stop'
Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class ConsoleProbe { [DllImport("kernel32.dll")] public static extern IntPtr GetConsoleWindow(); }'
Set-Content -LiteralPath (Join-Path $PSScriptRoot 'ready.txt') -Value ($PID.ToString() + ':' + [ConsoleProbe]::GetConsoleWindow().ToInt64())
while(-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'close.txt'))) {Start-Sleep -Milliseconds 100}
'@ | Set-Content -LiteralPath $script -Encoding utf8BOM
    function Start-Session {
        Remove-Item -LiteralPath $ready,$close -Force -ErrorAction SilentlyContinue
        $p=Start-Process -FilePath $exe -ArgumentList '--magnifier' -PassThru
        $script:children+= $p
        Wait-Until {Test-Path -LiteralPath $ready} 'hidden viewer launch'
        $info=(Get-Content -LiteralPath $ready -Raw).Trim().Split(':')
        if($info[1] -ne '0'){throw 'Viewer attached to a console window'}
        $script:children+=Get-Process -Id ([int]$info[0])
        return $p
    }
    function Reader-IsAlive {
        @(Get-CimInstance Win32_Process -Filter "Name='ScreenReaderAssist.exe'" |
            Where-Object { $_.ExecutablePath -eq $exe -and $_.CommandLine -match '--magnifier-owner ' }).Count -gt 0
    }
    $launcher=Start-Session
    Wait-Until { (Test-Path -LiteralPath $log) -and (Get-Content -LiteralPath $log -Raw -Encoding UTF8).Contains('通知領域に常駐しました') } 'real reader initialization'
    if(-not (Reader-IsAlive)){throw 'Companion reader was not running'}
    Write-Host 'PASS: published GUI launcher starts a viewer with no console and real reader.'
    New-Item -ItemType File -Path $close | Out-Null
    if(-not $launcher.WaitForExit(15000)){throw 'Launcher did not stop'}
    if(Reader-IsAlive){throw 'Companion reader survived viewer exit'}
    if(-not (Get-Content -LiteralPath $log -Raw -Encoding UTF8).Contains('メッセージループを終了しました')){throw 'Reader was not gracefully closed'}
    Write-Host 'PASS: viewer exit disposes reader and both processes terminate gracefully.'

    Remove-Item -LiteralPath $log -Force
    $standalone=Start-Process -FilePath $exe -PassThru
    $children+=$standalone
    Wait-Until { (Test-Path -LiteralPath $log) -and (Get-Content -LiteralPath $log -Raw -Encoding UTF8).Contains('通知領域に常駐しました') } 'standalone reader startup'
    $launcher=Start-Session
    Wait-Until {(Get-Content -LiteralPath $log -Raw -Encoding UTF8).Contains('別プロセスが既に起動しています')} 'quiet duplicate reader exit'
    New-Item -ItemType File -Path $close | Out-Null
    if(-not $launcher.WaitForExit(15000)){throw 'Second launcher did not stop'}
    $standalone.Refresh()
    if($standalone.HasExited){throw 'Independent reader was incorrectly stopped'}
    Write-Host 'PASS: standalone reader survives viewer exit; duplicate reader exits without dialog.'
} finally {
    foreach($p in $children){try{if(-not $p.HasExited){$p.Kill();$p.WaitForExit(5000)|Out-Null}}catch{}}
    # Only disposable test executables, in case a failing test left a child.
    Get-CimInstance Win32_Process -Filter "Name='ScreenReaderAssist.exe'" -ErrorAction SilentlyContinue |
        Where-Object {$_.ExecutablePath -eq (Join-Path $root 'ScreenReaderAssist.exe')} |
        ForEach-Object {Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue}
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}
