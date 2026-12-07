#Requires -Version 5.1
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$installer=Join-Path $root 'installer/Install-Magnifier-CDrive.ps1'
$updater=Join-Path $root 'installer/Update-Magnifier.ps1'
$installerBat=Join-Path $root 'installer/日本語拡大鏡_インストール.bat'
$updaterBat=Join-Path $root 'installer/最新版に更新.bat'
foreach($file in @($installer,$updater,$installerBat,$updaterBat)) {
    if(-not(Test-Path -LiteralPath $file -PathType Leaf)) {
        throw ('Installer/updater component is missing: '+$file)
    }
}
foreach($file in @($installer,$updater)) {
    $tokens=$null
    $errorsFound=$null
    $null=[System.Management.Automation.Language.Parser]::ParseFile(
        $file,[ref]$tokens,[ref]$errorsFound)
    if($errorsFound.Count -gt 0) {
        foreach($item in $errorsFound){Write-Error $item.Message}
        throw ('PowerShell script failed to parse: '+$file)
    }
}
$installSource=Get-Content -LiteralPath $installer -Raw -Encoding UTF8
$updateSource=Get-Content -LiteralPath $updater -Raw -Encoding UTF8
$source=$installSource+[Environment]::NewLine+$updateSource
$launcher=Get-Content -LiteralPath $installerBat -Raw -Encoding UTF8
$updateLauncher=Get-Content -LiteralPath $updaterBat -Raw -Encoding UTF8

