$ErrorActionPreference = 'Stop'
try {
    $session = (Get-Process -Id $PID).SessionId
    $script = Join-Path $PSScriptRoot 'magnifier\DedicatedMagnifier.ps1'
    $existing = Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.SessionId -eq $session -and $_.CommandLine -and $_.CommandLine.IndexOf($script,[StringComparison]::OrdinalIgnoreCase) -ge 0 }
    foreach ($name in @('ScreenReaderAssist','VoiceInput')) {
        if ($name -eq 'VoiceInput' -and (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'dictation-integrated.txt'))) { continue }
        $exe = Join-Path $PSScriptRoot ($name + '.exe')
        if (!(Get-Process -Name $name -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $session -and $_.Path -eq $exe })) {
            Start-Process -FilePath $exe -WorkingDirectory $PSScriptRoot
        }
    }
    if (!$existing) {
        Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -WindowStyle Hidden -ArgumentList ('-NoProfile -STA -ExecutionPolicy Bypass -File "' + $script + '"')
    }
} catch {
    Add-Type -AssemblyName System.Windows.Forms
    [void][Windows.Forms.MessageBox]::Show($_.Exception.Message,'支援ツールの起動に失敗しました')
    throw
}
