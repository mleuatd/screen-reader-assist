#Requires -Version 5.1
<#
  User-initiated manual updater. This script is NOT called by the application.
  Network access is exclusively for retrieving GitHub's verified release ZIP.
  The running magnifier/OCR application never accesses the network.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$repo = 'mleuatd/screen-reader-assist'
$tag = 'tryout-latest'
$installName = '日本語拡大鏡'
$programFiles = [Environment]::GetFolderPath('ProgramFiles')
$destination = Join-Path $programFiles $installName
$expectedAsset = 'ScreenReaderAssist-win-x64.zip'
$assetPrefix = 'https://github.com/' + $repo + '/releases/download/' + $tag + '/'

function Require-Administrator {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $admin = New-Object Security.Principal.WindowsPrincipal($id)
    if ($admin.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { return }
    Write-Host '更新するため、Windowsの管理者確認画面を開きます。'
    $ps = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    if (-not [Environment]::Is64BitProcess -and [Environment]::Is64BitOperatingSystem) {
        $ps = Join-Path $env:WINDIR 'Sysnative\WindowsPowerShell\v1.0\powershell.exe'
    }
    $quoted = '"' + $PSCommandPath.Replace('"', '') + '"'
    $child = Start-Process -FilePath $ps -Verb RunAs -ArgumentList (
        '-NoLogo -NoProfile -ExecutionPolicy Bypass -File ' + $quoted
    ) -PassThru -Wait
    exit $child.ExitCode
}

function Test-InstalledProcess($proc) {
    if ([int]$proc.ProcessId -eq $PID) { return $false }
    $path = [string]$proc.ExecutablePath
    $cmd = [string]$proc.CommandLine
    $reader = Join-Path $destination 'ScreenReaderAssist.exe'
    if ($proc.Name -eq 'ScreenReaderAssist.exe') {
        if (-not $path) { throw '読み上げプロセスの場所を確認できません。' }
        return $path.Equals($reader, [StringComparison]::OrdinalIgnoreCase)
    }
    if ($proc.Name -notin @('powershell.exe','pwsh.exe')) { return $false }
    if (-not $cmd) { return $false }
    # Match the actual -File argument, never an arbitrary substring or all PowerShell processes.
    $m = [regex]::Match($cmd, '(?i)(?:^|\s)-File\s+(?:"([^"]+)"|([^\s"]+))')
    if (-not $m.Success) { return $false }
    $script = if ($m.Groups[1].Success) {$m.Groups[1].Value} else {$m.Groups[2].Value}
    foreach ($name in @('DedicatedMagnifier.ps1','RecognizeSelection.ps1')) {
        $expected = Join-Path (Join-Path $destination 'magnifier') $name
        if ($script.Equals($expected, [StringComparison]::OrdinalIgnoreCase)) { return $true }
    }
    return $false
}

function Get-InstalledProcesses {
    if (-not (Test-Path -LiteralPath $destination)) { return }
    $processes = Get-CimInstance Win32_Process -Filter (
        "Name='ScreenReaderAssist.exe' OR Name='powershell.exe' OR Name='pwsh.exe'"
    ) -ErrorAction Stop
    foreach ($proc in $processes) {
        if (Test-InstalledProcess $proc) { $proc }
    }
}

function Stop-InstalledPrograms {
    $running = @(Get-InstalledProcesses)
    if ($running.Count -eq 0) { return }
    Write-Host '起動中の拡大鏡・読み上げを終了しています。'
    foreach ($proc in $running) {
        $p = Get-Process -Id $proc.ProcessId -ErrorAction SilentlyContinue
        if ($p) { try { [void]$p.CloseMainWindow() } catch {} }
    }
    Start-Sleep -Seconds 2
    # Re-query exact process identity before force closing the remaining processes.
    # Repeat to catch an OCR child spawned while the magnifier was closing.
    for ($attempt=0; $attempt -lt 3; $attempt++) {
        $remaining = @(Get-InstalledProcesses)
        if ($remaining.Count -eq 0) { return }
        foreach ($proc in $remaining) {
            $current = Get-CimInstance Win32_Process -Filter ("ProcessId=" + $proc.ProcessId) -ErrorAction Stop
            if ($current -and $current.CreationDate -eq $proc.CreationDate -and (Test-InstalledProcess $current)) {
                Stop-Process -Id $current.ProcessId -Force -ErrorAction Stop
            }
        }
        Start-Sleep -Milliseconds 500
    }
    if (@(Get-InstalledProcesses).Count -gt 0) {
        throw '対象アプリを終了できなかったため、既存版を変更せず更新を中止しました。'
    }
}

function Get-ReleaseAsset($release, [string]$name) {
    $matches = @($release.assets | Where-Object { $_.name -eq $name -and $_.state -eq 'uploaded' })
    if ($matches.Count -ne 1) { throw ('GitHubに必要な更新ファイルがありません：' + $name) }
    $asset = $matches[0]
    if (-not ([string]$asset.browser_download_url).StartsWith(
        ($assetPrefix + $name), [StringComparison]::OrdinalIgnoreCase)) {
        throw ('GitHubの配布先が想定外です：' + $name)
    }
    return $asset
}

function Download-ReleaseAsset($release, [string]$name, [string]$to) {
    $asset = Get-ReleaseAsset $release $name
    # Windows PowerShell 5.1 progress rendering can slow large downloads.
    Write-Host ('取得中：' + $name + ' (' + [math]::Round($asset.size / 1MB,1) + ' MB)')
    $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest -UseBasicParsing -Uri $asset.browser_download_url -OutFile $to -TimeoutSec 360
    $actualSize = (Get-Item -LiteralPath $to).Length
    if ($actualSize -ne [long]$asset.size) {
        throw ('ダウンロードしたファイルのサイズが一致しません：' + $name)
    }
}

function Assert-ReleaseHash([string]$path,[string]$name,[string]$checksums) {
    $matches = @(Get-Content -LiteralPath $checksums -Encoding ASCII |
        Where-Object { $_ -match ('(?i)^([0-9a-f]{64})\s+\*?' + [regex]::Escape($name) + '
    if (-not (Test-Path -LiteralPath (Join-Path $destination '最新版に更新.bat'))) {
        throw '更新用バッチが配布物にありません。'
    }
    $desktop = Join-Path $env:PUBLIC 'Desktop'
    if (-not (Test-Path -LiteralPath $desktop)) {
        New-Item -ItemType Directory -Path $desktop -Force | Out-Null
    }
    $wsh = New-Object -ComObject WScript.Shell
    $launch = $wsh.CreateShortcut((Join-Path $desktop '日本語拡大鏡.lnk'))
    $launch.TargetPath = Join-Path $destination 'ScreenReaderAssist.exe'
    $launch.Arguments = '--magnifier'
    $launch.WorkingDirectory = $destination
    $launch.Description = '3画面拡大鏡と日本語OCRを起動（オフライン）'
    $launch.Save()
    $update = $wsh.CreateShortcut((Join-Path $desktop '日本語拡大鏡を更新.lnk'))
    $update.TargetPath = Join-Path $destination '最新版に更新.bat'
    $update.WorkingDirectory = $destination
    $update.Description = 'GitHubの検証済み最新版を手動でインストール'
    $update.Save()
}

function Restore-PreviousInstallation([bool]$oldRenamed, [bool]$newInstalled) {
    if ($oldRenamed -and -not (Test-Path -LiteralPath $backup -PathType Container)) {
        throw '旧版バックアップが見つかりません。新しいフォルダーを削除せず保護します。'
    }
    if ($newInstalled -and (Test-Path -LiteralPath $destination)) {
        # Rename the failed new version instead of deleting it. Keep both versions recoverable.
        $failed = $installName + '_更新失敗_' + [guid]::NewGuid().ToString('N')
        Rename-Item -LiteralPath $destination -NewName $failed -ErrorAction Stop
    }
    if ($oldRenamed -and -not (Test-Path -LiteralPath $destination)) {
        Rename-Item -LiteralPath $backup -NewName $installName -ErrorAction Stop
        Write-Host '旧版に戻しました。'
    }
}

Require-Administrator
if (-not [Environment]::Is64BitOperatingSystem -or -not [Environment]::Is64BitProcess) {
    throw '64ビットWindows 11と64ビットPowerShellが必要です。'
}
if (-not $programFiles.StartsWith('C:\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'CドライブのProgram Filesが見つかりません。Dドライブは使用しません。'
}

[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$headers = @{
    'User-Agent' = 'JapaneseMagnifier-ManualUpdater'
    'Accept' = 'application/vnd.github+json'
}
Write-Host 'GitHubの検証済み最新版を確認しています。'
$api = 'https://api.github.com/repos/' + $repo + '/releases/tags/' + $tag
$release = Invoke-RestMethod -UseBasicParsing -Uri $api -Headers $headers -TimeoutSec 45
if ($release.draft -or $release.tag_name -ne $tag) {
    throw '最新版の公開情報を確認できません。既存のアプリは変更しません。'
}

$id = [guid]::NewGuid().ToString('N')
$work = Join-Path ([IO.Path]::GetTempPath()) ('JapaneseMagnifierUpdate_' + $id)
$archive = Join-Path $work 'package.zip'
$checksumFile = Join-Path $work 'CHECKSUMS.sha256'
$versionFile = Join-Path $work 'latest-version.txt'
$unpacked = Join-Path $work 'unpacked'
$staging = Join-Path $programFiles ('日本語拡大鏡_準備中_' + $id)
$backup = Join-Path $programFiles ('日本語拡大鏡_旧版_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '_' + $id.Substring(0,6))
$oldRenamed = $false
$newInstalled = $false
try {
    New-Item -ItemType Directory -Path $work -Force | Out-Null
    Download-ReleaseAsset $release 'latest-version.txt' $versionFile
    $newVersion = (Get-Content -LiteralPath $versionFile -Raw -Encoding ASCII).Trim()
    if ($newVersion -notmatch '^[0-9a-fA-F]{40}$') {
        throw '最新版のビルド識別情報が正しくありません。'
    }
    $installedVersionPath = Join-Path $destination 'version.txt'
    if (Test-Path -LiteralPath $installedVersionPath) {
        $installedVersion = (Get-Content -LiteralPath $installedVersionPath -Raw -Encoding ASCII).Trim()
        if ($installedVersion -eq $newVersion) {
            Make-Shortcuts
            Write-Host '既に最新版です。ダウンロードは不要でした。'
            Write-Host ('バージョン：' + $newVersion.Substring(0,12))
            return
        }
    }
    Write-Host '新しい版を確認しました。更新ZIPをダウンロードします。'
    Download-ReleaseAsset $release 'CHECKSUMS.sha256' $checksumFile
    $incremental = $false
    # Optional shortcut, never changes installed files and never trusts timestamps.
    try {
        if (-not (Test-Path -LiteralPath $destination -PathType Container)) { throw '初回インストール' }
        $manifestName = 'model-reuse.json'
        $coreName = 'ScreenReaderAssist-core.zip'
        $manifestPath = Join-Path $work $manifestName
        Download-ReleaseAsset $release $manifestName $manifestPath
        Assert-ReleaseHash $manifestPath $manifestName $checksumFile
        $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($manifest.version -ne $newVersion) { throw '差分のバージョン不一致' }
        if (-not (Test-ReusableModels $destination $manifest)) { throw 'OCRモデルが変更されています' }
        $coreAsset = Get-ReleaseAsset $release $coreName
        $fullAsset = Get-ReleaseAsset $release $expectedAsset
        if ($coreAsset.size -ge $fullAsset.size) { throw '差分が全体より小さくありません' }
        Write-Host '変更のないOCRモデルを再利用します。'
        Download-ReleaseAsset $release $coreName $archive
        Assert-ReleaseHash $archive $coreName $checksumFile
        Expand-Archive -LiteralPath $archive -DestinationPath $unpacked -Force
        if ((Get-Content -LiteralPath (Join-Path $unpacked 'version.txt') -Raw -Encoding ASCII).Trim() -ne $newVersion) { throw '差分ZIPのバージョン不一致' }
        Copy-ReusableModels $destination $unpacked $manifest
        $incremental = $true
        Write-Host '差分更新のSHA-256検証に成功しました。'
    } catch {
        Write-Host ('通常の全体更新に切り替えます：' + $_.Exception.Message)
        if (Test-Path -LiteralPath $unpacked) { Remove-Item -LiteralPath $unpacked -Recurse -Force }
        if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -Force }
    }
    if (-not $incremental) {
        Download-ReleaseAsset $release $expectedAsset $archive
        $checks = @(Get-Content -LiteralPath $checksumFile -Encoding ASCII |
            Where-Object { $_ -match ('(?i)^([0-9a-f]{64})\s+\*?' +
                [regex]::Escape($expectedAsset) + '$') })
        if ($checks.Count -ne 1) { throw '公開済みZIPのSHA-256検証情報がありません。' }
        $expectedHash = [regex]::Match($checks[0], '(?i)^[0-9a-f]{64}').Value
        $actualHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
        if ($expectedHash -ne $actualHash) {
            throw 'ZIPのSHA-256が一致しません。更新を中止し、既存版を維持します。'
        }
        Write-Host 'GitHub配布ZIPのSHA-256検証に成功しました。'
        Expand-Archive -LiteralPath $archive -DestinationPath $unpacked -Force
    }
    foreach ($required in @(
        'ScreenReaderAssist.exe','拡大鏡実行.bat','最新版に更新.bat',
        'Update-Magnifier.ps1','models\ppocrv6_det.onnx',
        'models\ppocrv6_rec.onnx','magnifier\DedicatedMagnifier.ps1',
        'magnifier\DedicatedMagnifier.cs','magnifier\GlobalOcrSelection.cs',
        'ResetScreen.cmd','settings.ini','version.txt'
    )) {
        if (-not (Test-Path -LiteralPath (Join-Path $unpacked $required) -PathType Leaf)) {
            throw ('必要なファイルが見つかりません：' + $required)
        }
    }
    $bundledVersion = (Get-Content -LiteralPath (Join-Path $unpacked 'version.txt') -Raw -Encoding ASCII).Trim()
    if ($bundledVersion -ne $newVersion) { throw 'ZIP内のバージョン情報が一致しません。' }

    New-Item -ItemType Directory -Path $staging -Force | Out-Null
    Copy-Item -Path (Join-Path $unpacked '*') -Destination $staging -Recurse -Force

    # Download and validate first so the user can keep using accessibility tools until ready.
    Stop-InstalledPrograms
    if (Test-Path -LiteralPath $destination) {
        $oldSettings = Join-Path $destination 'settings.ini'
        if (Test-Path -LiteralPath $oldSettings -PathType Leaf) {
            Copy-Item -LiteralPath $oldSettings -Destination (Join-Path $staging 'settings.ini') -Force
        }
        if (@(Get-InstalledProcesses).Count -gt 0) { throw '更新中にアプリが再起動されました。既存版を変更しません。' }
        Rename-Item -LiteralPath $destination -NewName (Split-Path -Leaf $backup)
        $oldRenamed = $true
    }
    Rename-Item -LiteralPath $staging -NewName $installName
    $newInstalled = $true
    Make-Shortcuts
    Write-Host '更新が完了しました。デスクトップの「日本語拡大鏡」から起動できます。'
    Write-Host ('最新版：' + $newVersion.Substring(0,12))
    if ($oldRenamed) {
        Write-Host ('万一に備えた旧版バックアップ：' + $backup)
    }
    Write-Host '拡大鏡・日本語OCR・音声読み上げを使うときはネット接続不要です。'
} catch {
    Write-Host ('更新失敗：' + $_.Exception.Message) -ForegroundColor Red
    Restore-PreviousInstallation $oldRenamed $newInstalled
    throw
} finally {
    if (Test-Path -LiteralPath $staging) {
        Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath $work) {
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}
) })
    if ($matches.Count -ne 1) { throw ('SHA-256情報がありません：' + $name) }
    $expected = [regex]::Match($matches[0], '(?i)^[0-9a-f]{64}').Value
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $expected) {
        throw ('SHA-256が一致しません：' + $name)
    }
}

function Test-ReusableModels([string]$root,$manifest) {
    # Fixed whitelist: no paths supplied by the manifest are ever followed.
    foreach ($name in @('ppocrv6_det.onnx','ppocrv6_rec.onnx')) {
        $property = $manifest.models.PSObject.Properties[$name]
        if (-not $property -or [string]$property.Value -notmatch '^[0-9a-fA-F]{64}
    if (-not (Test-Path -LiteralPath (Join-Path $destination '最新版に更新.bat'))) {
        throw '更新用バッチが配布物にありません。'
    }
    $desktop = Join-Path $env:PUBLIC 'Desktop'
    if (-not (Test-Path -LiteralPath $desktop)) {
        New-Item -ItemType Directory -Path $desktop -Force | Out-Null
    }
    $wsh = New-Object -ComObject WScript.Shell
    $launch = $wsh.CreateShortcut((Join-Path $desktop '日本語拡大鏡.lnk'))
    $launch.TargetPath = Join-Path $destination 'ScreenReaderAssist.exe'
    $launch.Arguments = '--magnifier'
    $launch.WorkingDirectory = $destination
    $launch.Description = '3画面拡大鏡と日本語OCRを起動（オフライン）'
    $launch.Save()
    $update = $wsh.CreateShortcut((Join-Path $desktop '日本語拡大鏡を更新.lnk'))
    $update.TargetPath = Join-Path $destination '最新版に更新.bat'
    $update.WorkingDirectory = $destination
    $update.Description = 'GitHubの検証済み最新版を手動でインストール'
    $update.Save()
}

function Restore-PreviousInstallation([bool]$oldRenamed, [bool]$newInstalled) {
    if ($oldRenamed -and -not (Test-Path -LiteralPath $backup -PathType Container)) {
        throw '旧版バックアップが見つかりません。新しいフォルダーを削除せず保護します。'
    }
    if ($newInstalled -and (Test-Path -LiteralPath $destination)) {
        # Rename the failed new version instead of deleting it. Keep both versions recoverable.
        $failed = $installName + '_更新失敗_' + [guid]::NewGuid().ToString('N')
        Rename-Item -LiteralPath $destination -NewName $failed -ErrorAction Stop
    }
    if ($oldRenamed -and -not (Test-Path -LiteralPath $destination)) {
        Rename-Item -LiteralPath $backup -NewName $installName -ErrorAction Stop
        Write-Host '旧版に戻しました。'
    }
}

Require-Administrator
if (-not [Environment]::Is64BitOperatingSystem -or -not [Environment]::Is64BitProcess) {
    throw '64ビットWindows 11と64ビットPowerShellが必要です。'
}
if (-not $programFiles.StartsWith('C:\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'CドライブのProgram Filesが見つかりません。Dドライブは使用しません。'
}

[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$headers = @{
    'User-Agent' = 'JapaneseMagnifier-ManualUpdater'
    'Accept' = 'application/vnd.github+json'
}
Write-Host 'GitHubの検証済み最新版を確認しています。'
$api = 'https://api.github.com/repos/' + $repo + '/releases/tags/' + $tag
$release = Invoke-RestMethod -UseBasicParsing -Uri $api -Headers $headers -TimeoutSec 45
if ($release.draft -or $release.tag_name -ne $tag) {
    throw '最新版の公開情報を確認できません。既存のアプリは変更しません。'
}

$id = [guid]::NewGuid().ToString('N')
$work = Join-Path ([IO.Path]::GetTempPath()) ('JapaneseMagnifierUpdate_' + $id)
$archive = Join-Path $work 'package.zip'
$checksumFile = Join-Path $work 'CHECKSUMS.sha256'
$versionFile = Join-Path $work 'latest-version.txt'
$unpacked = Join-Path $work 'unpacked'
$staging = Join-Path $programFiles ('日本語拡大鏡_準備中_' + $id)
$backup = Join-Path $programFiles ('日本語拡大鏡_旧版_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '_' + $id.Substring(0,6))
$oldRenamed = $false
$newInstalled = $false
try {
    New-Item -ItemType Directory -Path $work -Force | Out-Null
    Download-ReleaseAsset $release 'latest-version.txt' $versionFile
    $newVersion = (Get-Content -LiteralPath $versionFile -Raw -Encoding ASCII).Trim()
    if ($newVersion -notmatch '^[0-9a-fA-F]{40}$') {
        throw '最新版のビルド識別情報が正しくありません。'
    }
    $installedVersionPath = Join-Path $destination 'version.txt'
    if (Test-Path -LiteralPath $installedVersionPath) {
        $installedVersion = (Get-Content -LiteralPath $installedVersionPath -Raw -Encoding ASCII).Trim()
        if ($installedVersion -eq $newVersion) {
            Make-Shortcuts
            Write-Host '既に最新版です。ダウンロードは不要でした。'
            Write-Host ('バージョン：' + $newVersion.Substring(0,12))
            return
        }
    }
    Write-Host '新しい版を確認しました。更新ZIPをダウンロードします。'
    Download-ReleaseAsset $release 'CHECKSUMS.sha256' $checksumFile
    $incremental = $false
    # Optional shortcut, never changes installed files and never trusts timestamps.
    try {
        if (-not (Test-Path -LiteralPath $destination -PathType Container)) { throw '初回インストール' }
        $manifestName = 'model-reuse.json'
        $coreName = 'ScreenReaderAssist-core.zip'
        $manifestPath = Join-Path $work $manifestName
        Download-ReleaseAsset $release $manifestName $manifestPath
        Assert-ReleaseHash $manifestPath $manifestName $checksumFile
        $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($manifest.version -ne $newVersion) { throw '差分のバージョン不一致' }
        if (-not (Test-ReusableModels $destination $manifest)) { throw 'OCRモデルが変更されています' }
        $coreAsset = Get-ReleaseAsset $release $coreName
        $fullAsset = Get-ReleaseAsset $release $expectedAsset
        if ($coreAsset.size -ge $fullAsset.size) { throw '差分が全体より小さくありません' }
        Write-Host '変更のないOCRモデルを再利用します。'
        Download-ReleaseAsset $release $coreName $archive
        Assert-ReleaseHash $archive $coreName $checksumFile
        Expand-Archive -LiteralPath $archive -DestinationPath $unpacked -Force
        if ((Get-Content -LiteralPath (Join-Path $unpacked 'version.txt') -Raw -Encoding ASCII).Trim() -ne $newVersion) { throw '差分ZIPのバージョン不一致' }
        Copy-ReusableModels $destination $unpacked $manifest
        $incremental = $true
        Write-Host '差分更新のSHA-256検証に成功しました。'
    } catch {
        Write-Host ('通常の全体更新に切り替えます：' + $_.Exception.Message)
        if (Test-Path -LiteralPath $unpacked) { Remove-Item -LiteralPath $unpacked -Recurse -Force }
        if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -Force }
    }
    if (-not $incremental) {
        Download-ReleaseAsset $release $expectedAsset $archive
        $checks = @(Get-Content -LiteralPath $checksumFile -Encoding ASCII |
            Where-Object { $_ -match ('(?i)^([0-9a-f]{64})\s+\*?' +
                [regex]::Escape($expectedAsset) + '$') })
        if ($checks.Count -ne 1) { throw '公開済みZIPのSHA-256検証情報がありません。' }
        $expectedHash = [regex]::Match($checks[0], '(?i)^[0-9a-f]{64}').Value
        $actualHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
        if ($expectedHash -ne $actualHash) {
            throw 'ZIPのSHA-256が一致しません。更新を中止し、既存版を維持します。'
        }
        Write-Host 'GitHub配布ZIPのSHA-256検証に成功しました。'
        Expand-Archive -LiteralPath $archive -DestinationPath $unpacked -Force
    }
    foreach ($required in @(
        'ScreenReaderAssist.exe','拡大鏡実行.bat','最新版に更新.bat',
        'Update-Magnifier.ps1','models\ppocrv6_det.onnx',
        'models\ppocrv6_rec.onnx','magnifier\DedicatedMagnifier.ps1',
        'magnifier\DedicatedMagnifier.cs','magnifier\GlobalOcrSelection.cs',
        'ResetScreen.cmd','settings.ini','version.txt'
    )) {
        if (-not (Test-Path -LiteralPath (Join-Path $unpacked $required) -PathType Leaf)) {
            throw ('必要なファイルが見つかりません：' + $required)
        }
    }
    $bundledVersion = (Get-Content -LiteralPath (Join-Path $unpacked 'version.txt') -Raw -Encoding ASCII).Trim()
    if ($bundledVersion -ne $newVersion) { throw 'ZIP内のバージョン情報が一致しません。' }

    New-Item -ItemType Directory -Path $staging -Force | Out-Null
    Copy-Item -Path (Join-Path $unpacked '*') -Destination $staging -Recurse -Force

    # Download and validate first so the user can keep using accessibility tools until ready.
    Stop-InstalledPrograms
    if (Test-Path -LiteralPath $destination) {
        $oldSettings = Join-Path $destination 'settings.ini'
        if (Test-Path -LiteralPath $oldSettings -PathType Leaf) {
            Copy-Item -LiteralPath $oldSettings -Destination (Join-Path $staging 'settings.ini') -Force
        }
        if (@(Get-InstalledProcesses).Count -gt 0) { throw '更新中にアプリが再起動されました。既存版を変更しません。' }
        Rename-Item -LiteralPath $destination -NewName (Split-Path -Leaf $backup)
        $oldRenamed = $true
    }
    Rename-Item -LiteralPath $staging -NewName $installName
    $newInstalled = $true
    Make-Shortcuts
    Write-Host '更新が完了しました。デスクトップの「日本語拡大鏡」から起動できます。'
    Write-Host ('最新版：' + $newVersion.Substring(0,12))
    if ($oldRenamed) {
        Write-Host ('万一に備えた旧版バックアップ：' + $backup)
    }
    Write-Host '拡大鏡・日本語OCR・音声読み上げを使うときはネット接続不要です。'
} catch {
    Write-Host ('更新失敗：' + $_.Exception.Message) -ForegroundColor Red
    Restore-PreviousInstallation $oldRenamed $newInstalled
    throw
} finally {
    if (Test-Path -LiteralPath $staging) {
        Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath $work) {
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}
) { return $false }
        $file = Join-Path (Join-Path $root 'models') $name
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { return $false }
        if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne [string]$property.Value) { return $false }
    }
    return $true
}

function Copy-ReusableModels([string]$source,[string]$target,$manifest) {
    $modelFolder = Join-Path $target 'models'
    New-Item -ItemType Directory -Path $modelFolder -Force | Out-Null
    foreach ($name in @('ppocrv6_det.onnx','ppocrv6_rec.onnx')) {
        Copy-Item -LiteralPath (Join-Path (Join-Path $source 'models') $name) -Destination (Join-Path $modelFolder $name) -Force
    }
    if (-not (Test-ReusableModels $target $manifest)) { throw '再利用モデルの照合に失敗しました。' }
}

function Make-Shortcuts {
    if (-not (Test-Path -LiteralPath (Join-Path $destination '最新版に更新.bat'))) {
        throw '更新用バッチが配布物にありません。'
    }
    $desktop = Join-Path $env:PUBLIC 'Desktop'
    if (-not (Test-Path -LiteralPath $desktop)) {
        New-Item -ItemType Directory -Path $desktop -Force | Out-Null
    }
    $wsh = New-Object -ComObject WScript.Shell
    $launch = $wsh.CreateShortcut((Join-Path $desktop '日本語拡大鏡.lnk'))
    $launch.TargetPath = Join-Path $destination 'ScreenReaderAssist.exe'
    $launch.Arguments = '--magnifier'
    $launch.WorkingDirectory = $destination
    $launch.Description = '3画面拡大鏡と日本語OCRを起動（オフライン）'
    $launch.Save()
    $update = $wsh.CreateShortcut((Join-Path $desktop '日本語拡大鏡を更新.lnk'))
    $update.TargetPath = Join-Path $destination '最新版に更新.bat'
    $update.WorkingDirectory = $destination
    $update.Description = 'GitHubの検証済み最新版を手動でインストール'
    $update.Save()
}

function Restore-PreviousInstallation([bool]$oldRenamed, [bool]$newInstalled) {
    if ($oldRenamed -and -not (Test-Path -LiteralPath $backup -PathType Container)) {
        throw '旧版バックアップが見つかりません。新しいフォルダーを削除せず保護します。'
    }
    if ($newInstalled -and (Test-Path -LiteralPath $destination)) {
        # Rename the failed new version instead of deleting it. Keep both versions recoverable.
        $failed = $installName + '_更新失敗_' + [guid]::NewGuid().ToString('N')
        Rename-Item -LiteralPath $destination -NewName $failed -ErrorAction Stop
    }
    if ($oldRenamed -and -not (Test-Path -LiteralPath $destination)) {
        Rename-Item -LiteralPath $backup -NewName $installName -ErrorAction Stop
        Write-Host '旧版に戻しました。'
    }
}

Require-Administrator
if (-not [Environment]::Is64BitOperatingSystem -or -not [Environment]::Is64BitProcess) {
    throw '64ビットWindows 11と64ビットPowerShellが必要です。'
}
if (-not $programFiles.StartsWith('C:\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'CドライブのProgram Filesが見つかりません。Dドライブは使用しません。'
}

[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$headers = @{
    'User-Agent' = 'JapaneseMagnifier-ManualUpdater'
    'Accept' = 'application/vnd.github+json'
}
Write-Host 'GitHubの検証済み最新版を確認しています。'
$api = 'https://api.github.com/repos/' + $repo + '/releases/tags/' + $tag
$release = Invoke-RestMethod -UseBasicParsing -Uri $api -Headers $headers -TimeoutSec 45
if ($release.draft -or $release.tag_name -ne $tag) {
    throw '最新版の公開情報を確認できません。既存のアプリは変更しません。'
}

$id = [guid]::NewGuid().ToString('N')
$work = Join-Path ([IO.Path]::GetTempPath()) ('JapaneseMagnifierUpdate_' + $id)
$archive = Join-Path $work 'package.zip'
$checksumFile = Join-Path $work 'CHECKSUMS.sha256'
$versionFile = Join-Path $work 'latest-version.txt'
$unpacked = Join-Path $work 'unpacked'
$staging = Join-Path $programFiles ('日本語拡大鏡_準備中_' + $id)
$backup = Join-Path $programFiles ('日本語拡大鏡_旧版_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '_' + $id.Substring(0,6))
$oldRenamed = $false
$newInstalled = $false
try {
    New-Item -ItemType Directory -Path $work -Force | Out-Null
    Download-ReleaseAsset $release 'latest-version.txt' $versionFile
    $newVersion = (Get-Content -LiteralPath $versionFile -Raw -Encoding ASCII).Trim()
    if ($newVersion -notmatch '^[0-9a-fA-F]{40}$') {
        throw '最新版のビルド識別情報が正しくありません。'
    }
    $installedVersionPath = Join-Path $destination 'version.txt'
    if (Test-Path -LiteralPath $installedVersionPath) {
        $installedVersion = (Get-Content -LiteralPath $installedVersionPath -Raw -Encoding ASCII).Trim()
        if ($installedVersion -eq $newVersion) {
            Make-Shortcuts
            Write-Host '既に最新版です。ダウンロードは不要でした。'
            Write-Host ('バージョン：' + $newVersion.Substring(0,12))
            return
        }
    }
    Write-Host '新しい版を確認しました。更新ZIPをダウンロードします。'
    Download-ReleaseAsset $release 'CHECKSUMS.sha256' $checksumFile
    $incremental = $false
    # Optional shortcut, never changes installed files and never trusts timestamps.
    try {
        if (-not (Test-Path -LiteralPath $destination -PathType Container)) { throw '初回インストール' }
        $manifestName = 'model-reuse.json'
        $coreName = 'ScreenReaderAssist-core.zip'
        $manifestPath = Join-Path $work $manifestName
        Download-ReleaseAsset $release $manifestName $manifestPath
        Assert-ReleaseHash $manifestPath $manifestName $checksumFile
        $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($manifest.version -ne $newVersion) { throw '差分のバージョン不一致' }
        if (-not (Test-ReusableModels $destination $manifest)) { throw 'OCRモデルが変更されています' }
        $coreAsset = Get-ReleaseAsset $release $coreName
        $fullAsset = Get-ReleaseAsset $release $expectedAsset
        if ($coreAsset.size -ge $fullAsset.size) { throw '差分が全体より小さくありません' }
        Write-Host '変更のないOCRモデルを再利用します。'
        Download-ReleaseAsset $release $coreName $archive
        Assert-ReleaseHash $archive $coreName $checksumFile
        Expand-Archive -LiteralPath $archive -DestinationPath $unpacked -Force
        if ((Get-Content -LiteralPath (Join-Path $unpacked 'version.txt') -Raw -Encoding ASCII).Trim() -ne $newVersion) { throw '差分ZIPのバージョン不一致' }
        Copy-ReusableModels $destination $unpacked $manifest
        $incremental = $true
        Write-Host '差分更新のSHA-256検証に成功しました。'
    } catch {
        Write-Host ('通常の全体更新に切り替えます：' + $_.Exception.Message)
        if (Test-Path -LiteralPath $unpacked) { Remove-Item -LiteralPath $unpacked -Recurse -Force }
        if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -Force }
    }
    if (-not $incremental) {
        Download-ReleaseAsset $release $expectedAsset $archive
        $checks = @(Get-Content -LiteralPath $checksumFile -Encoding ASCII |
            Where-Object { $_ -match ('(?i)^([0-9a-f]{64})\s+\*?' +
                [regex]::Escape($expectedAsset) + '$') })
        if ($checks.Count -ne 1) { throw '公開済みZIPのSHA-256検証情報がありません。' }
        $expectedHash = [regex]::Match($checks[0], '(?i)^[0-9a-f]{64}').Value
        $actualHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
        if ($expectedHash -ne $actualHash) {
            throw 'ZIPのSHA-256が一致しません。更新を中止し、既存版を維持します。'
        }
        Write-Host 'GitHub配布ZIPのSHA-256検証に成功しました。'
        Expand-Archive -LiteralPath $archive -DestinationPath $unpacked -Force
    }
    foreach ($required in @(
        'ScreenReaderAssist.exe','拡大鏡実行.bat','最新版に更新.bat',
        'Update-Magnifier.ps1','models\ppocrv6_det.onnx',
        'models\ppocrv6_rec.onnx','magnifier\DedicatedMagnifier.ps1',
        'magnifier\DedicatedMagnifier.cs','magnifier\GlobalOcrSelection.cs',
        'ResetScreen.cmd','settings.ini','version.txt'
    )) {
        if (-not (Test-Path -LiteralPath (Join-Path $unpacked $required) -PathType Leaf)) {
            throw ('必要なファイルが見つかりません：' + $required)
        }
    }
    $bundledVersion = (Get-Content -LiteralPath (Join-Path $unpacked 'version.txt') -Raw -Encoding ASCII).Trim()
    if ($bundledVersion -ne $newVersion) { throw 'ZIP内のバージョン情報が一致しません。' }

    New-Item -ItemType Directory -Path $staging -Force | Out-Null
    Copy-Item -Path (Join-Path $unpacked '*') -Destination $staging -Recurse -Force

    # Download and validate first so the user can keep using accessibility tools until ready.
    Stop-InstalledPrograms
    if (Test-Path -LiteralPath $destination) {
        $oldSettings = Join-Path $destination 'settings.ini'
        if (Test-Path -LiteralPath $oldSettings -PathType Leaf) {
            Copy-Item -LiteralPath $oldSettings -Destination (Join-Path $staging 'settings.ini') -Force
        }
        if (@(Get-InstalledProcesses).Count -gt 0) { throw '更新中にアプリが再起動されました。既存版を変更しません。' }
        Rename-Item -LiteralPath $destination -NewName (Split-Path -Leaf $backup)
        $oldRenamed = $true
    }
    Rename-Item -LiteralPath $staging -NewName $installName
    $newInstalled = $true
    Make-Shortcuts
    Write-Host '更新が完了しました。デスクトップの「日本語拡大鏡」から起動できます。'
    Write-Host ('最新版：' + $newVersion.Substring(0,12))
    if ($oldRenamed) {
        Write-Host ('万一に備えた旧版バックアップ：' + $backup)
    }
    Write-Host '拡大鏡・日本語OCR・音声読み上げを使うときはネット接続不要です。'
} catch {
    Write-Host ('更新失敗：' + $_.Exception.Message) -ForegroundColor Red
    Restore-PreviousInstallation $oldRenamed $newInstalled
    throw
} finally {
    if (Test-Path -LiteralPath $staging) {
        Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath $work) {
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}