$checks=@(
    @{label='64-bit Program Files';pattern='GetFolderPath\(''ProgramFiles''\)'},
    @{label='Japanese installed folder';pattern='\$installName\s*=\s*''日本語拡大鏡'''},
    @{label='backup and recovery';pattern='\$oldRenamed\s*=\s*\$true'},
    @{label='manual administrator elevation';pattern='-Verb\s+RunAs'},
    @{label='verified rolling GitHub release';pattern='tryout-latest'},
    @{label='SHA256 validation before replacement';pattern='Get-FileHash'},
    @{label='zip version match';pattern='\$bundledVersion\s+-ne\s+\$newVersion'},
    @{label='automatic close before replacement';pattern='Stop-InstalledPrograms'},
    @{label='force close after grace period';pattern='Stop-Process\s+-Id\s+\$current\.ProcessId\s+-Force'},
    @{label='preserve old settings';pattern='Copy-Item -LiteralPath \$oldSettings'},
    @{label='offline model integrity';pattern='ppocrv6_rec\.onnx'},
    @{label='permanent user shortcut';pattern='日本語拡大鏡を更新\.lnk'}
)
foreach($check in $checks) {
    if(-not [regex]::IsMatch($source,$check.pattern,[Text.RegularExpressions.RegexOptions]::IgnoreCase)) {
        throw ('Installer/update policy check failed: '+$check.label)
    }
}
if($source.Contains('D:\') -or $launcher.Contains('D:\') -or $updateLauncher.Contains('D:\')) {
    throw 'Updater cannot use drive D'
}
if(-not $launcher.Contains('-File "%~dp0Install-Magnifier-CDrive.ps1"')) {
    throw 'Installer BAT cannot invoke its companion script'
}
if(-not $updateLauncher.Contains('copy /y "%~dp0Update-Magnifier.ps1"') -or
   -not $updateLauncher.Contains('-File "%TASK%\Update-Magnifier.ps1"') -or
   -not $updateLauncher.Contains('cd /d "%TEMP%"')) {
    throw 'Updater BAT must run from a detached temporary copy to avoid locking Program Files'
}
if(-not $installSource.Contains("Update-Magnifier.ps1")) {
    throw 'Initial installer must reuse the verified manual updater'
}
Write-Host 'PASS: Japanese installer and manual updater parse under Windows PowerShell 5.1.'
Write-Host 'PASS: C-drive install, SHA256 verification, old-version rollback and shortcuts are present.'
Write-Host 'Note: Actual UAC, running-process detection and file replacement need a Windows 11 manual trial.'

# Test the actual process classifier without starting or terminating programs.
$tokens=$null
$parseErrors=$null
$ast=[System.Management.Automation.Language.Parser]::ParseFile($updater,[ref]$tokens,[ref]$parseErrors)
$definition=$ast.Find({param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Test-InstalledProcess'},$true)
if(-not $definition){throw 'Process classifier not found'}
. ([scriptblock]::Create($definition.Extent.Text))
$destination=Join-Path $env:ProgramFiles '日本語拡大鏡'
$reader=Join-Path $destination 'ScreenReaderAssist.exe'
$viewer=Join-Path $destination 'magnifier\DedicatedMagnifier.ps1'
$worker=Join-Path $destination 'magnifier\RecognizeSelection.ps1'
function Assert-Match([string]$label,[string]$name,[string]$exe,[string]$cmd,[bool]$expected,[int]$id=123456) {
    $proc=[pscustomobject]@{Name=$name;ExecutablePath=$exe;CommandLine=$cmd;ProcessId=$id}
    if((Test-InstalledProcess $proc) -ne $expected){throw ('Process classifier failed: '+$label)}
    Write-Host ('PASS process: '+$label)
}
Assert-Match 'installed reader' 'ScreenReaderAssist.exe' $reader '' $true
Assert-Match 'unrelated reader' 'ScreenReaderAssist.exe' 'C:\Other\ScreenReaderAssist.exe' '' $false
Assert-Match 'magnifier script' 'powershell.exe' 'C:\Windows\powershell.exe' ('powershell -STA -File "'+$viewer+'"') $true
Assert-Match 'OCR child' 'powershell.exe' 'C:\Windows\powershell.exe' ('powershell -File "'+$worker+'" -Image test.png') $true
Assert-Match 'unrelated powershell' 'powershell.exe' 'C:\Windows\powershell.exe' 'powershell -File C:\Other\DedicatedMagnifier.ps1' $false
Assert-Match 'path only in argument' 'powershell.exe' 'C:\Windows\powershell.exe' ('powershell -File C:\Other\sample.ps1 "'+$viewer+'"') $false
Assert-Match 'update process itself' 'powershell.exe' 'C:\Windows\powershell.exe' ('powershell -File "'+$viewer+'"') $false $PID
Assert-Match 'unrelated application' 'notepad.exe' 'C:\Windows\notepad.exe' ('notepad "'+$viewer+'"') $false
$copyPos=$updateSource.IndexOf('    Stop-InstalledPrograms')
$validatePos=$updateSource.IndexOf('if ($bundledVersion -ne $newVersion)')
$renamePos=$updateSource.LastIndexOf('Rename-Item -LiteralPath $destination')
if($validatePos -lt 0 -or $copyPos -le $validatePos -or $renamePos -le $copyPos){throw 'Update must verify, close, then replace'}
Write-Host 'PASS: verify package before closing apps, close apps before replacement.'

# Real Windows process termination and rollback, in a disposable directory.
foreach($functionName in @('Get-InstalledProcesses','Stop-InstalledPrograms','Restore-PreviousInstallation')){
    $definition=$ast.Find({param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $functionName},$true)
    if(-not $definition){throw ('Missing testable function: '+$functionName)}
    . ([scriptblock]::Create($definition.Extent.Text))
}
$testRoot=Join-Path ([IO.Path]::GetTempPath()) ('MagnifierUpdateTest-'+[guid]::NewGuid().ToString('N'))
$installName='日本語拡大鏡'
$destination=Join-Path $testRoot $installName
$backup=Join-Path $testRoot '旧版'
$children=@()
try {
    New-Item -ItemType Directory -Path (Join-Path $destination 'magnifier') -Force | Out-Null
    $viewer=Join-Path $destination 'magnifier\DedicatedMagnifier.ps1'
    $worker=Join-Path $destination 'magnifier\RecognizeSelection.ps1'
    $other=Join-Path $testRoot 'unrelated.ps1'
    $ps=Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    foreach($script in @($viewer,$worker,$other)){
        Set-Content -LiteralPath $script -Encoding UTF8 -Value 'Start-Sleep -Seconds 120'
        $children+=Start-Process -FilePath $ps -ArgumentList ('-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "'+$script+'"') -PassThru -WindowStyle Hidden
    }
    Start-Sleep -Seconds 2
    if(@(Get-InstalledProcesses).Count -ne 2){throw 'Disposable process setup did not detect exactly two targets'}
    Stop-InstalledPrograms
    if(@(Get-InstalledProcesses).Count -ne 0){throw 'Target processes survived stop'}
    foreach($i in 0,1){$children[$i].Refresh();if(-not $children[$i].HasExited){throw 'Target still alive'}}
    $children[2].Refresh()
    if($children[2].HasExited){throw 'Unrelated PowerShell was terminated'}
    Write-Host 'PASS: real Windows target processes stop; unrelated process remains alive.'
    Set-Content -LiteralPath (Join-Path $destination 'settings.ini') -Value 'old-settings'
    Rename-Item -LiteralPath $destination -NewName (Split-Path -Leaf $backup)
    New-Item -ItemType Directory -Path $destination | Out-Null
    Set-Content -LiteralPath (Join-Path $destination 'settings.ini') -Value 'failed-new-settings'
    try { throw 'simulated installation failure' } catch { Restore-PreviousInstallation $true $true }
    if((Get-Content -LiteralPath (Join-Path $destination 'settings.ini') -Raw).Trim() -ne 'old-settings'){throw 'Rollback did not restore old settings'}
    if(@(Get-ChildItem -LiteralPath $testRoot -Directory -Filter '*更新失敗*').Count -ne 1){throw 'Failed version was not retained'}
    Write-Host 'PASS: simulated failed install restores old directory/settings and retains failed version.'
} finally {
    foreach($p in $children){try{if(-not $p.HasExited){$p.Kill();$p.WaitForExit(5000)|Out-Null}}catch{}}
    Remove-Item -LiteralPath $testRoot -Recurse -Force -ErrorAction SilentlyContinue
}

# Exercise the same SHA-256 functions used by the incremental update.
foreach($functionName in @('Assert-ReleaseHash','Test-ReusableModels','Copy-ReusableModels')){
    $definition=$ast.Find({param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $functionName},$true)
    if(-not $definition){throw ('Missing function: '+$functionName)}
    . ([scriptblock]::Create($definition.Extent.Text))
}
$fixture=Join-Path ([IO.Path]::GetTempPath()) ('DeltaTest-'+[guid]::NewGuid().ToString('N'))
try {
    $sourceDir=Join-Path $fixture 'source'
    $targetDir=Join-Path $fixture 'target'
    New-Item -ItemType Directory -Path (Join-Path $sourceDir 'models') -Force | Out-Null
    $modelHashes=[ordered]@{}
    foreach($name in @('ppocrv6_det.onnx','ppocrv6_rec.onnx')){
        $file=Join-Path (Join-Path $sourceDir 'models') $name
        Set-Content -LiteralPath $file -Value ('日本語OCR模擬モデル '+$name) -Encoding UTF8
        $modelHashes[$name]=(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
    }
    $manifest=[pscustomobject]@{models=[pscustomobject]$modelHashes}
    if(-not (Test-ReusableModels $sourceDir $manifest)){throw 'Matching models rejected'}
    Copy-ReusableModels $sourceDir $targetDir $manifest
    if(-not (Test-ReusableModels $targetDir $manifest)){throw 'Reconstructed models invalid'}
    $changed=Join-Path (Join-Path $sourceDir 'models') 'ppocrv6_rec.onnx'
    Add-Content -LiteralPath $changed -Value '破損'
    if(Test-ReusableModels $sourceDir $manifest){throw 'Changed model accepted'}
    $shaPath=Join-Path $fixture 'checks.txt'
    $payload=Join-Path $fixture 'payload.zip'
    Set-Content -LiteralPath $payload -Value '検証データ' -Encoding UTF8
    Set-Content -LiteralPath $shaPath -Value ((Get-FileHash $payload -Algorithm SHA256).Hash+'  payload.zip') -Encoding ASCII
    Assert-ReleaseHash $payload 'payload.zip' $shaPath
    Add-Content -LiteralPath $payload -Value '破損'
    $rejected=$false
    try { Assert-ReleaseHash $payload 'payload.zip' $shaPath } catch {$rejected=$true}
    if(-not $rejected){throw 'Damaged ZIP accepted'}
    Remove-Item -LiteralPath $changed
    if(Test-ReusableModels $sourceDir $manifest){throw 'Missing model accepted'}
    Write-Host 'PASS: verified model reuse, reconstruction, changed/missing model rejection, corrupted ZIP rejection.'
} finally {
    Remove-Item -LiteralPath $fixture -Recurse -Force -ErrorAction SilentlyContinue
}
