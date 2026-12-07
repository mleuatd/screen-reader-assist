# Windows PowerShell 5.1 only. Offline Japanese OCR using Windows.Media.Ocr.
# Input: Base64 PNG over stdin. Output: UTF-8 text over stdout.
# No image or transcription files, cloud connections or clipboard access.
param([int]$HoverX=-1,[int]$HoverY=-1)
$ErrorActionPreference = 'Stop'
[Console]::InputEncoding=[Text.Encoding]::UTF8
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
try {
    Add-Type -AssemblyName System.Runtime.WindowsRuntime
    $null = [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType = WindowsRuntime]
    $null = [Windows.Foundation.IAsyncOperation`1, Windows.Foundation, ContentType = WindowsRuntime]
    $null = [Windows.Graphics.Imaging.SoftwareBitmap, Windows.Foundation, ContentType = WindowsRuntime]
    $null = [Windows.Graphics.Imaging.BitmapDecoder, Windows.Foundation, ContentType = WindowsRuntime]
    $null = [Windows.Storage.Streams.RandomAccessStream, Windows.Storage.Streams, ContentType = WindowsRuntime]

    # Japanese OCR language resources are required, not merely a Japanese UI.
    $installed = @([Windows.Media.Ocr.OcrEngine]::AvailableRecognizerLanguages)
    $japanese = @($installed | Where-Object { $_.LanguageTag -match '^ja($|-)' })
    if ($japanese.Count -eq 0) {
        throw '日本語OCRがありません。Windowsの「設定 → 時刻と言語 → 言語と地域」で日本語の言語機能（OCR）を追加してください。'
    }
    $ocr = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage('ja-JP')
    if ($null -eq $ocr) { throw '日本語OCRエンジンを初期化できません。' }

    $awaiter = [WindowsRuntimeSystemExtensions].GetMember('GetAwaiter') |
        Where-Object { $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' } |
        Select-Object -First 1
    if ($null -eq $awaiter) { throw 'Windows Runtime OCRの非同期処理を初期化できません。' }
    function AwaitWinRT($AsyncOperation, $ResultType) {
        $method = $awaiter.MakeGenericMethod($ResultType)
        $method.Invoke($null, @($AsyncOperation)).GetResult()
    }
    $inputData=[Console]::In.ReadToEnd()
    if([string]::IsNullOrWhiteSpace($inputData)){throw 'OCRの画像がありません。'}
    $bytes=[Convert]::FromBase64String($inputData)
    $stream = [IO.MemoryStream]::new($bytes,$false)
    $random = $null
    $bitmap = $null
    try {
        $random = [IO.WindowsRuntimeStreamExtensions]::AsRandomAccessStream($stream)
        $decoder = AwaitWinRT ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($random)) ([Windows.Graphics.Imaging.BitmapDecoder])
        $bitmap = AwaitWinRT ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
        $result = AwaitWinRT ($ocr.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult])
        if ($HoverX -ge 0 -and $HoverY -ge 0) {
            # Prefer the line nearest the pointer, not unrelated nearby text.
            $best=$null; $bestDistance=24.0
            foreach($line in $result.Lines) {
                foreach($word in $line.Words) {
                    $r=$word.BoundingRect
                    $dx=[Math]::Max(0.0,[Math]::Max($r.X-$HoverX,$HoverX-($r.X+$r.Width)))
                    $dy=[Math]::Max(0.0,[Math]::Max($r.Y-$HoverY,$HoverY-($r.Y+$r.Height)))
                    $distance=[Math]::Sqrt($dx*$dx+$dy*$dy)
                    if($distance -lt $bestDistance) {$best=$line; $bestDistance=$distance}
                }
            }
            $text=if($null -ne $best){$best.Text.Trim()}else{''}
        } else {
            $text = (($result.Lines | ForEach-Object { $_.Text }) -join "`n").Trim()
        }
        [Console]::Out.Write($text)
    }
    finally {
        if ($null -ne $bitmap) { $bitmap.Dispose() }
        if ($null -ne $random) { $random.Dispose() }
        if ($null -ne $stream) { $stream.Dispose() }
        [Array]::Clear($bytes,0,$bytes.Length)
    }
    exit 0
}
catch {
    [Console]::Error.Write($_.Exception.Message)
    exit 1
}
