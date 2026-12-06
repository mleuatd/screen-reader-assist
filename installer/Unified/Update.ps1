#Requires -Version 5.1
$ErrorActionPreference = 'Stop'
$homeDir = Join-Path $env:LOCALAPPDATA 'ScreenReaderAssist'
$desktop = [Environment]::GetFolderPath('DesktopDirectory')
$shell = New-Object -ComObject WScript.Shell
$mutex = New-Object Threading.Mutex($false,'Local\ScreenReaderAssist-BundleUpdate')
$locked = $false
$pending = $null
$temp = $null
function Link($name,$target,$arguments,$cwd) {
    $link = $shell.CreateShortcut((Join-Path $desktop ($name+'.lnk')))
    $link.TargetPath=$target
    $link.Arguments=$arguments
    $link.WorkingDirectory=$cwd
    $link.Save()
}
function Download($name,$to) {
    $asset = @($release.assets | Where-Object { $_.name -ceq $name -and $_.state -eq 'uploaded' })
    if ($asset.Count -ne 1 -or $asset[0].browser_download_url -cne ($url+$name)) { throw ('配布ファイルを取得できません：'+$name) }
    Invoke-WebRequest -UseBasicParsing -Uri $asset[0].browser_download_url -OutFile $to -TimeoutSec 900
    if ((Get-Item -LiteralPath $to).Length -ne $asset[0].size) { throw 'ファイルのサイズが一致しません。' }
}
try {
    try { $locked=$mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $locked=$true }
    if (!$locked) { throw '既に更新中です。' }
    $repo='mleuatd/screen-reader-assist'
    $url="https://github.com/$repo/releases/download/tryout-latest/"
    [Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
    Write-Host 'GitHubで配布中の版を確認しています。'
    $release=Invoke-RestMethod -UseBasicParsing -Uri "https://api.github.com/repos/$repo/releases/tags/tryout-latest" -Headers @{'User-Agent'='ScreenReaderAssist-ManualUpdate'} -TimeoutSec 45
    if ($release.draft -or $release.tag_name -cne 'tryout-latest') { throw '配布情報が一致しません。' }
    $temp=Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
    [void](New-Item -ItemType Directory -Path $temp)
    Download 'latest-version.txt' (Join-Path $temp 'version')
    $version=([IO.File]::ReadAllText((Join-Path $temp 'version'))).Trim()
    if ($version -notmatch '^[0-9a-f]{40}$') { throw 'バージョン情報が不正です。' }
    $versions=Join-Path $homeDir 'ManualReleases'
    [void](New-Item -ItemType Directory -Path $versions -Force)
    $packageId=(Get-FileHash -LiteralPath $PSCommandPath).Hash.Substring(0,12)
    $dst=Join-Path $versions ($version+'-'+$packageId)
    $ps=Join-Path $PSHOME 'powershell.exe'
    if (!(Test-Path -LiteralPath (Join-Path $dst 'Start-All.ps1'))) {
        Write-Host '最新版を取得しています。'
        $zipName='ScreenReaderAssist-win-x64.zip'
        Download 'CHECKSUMS.sha256' (Join-Path $temp 'checks')
        $line=@(Get-Content -LiteralPath (Join-Path $temp 'checks') | Where-Object {$_ -match '^([0-9a-f]{64})\s+\*?ScreenReaderAssist-win-x64\.zip$'})
        $archive=Join-Path $temp $zipName
        Download $zipName $archive
        if ($line.Count -ne 1 -or (Get-FileHash -LiteralPath $archive).Hash -ne $line[0].Substring(0,64)) {throw '配布ZIPの検証に失敗しました。'}
        $pending=Join-Path $versions ([guid]::NewGuid().ToString())
        Expand-Archive -LiteralPath $archive -DestinationPath $pending
        if (([IO.File]::ReadAllText((Join-Path $pending 'version.txt'))).Trim() -ne $version) {throw '配布版が確認中に変わりました。再実行してください。'}
        foreach ($n in @('ScreenReaderAssist.exe','magnifier\DedicatedMagnifier.ps1','models\ppocrv6_det.onnx','models\ppocrv6_rec.onnx')) {
            if (!(Test-Path -LiteralPath (Join-Path $pending $n) -PathType Leaf)) {throw ('必須ファイルがありません：'+$n)}
        }
        foreach ($item in (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'baseline.txt'))) {
            $name,$hash=$item.Split(' ')
            $path=Join-Path (Join-Path $pending 'magnifier') $name
            if ((Get-FileHash -LiteralPath $path).Hash -eq $hash) { Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $path -Force }
        }
        if (!(Test-Path -LiteralPath (Join-Path $pending 'dictation-integrated.txt'))) {
        $refs=foreach ($name in @('System.Speech','UIAutomationClient','UIAutomationTypes','WindowsBase','System.Drawing','System.Windows.Forms')) {
            Add-Type -AssemblyName $name
            $asm=[AppDomain]::CurrentDomain.GetAssemblies() | Where-Object {$_.GetName().Name -eq $name} | Select-Object -First 1
            '/reference:'+$asm.Location
        }
        & (Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') /nologo /target:winexe /platform:x64 ('/out:'+(Join-Path $pending 'VoiceInput.exe')) @refs (Join-Path $PSScriptRoot 'HoldDictation.cs') (Join-Path $PSScriptRoot 'Launch.cs')
        if ($LASTEXITCODE -ne 0) {throw '音声入力を準備できませんでした。'}
        }
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Start-All.ps1') -Destination $pending
        $oldLink=Join-Path $desktop '拡大・読み上げ・音声入力.lnk'
        if (Test-Path -LiteralPath $oldLink) {
            $old=$shell.CreateShortcut($oldLink).WorkingDirectory
            if ($old -and $old.StartsWith(($homeDir+'\'),[StringComparison]::OrdinalIgnoreCase)) {
                $ini=Join-Path $old 'settings.ini'
                if (Test-Path -LiteralPath $ini) {Copy-Item -LiteralPath $ini -Destination $pending -Force}
            }
        }
        Rename-Item -LiteralPath $pending -NewName (Split-Path $dst -Leaf)
        $pending=$null
    }
    $agent=Join-Path $homeDir ('ManualUpdater-'+$packageId)
    if ($PSScriptRoot -ne $agent) {
        [void](New-Item -ItemType Directory -Path $agent -Force)
        Get-ChildItem -LiteralPath $PSScriptRoot -File | Copy-Item -Destination $agent -Force
    }
    Link '拡大・読み上げ・音声入力を更新' $ps ('-NoProfile -STA -ExecutionPolicy Bypass -File "'+(Join-Path $agent 'Update.ps1')+'"') $agent
    Link '拡大・読み上げ・音声入力' $ps ('-NoProfile -STA -WindowStyle Hidden -ExecutionPolicy Bypass -File "'+(Join-Path $dst 'Start-All.ps1')+'"') $dst
    Add-Type -AssemblyName System.Windows.Forms
    [void][Windows.Forms.MessageBox]::Show('最新版の準備ができました。起動中の旧版を終了し、デスクトップの「拡大・読み上げ・音声入力」から起動してください。','一括更新')
} catch {
    Add-Type -AssemblyName System.Windows.Forms
    [void][Windows.Forms.MessageBox]::Show($_.Exception.Message,'一括更新に失敗しました')
    exit 1
} finally {
    foreach ($dir in @($pending,$temp)) { if ($dir -and (Test-Path -LiteralPath $dir)) {Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue} }
    if ($locked) {$mutex.ReleaseMutex()}
    $mutex.Dispose()
}
