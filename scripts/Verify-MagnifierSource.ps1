#Requires -Version 5.1
# Run in 64-bit Windows PowerShell 5.1. Includes a real WinForms window test and simulated input dispatch.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$source=Join-Path $root 'prototypes/Win11MagnifierBase'
$viewer=Get-ChildItem -LiteralPath $source -File -Recurse -Filter 'DedicatedMagnifier.cs' |
    Select-Object -First 1
if(-not $viewer) {throw 'Magnifier source does not exist'}
$mouse=Join-Path $viewer.DirectoryName 'GlobalOcrSelection.cs'
if(-not (Test-Path -LiteralPath $mouse)){throw 'Magnifier mouse selection source missing'}

$refs=@()
foreach($name in @('System.Windows.Forms','System.Drawing','System.Speech',
                   'UIAutomationClient','UIAutomationTypes','WindowsBase')) {
    Add-Type -AssemblyName $name -ErrorAction Stop
    $assembly=[AppDomain]::CurrentDomain.GetAssemblies() |
      Where-Object { $_.GetName().Name -eq $name } | Select-Object -First 1
    if(-not $assembly -or -not $assembly.Location){throw ('Missing assembly '+$name)}
    $refs += $assembly.Location
}
Add-Type -Path @($viewer.FullName,$mouse,(Join-Path $PSScriptRoot 'HoverRegression.cs')) -ReferencedAssemblies $refs -ErrorAction Stop
$compiled=[AppDomain]::CurrentDomain.GetAssemblies() |
    ForEach-Object { $_.GetType('Win11Magnifier.GlobalOcrSelection',$false) } |
    Where-Object { $null -ne $_ } | Select-Object -First 1
if(-not $compiled){throw 'Magnifier hook type was not compiled'}
$gesture=[AppDomain]::CurrentDomain.GetAssemblies() |
    ForEach-Object { $_.GetType('Win11Magnifier.MagnifierGestureMath',$false) } |
    Where-Object { $null -ne $_ } | Select-Object -First 1
if(-not $gesture){throw 'Magnifier gesture math was not compiled'}
$method=$gesture.GetMethod('HorizontalSteps',[System.Reflection.BindingFlags]'Static,NonPublic')
if(-not $method){throw 'Horizontal drag thresholds cannot be tested'}
foreach($case in @(
    @{ pixels=23; expected=0 },
    @{ pixels=24; expected=1 },
    @{ pixels=72; expected=3 },
    @{ pixels=-48; expected=-2 },
    @{ pixels=-23; expected=0 }
)) {
    $actual=[int]$method.Invoke($null,@([int]$case.pixels))
    if($actual -ne $case.expected) {
        throw "Incorrect horizontal gesture at $($case.pixels) px: $actual (expected $($case.expected))"
    }
}
$second=$gesture.GetMethod('IsSecondClick',[System.Reflection.BindingFlags]'Static,NonPublic')
if(-not $second){throw 'Double-click accessibility tolerance test function is missing'}
$systemSize=[System.Drawing.Size]::new(4,4)
foreach($case in @(
    @{ms=420;dx=18;dy=-15;result=$true},
    @{ms=420;dx=19;dy=0;result=$false},
    @{ms=501;dx=0;dy=0;result=$false},
    @{ms=0;dx=0;dy=0;result=$true},
    @{ms=-1;dx=0;dy=0;result=$false}
)) {
    $got=[bool]$second.Invoke($null,@(
        [int]$case.ms,[int]$case.dx,[int]$case.dy,500,$systemSize))
    if($got -ne $case.result){
        throw ("Unexpected double-click behavior: time=$($case.ms), dx=$($case.dx), dy=$($case.dy)")
    }
}
Write-Host 'PASS: Japanese magnifier double-click accepts 18px hand drift but rejects late/unrelated clicks.'
$viewer=[AppDomain]::CurrentDomain.GetAssemblies() |
    ForEach-Object { $_.GetType('Win11Magnifier.DedicatedViewer',$false) } |
    Where-Object { $null -ne $_ } | Select-Object -First 1
if(-not $viewer.GetMethod('ForwardPreviewMouse',[System.Reflection.BindingFlags]'Instance,NonPublic')) {
    throw 'Magnifier mouse gestures are not connected to global hook'
}
$policy=$compiled.GetMethod('ShouldBeginAltSelection',[System.Reflection.BindingFlags]'Static,NonPublic')
if(-not $policy) {throw 'Global Alt selection compatibility policy missing'}
foreach($case in @(
    @{msg=0x0204;alt=$true;ctrl=$false;win=$false;left=$false;expect=$true},
    @{msg=0x0201;alt=$true;ctrl=$false;win=$false;left=$false;expect=$false},
    @{msg=0x0201;alt=$true;ctrl=$false;win=$false;left=$true;expect=$true},
    @{msg=0x0204;alt=$true;ctrl=$true;win=$false;left=$false;expect=$false},
    @{msg=0x0204;alt=$true;ctrl=$false;win=$true;left=$false;expect=$false},
    @{msg=0x0204;alt=$false;ctrl=$false;win=$false;left=$false;expect=$false},
    @{msg=0x0202;alt=$true;ctrl=$false;win=$false;left=$true;expect=$false}
)) {
    $actual=[bool]$policy.Invoke($null,@([int]$case.msg,[bool]$case.alt,[bool]$case.ctrl,[bool]$case.win,[bool]$case.left))
    if($actual -ne $case.expect) {throw 'Alt-mouse compatibility policy regression'}
}
Write-Host 'PASS: Alt+right works, Alt+left opt-in; Ctrl/Win/ordinary mouse ignored.'
Write-Host 'PASS: Japanese magnifier Alt+right selection and global preview gesture hook compile.'
# Compile is not a visual verification; enforce the code-level accessibility contract.
$viewerSource=[IO.File]::ReadAllText((Join-Path (Split-Path -Parent $mouse) 'DedicatedMagnifier.cs'))
$mouseSource=[IO.File]::ReadAllText($mouse)
if($viewerSource -notmatch 'StyleAccessibleButton\(button\)' -or
   $viewerSource -notmatch 'StyleAccessibleButton\(b\)' -or
   $viewerSource -notmatch 'Color.FromArgb\(255, 224, 47\)' -or
   $viewerSource -notmatch 'Font\("Meiryo", 21f, FontStyle.Bold\)' -or
   $viewerSource -notmatch 'altLeftEnabled = false' -or
   $viewerSource -notmatch 'globalOcr.AllowAltLeft = altLeftEnabled') {
    throw 'Accessible pressed/focus button styling or safe Alt-left initialization missing'
}
$startCount=([regex]::Matches($mouseSource,[regex]::Escape('refreshTimer.Start();'))).Count
if($startCount -ne 1) {throw 'Idle selection timer regression: unexpected active refresh count'}
Write-Host 'PASS: yellow press/focus, bold Japanese controls, Alt-left opt-in, and idle-timer restraint.'
# Edge drawer geometry tests do not need real screens or mouse injection.
$drawerType=[AppDomain]::CurrentDomain.GetAssemblies() |
    ForEach-Object { $_.GetType('Win11Magnifier.DrawerMath',$false) } |
    Where-Object { $null -ne $_ } | Select-Object -First 1
if(-not $drawerType) {throw 'Missing edge drawer geometry policy'}
$flags=[System.Reflection.BindingFlags]'Static,NonPublic'
$reveal=$drawerType.GetMethod('RevealSide',$flags)
$target=$drawerType.GetMethod('Target',$flags)
$approach=$drawerType.GetMethod('Approach',$flags)
if(-not $reveal -or -not $target -or -not $approach) {throw 'Incomplete edge drawer geometry API'}
$client=[System.Drawing.Rectangle]::new(-1920,0,1920,1080)
$leftScreen=$client
$desktop=[System.Drawing.Rectangle]::new(-1920,0,5760,1080)
$rightClient=[System.Drawing.Rectangle]::new(1920,0,1920,1080)
$rightScreen=$rightClient
$centerScreen=[System.Drawing.Rectangle]::new(0,0,1920,1080)
$checks=@(
    @{p=[System.Drawing.Point]::new(-1918,550);c=$client;s=$leftScreen;held=$false;want='Left'},
    @{p=[System.Drawing.Point]::new(-1000,4);c=$client;s=$leftScreen;held=$false;want='Top'},
    @{p=[System.Drawing.Point]::new(3835,550);c=$rightClient;s=$rightScreen;held=$false;want='Right'},
    @{p=[System.Drawing.Point]::new(3000,7);c=$rightClient;s=$rightScreen;held=$false;want='Top'},
    @{p=[System.Drawing.Point]::new(-1919,550);c=$client;s=$leftScreen;held=$true;want='None'},
    @{p=[System.Drawing.Point]::new(-900,500);c=$client;s=$leftScreen;held=$false;want='None'},
    @{p=[System.Drawing.Point]::new(-1921,500);c=$client;s=$leftScreen;held=$false;want='None'},
    @{p=[System.Drawing.Point]::new(1923,500);c=$rightClient;s=$rightScreen;held=$false;want='None'},
    @{p=[System.Drawing.Point]::new(2,500);c=$centerScreen;s=$centerScreen;held=$false;want='None'},
    @{p=[System.Drawing.Point]::new(1917,500);c=$centerScreen;s=$centerScreen;held=$false;want='None'},
    @{p=[System.Drawing.Point]::new(1000,2);c=$centerScreen;s=$centerScreen;held=$false;want='Top'}
)
foreach($case in $checks) {
    $side=$reveal.Invoke($null,@($case.p,$case.c,$case.s,$desktop,[bool]$case.held))
    if($side.ToString() -ne $case.want) {
        throw ('Edge drawer mismatch: got '+$side+' expected '+$case.want)
    }
}
$sideType=[AppDomain]::CurrentDomain.GetAssemblies() |
    ForEach-Object { $_.GetType('Win11Magnifier.DrawerSide',$false) } |
    Where-Object { $null -ne $_ } | Select-Object -First 1
$size=[System.Drawing.Size]::new(1920,1080)
$panel=[System.Drawing.Size]::new(1020,249)
foreach($check in @(
    @{name='Left';open=$false;x=-1020},
    @{name='Left';open=$true;x=0},
    @{name='Right';open=$false;x=1920},
    @{name='Right';open=$true;x=900}
)) {
    $side=[Enum]::Parse($sideType,$check.name)
    $point=$target.Invoke($null,@($size,$panel,$side,540,[bool]$check.open))
    if($point.X -ne $check.x) {throw 'Incorrect off-screen drawer slide position'}
}
$top=[Enum]::Parse($sideType,'Top')
$hidden=$target.Invoke($null,@($size,$panel,$top,950,$false))
$shown=$target.Invoke($null,@($size,$panel,$top,950,$true))
if($hidden.Y -ne -249 -or $shown.Y -ne 0) {throw 'Top drawer did not slide vertically'}
if([int]$approach.Invoke($null,@(-200,0)) -le -200) {throw 'Drawer animation did not advance'}
if([int]$approach.Invoke($null,@(0,0)) -ne 0) {throw 'Drawer animation never settled'}
$close=$drawerType.GetMethod('ShouldClose',$flags)
if(-not $close) {throw 'Drawer auto-hide policy missing'}
foreach($case in @(
    @{now=1499;last=1000;held=$false;menu=$false;expected=$false},
    @{now=1500;last=1000;held=$false;menu=$false;expected=$true},
    @{now=2500;last=1000;held=$true;menu=$false;expected=$false},
    @{now=2500;last=1000;held=$false;menu=$true;expected=$false}
)) {
    $result=[bool]$close.Invoke($null,@([int]$case.now,[int]$case.last,[bool]$case.held,[bool]$case.menu))
    if($result -ne $case.expected){throw 'Drawer hide grace or interaction suppression regression'}
}
$retain=$drawerType.GetMethod('RetainForInteraction',$flags)
if(-not $retain) {throw 'Drawer interaction retention policy missing'}
foreach($case in @(
    @{held=$false;menu=$false;text=$false;keyboard=$false;focused=$true;large=$false;want=$false},
    @{held=$true;menu=$false;text=$false;keyboard=$false;focused=$false;large=$false;want=$true},
    @{held=$false;menu=$true;text=$false;keyboard=$false;focused=$false;large=$false;want=$true},
    @{held=$false;menu=$false;text=$true;keyboard=$false;focused=$false;large=$false;want=$true},
    @{held=$false;menu=$false;text=$false;keyboard=$true;focused=$true;large=$false;want=$true},
    @{held=$false;menu=$false;text=$false;keyboard=$true;focused=$false;large=$false;want=$false},
    @{held=$false;menu=$false;text=$false;keyboard=$false;focused=$false;large=$true;want=$true}
)) {
    $got=[bool]$retain.Invoke($null,@(
        [bool]$case.held,[bool]$case.menu,[bool]$case.text,
        [bool]$case.keyboard,[bool]$case.focused,[bool]$case.large))
    if($got -ne $case.want) {throw 'Drawer stuck-open or active-input hiding regression'}
}
Write-Host 'PASS: ordinary mouse button focus does not stick drawer; keyboard, text, menus retain it.'
# The 500ms countdown must reset while a form control remains focused.
# Otherwise pressing Tab or editing the speech field hides the UI underneath users.
if($viewerSource -notmatch 'controlDrawer.ContainsFocus' -or
   $viewerSource -notmatch 'lastDrawerInteraction = now;' -or
   $viewerSource -notmatch 'displaySelector.DroppedDown') {
    throw 'Drawer must stay shown while controls are focused or a dropdown is open'
}
Write-Host 'PASS: drawer stays visible during keyboard focus and text entry.'
Write-Host 'PASS: drawer closes after 500 ms; active drag and open menus prevent accidental hiding.'
# Mouse pointer near a desktop seam must not trigger the side drawer.
$wideClient=[System.Drawing.Rectangle]::new(0,0,1920,1080)
$seamPointer=[System.Drawing.Point]::new(1918,480)
$seam=$reveal.Invoke($null,@($seamPointer,$wideClient,$centerScreen,$desktop,$false))
if($seam.ToString() -ne 'None') {throw 'Interior display seam activated side drawer'}
# A real WinForms drawer and message dispatch test follows the geometry tests.
Write-Host 'PASS: left/right/top reveal, negative monitor coordinates, drag suppression, hide and slide math.'
Write-Host 'PASS: 24px horizontal steps, negative drag direction and edge thresholds verified.'

Write-Host ('PASS: hover, drawer and Windows UI/input regressions: ' + [Win11Magnifier.DrawerRegression]::Run())

# Public publisher/library samples are downloaded only by CI, never
# shipped or saved by the application. No full text in public logs.
$samples=@(
  'https://www.kodomo.go.jp/jcl/e/section2/img/image02_30.jpg',
  'https://tezukaosamu.net/en/manga/img/m0469/m0469_01.jpg'
)
$detect=$compiled.GetMethod('FindPageBubbles',[Reflection.BindingFlags]'Static,NonPublic')
$reader=Join-Path $root 'publish/ScreenReaderAssist.exe'
if(-not(Test-Path -LiteralPath $reader)){return}
function Invoke-MangaWorker([Drawing.Bitmap]$image) {
  $memory=[IO.MemoryStream]::new()
  try {
    $image.Save($memory,[Drawing.Imaging.ImageFormat]::Png)
    $base64=[Convert]::ToBase64String($memory.ToArray())
    $start=[Diagnostics.ProcessStartInfo]::new($reader,'--manga-ocr')
    $start.UseShellExecute=$false
    $start.CreateNoWindow=$true
    $start.RedirectStandardInput=$true
    $start.RedirectStandardOutput=$true
    $start.StandardOutputEncoding=[Text.Encoding]::UTF8
    $proc=[Diagnostics.Process]::Start($start)
    try {
      $output=$proc.StandardOutput.ReadToEndAsync()
      $proc.StandardInput.Write($base64); $proc.StandardInput.Close()
      if(-not $proc.WaitForExit(30000)){$proc.Kill();throw 'OCR worker timeout'}
      return @{text=$output.GetAwaiter().GetResult();code=$proc.ExitCode}
    } finally {$proc.Dispose()}
  } finally {$memory.Dispose()}
}
$known=[Drawing.Bitmap]::new(950,250,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g=[Drawing.Graphics]::FromImage($known)
$font=[Drawing.Font]::new('Yu Gothic',36,[Drawing.FontStyle]::Bold)
try {
  $g.Clear([Drawing.Color]::White)
  $g.DrawString('あら、プレゼントが届いています。',$font,[Drawing.Brushes]::Black,24,42)
  $g.DrawString('有用なものだといいですね。',$font,[Drawing.Brushes]::Black,24,132)
  $check=Invoke-MangaWorker $known
  if($check.code -ne 0 -or ($check.text -replace '\s','') -ne 'あら、プレゼントが届いています。有用なものだといいですね。'){throw ("Bundled manga worker known text mismatch: exit="+$check.code+" chars="+$check.text.Length)}
  Write-Host 'PASS: bundled manga worker recognized the known Japanese image exactly.'
}finally{$font.Dispose();$g.Dispose();$known.Dispose()}
# Real Japanese vertical glyphs, not just rectangle geometry.
$vertical=[Drawing.Bitmap]::new(135,380,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
$vg=[Drawing.Graphics]::FromImage($vertical)
$vf=[Drawing.Font]::new('Yu Gothic',27,[Drawing.FontStyle]::Bold)
try {
  $vg.Clear([Drawing.Color]::White)
  $chars='周囲からの視線'.ToCharArray()
  for($i=0;$i -lt $chars.Length;$i++){
    $vg.DrawString([string]$chars[$i],$vf,[Drawing.Brushes]::Black,45,8+48*$i)
  }
  $answer=Invoke-MangaWorker $vertical
  if($answer.code -ne 0 -or ($answer.text -replace '\s','') -ne '周囲からの視線'){throw "Vertical Japanese OCR mismatch: exit=$($answer.code) chars=$($answer.text.Length)"}
  Write-Host 'PASS: vertical Japanese sentence recognized exactly.'
}finally{$vf.Dispose();$vg.Dispose();$vertical.Dispose()}
# Two columns in the Japanese right-to-left order, with a panel border.
$multi=[Drawing.Bitmap]::new(260,380,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
$mg=[Drawing.Graphics]::FromImage($multi)
$mf=[Drawing.Font]::new('Yu Gothic',27,[Drawing.FontStyle]::Bold)
try {
  $mg.Clear([Drawing.Color]::White)
  $mg.DrawRectangle([Drawing.Pens]::Black,5,5,249,369)
  $right='周囲からの'.ToCharArray()
  $left='視線'.ToCharArray()
  for($i=0;$i -lt $right.Length;$i++){ $mg.DrawString([string]$right[$i],$mf,[Drawing.Brushes]::Black,165,15+48*$i) }
  for($i=0;$i -lt $left.Length;$i++){ $mg.DrawString([string]$left[$i],$mf,[Drawing.Brushes]::Black,75,15+48*$i) }
  $answer=Invoke-MangaWorker $multi
  if($answer.code -ne 0 -or ($answer.text -replace '\s','') -ne '周囲からの視線'){throw "Two-column manga OCR mismatch: exit=$($answer.code) chars=$($answer.text.Length)"}
  Write-Host 'PASS: two vertical columns in right-to-left order.'
}finally{$mf.Dispose();$mg.Dispose();$multi.Dispose()}
# Three columns with unequal heights, touched from either edge of a balloon.
$three=[Drawing.Bitmap]::new(550,570,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
$tg=[Drawing.Graphics]::FromImage($three)
$tf=[Drawing.Font]::new('Yu Gothic',27,[Drawing.FontStyle]::Bold)
try {
  $tg.Clear([Drawing.Color]::White)
  $tg.DrawRectangle([Drawing.Pens]::Black,5,5,339,359)
  $texts=@('周囲からの','視線','言葉')
  for($col=0;$col -lt 3;$col++){
    $chars=$texts[$col].ToCharArray()
    for($i=0;$i -lt $chars.Length;$i++){ $tg.DrawString([string]$chars[$i],$tf,[Drawing.Brushes]::Black,255-105*$col,15+48*$i) }
  }
  $bubbleMethod=$compiled.GetMethod('FindMangaBubble',[Reflection.BindingFlags]'Static,NonPublic')
  foreach($x in @(35,145,270)){
    $box=$bubbleMethod.Invoke($null,@($three,[Drawing.Point]::new($x,110)))
    if($box.Width -lt 300){throw 'Balloon lost a column depending on tap position'}
  }
  $crop=$three.Clone($box,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
  try {$answer=Invoke-MangaWorker $crop}finally{$crop.Dispose()}
  if($answer.code -ne 0 -or ($answer.text -replace '\s','') -ne '周囲からの視線言葉'){throw "Three-column OCR mismatch: exit=$($answer.code) chars=$($answer.text.Length)"}
  Write-Host 'PASS: all three vertical columns in right-to-left order and same balloon from all tap positions.'
}finally{$tf.Dispose();$tg.Dispose();$three.Dispose()}
$touchType=[AppDomain]::CurrentDomain.GetAssemblies() | ForEach-Object { $_.GetType('Win11Magnifier.PreviewDragInput',$false) } | Where-Object { $_ } | Select-Object -First 1
$tapMethod=$touchType.GetMethod('IsTouchTap',[Reflection.BindingFlags]'Static,NonPublic')
if(-not $tapMethod.Invoke($null,@([Drawing.Point]::new(-1200,500),[Drawing.Point]::new(-1170,520)))){throw 'Touch tap drift or negative monitor coordinate rejected'}
if($tapMethod.Invoke($null,@([Drawing.Point]::new(100,100),[Drawing.Point]::new(150,100)))){throw 'Touch drag misclassified as tap'}
Write-Host 'PASS: touch tap tolerance on negative-coordinate monitor and drag rejection.'
# Reuse the same OCR process for alternating writing directions.
$serverStart=[Diagnostics.ProcessStartInfo]::new($reader,'--manga-ocr-server')
$serverStart.UseShellExecute=$false
$serverStart.CreateNoWindow=$true
$serverStart.RedirectStandardInput=$true
$serverStart.RedirectStandardOutput=$true
$serverStart.StandardOutputEncoding=[Text.Encoding]::UTF8
$server=[Diagnostics.Process]::Start($serverStart)
$serverFont=[Drawing.Font]::new('Yu Gothic',27,[Drawing.FontStyle]::Bold)
try {
  foreach($direction in @('vertical','horizontal','vertical')){
    $image=[Drawing.Bitmap]::new(420,380,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics=[Drawing.Graphics]::FromImage($image)
    $memory=[IO.MemoryStream]::new()
    try{
      $graphics.Clear([Drawing.Color]::White)
      $phrase='周囲からの視線'
      if($direction -eq 'vertical'){
        $chars=$phrase.ToCharArray()
        for($i=0;$i -lt $chars.Length;$i++){$graphics.DrawString([string]$chars[$i],$serverFont,[Drawing.Brushes]::Black,180,8+48*$i)}
      }else{
        $phrase='あら、プレゼントが届いています。'
        $image.Dispose();$graphics.Dispose()
        $image=[Drawing.Bitmap]::new(950,250,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $graphics=[Drawing.Graphics]::FromImage($image);$graphics.Clear([Drawing.Color]::White)
        $hf=[Drawing.Font]::new('Yu Gothic',36,[Drawing.FontStyle]::Bold)
        try{$graphics.DrawString($phrase,$hf,[Drawing.Brushes]::Black,24,42)}finally{$hf.Dispose()}
      }
      $image.Save($memory,[Drawing.Imaging.ImageFormat]::Png)
      $clock=[Diagnostics.Stopwatch]::StartNew()
      $response=$server.StandardOutput.ReadLineAsync()
      $server.StandardInput.WriteLine([Convert]::ToBase64String($memory.ToArray()))
      $server.StandardInput.Flush()
      if(-not $response.Wait(30000)){throw 'Persistent OCR timeout'}
      if(-not $response.Result.StartsWith('OK:')){throw 'Persistent OCR protocol failure'}
      $actual=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($response.Result.Substring(3)))
      if(($actual -replace '\s','') -ne $phrase){throw "Persistent OCR mismatch in $direction (synthetic fixture): $actual"}
      Write-Host ("PASS: persistent OCR $direction, elapsed milliseconds="+$clock.ElapsedMilliseconds)
    }finally{$memory.Dispose();$graphics.Dispose();$image.Dispose()}
  }
  $server.StandardInput.Close()
  if(-not $server.WaitForExit(5000)){throw 'Persistent OCR did not terminate on pipe close'}
}finally{if(-not $server.HasExited){$server.Kill()};$server.Dispose();$serverFont.Dispose()}
# A stair-step balloon: the high right column and lower left columns
# share one interior; unrelated ink in both rectangular cutouts must disappear.
$step=[Drawing.Bitmap]::new(650,650,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
$sg=[Drawing.Graphics]::FromImage($step)
$sf=[Drawing.Font]::new('Yu Gothic',27,[Drawing.FontStyle]::Bold)
try {
  $sg.Clear([Drawing.Color]::White)
  $points=[Drawing.Point[]]@(
    [Drawing.Point]::new(330,30),[Drawing.Point]::new(440,30),
    [Drawing.Point]::new(440,230),[Drawing.Point]::new(320,230),
    [Drawing.Point]::new(320,480),[Drawing.Point]::new(60,480),
    [Drawing.Point]::new(60,180),[Drawing.Point]::new(330,180))
  $sg.DrawPolygon([Drawing.Pens]::Black,$points)
  $sg.FillRectangle([Drawing.Brushes]::Black,90,65,120,45)
  $sg.FillRectangle([Drawing.Brushes]::Black,355,300,70,60)
  $texts=@('くそ','なんか','弱点とか','ないのかな')
  $xs=@(355,245,155,75)
  for($col=0;$col -lt $texts.Count;$col++){
    $chars=$texts[$col].ToCharArray()
    $startY=if($col -eq 0){55}else{195}
    for($i=0;$i -lt $chars.Length;$i++){
      $sg.DrawString([string]$chars[$i],$sf,[Drawing.Brushes]::Black,$xs[$col],$startY+48*$i)
    }
  }
  $cropMethod=$compiled.GetMethod('CropMangaBubble',[Reflection.BindingFlags]'Static,NonPublic')
  foreach($pt in @([Drawing.Point]::new(420,100),[Drawing.Point]::new(100,420))){
    $argsCrop=@($step,$pt,[Drawing.Rectangle]::Empty)
    $masked=$cropMethod.Invoke($null,$argsCrop)
    $region=$argsCrop[2]
    if($null -eq $masked){throw 'Stepped balloon was not detected'}
    try{
      foreach($outside in @([Drawing.Point]::new(150,80),[Drawing.Point]::new(380,320))){
        $pixel=$masked.GetPixel($outside.X-$region.X,$outside.Y-$region.Y)
        if($pixel.R -ne 255){throw 'Ink outside stepped balloon leaked into OCR'}
      }
      $answer=Invoke-MangaWorker $masked
      if($answer.code -ne 0 -or ($answer.text -replace '\s','') -ne 'くそなんか弱点とかないのかな'){throw ("Stepped balloon OCR mismatch (synthetic): "+$answer.text)}
    }finally{$masked.Dispose()}
  }
  Write-Host 'PASS: stepped balloon masks exterior ink, all four columns read in order from either end.'
}finally{$sf.Dispose();$sg.Dispose();$step.Dispose()}
$successfulDownloads=0
foreach($url in $samples){
  $tmp=Join-Path $env:RUNNER_TEMP ([guid]::NewGuid().ToString()+'.jpg')
  try {
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $tmp -TimeoutSec 30
    $successfulDownloads++
    $original=[Drawing.Bitmap]::new($tmp)
    try {
      $bmp=[Drawing.Bitmap]::new($original.Width,$original.Height,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
      $g=[Drawing.Graphics]::FromImage($bmp)
      try { $g.DrawImageUnscaled($original,0,0) } finally { $g.Dispose() }
      try {
        $regions=$detect.Invoke($null,@($bmp))
        Write-Host ("Manga sample: "+$url+" candidates="+$regions.Count)
        $read=0
        foreach($region in ($regions | Select-Object -First 20)){
          $crop=$bmp.Clone($region,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
          $memory=[IO.MemoryStream]::new()
          try {
            $crop.Save($memory,[Drawing.Imaging.ImageFormat]::Png)
            $base64=[Convert]::ToBase64String($memory.ToArray())
            $answer=Invoke-MangaWorker $crop
            $result=$answer.text; $workerExit=$answer.code
            Write-Host ("Manga crop worker exit="+$workerExit+" characters="+$result.Length)
            if($workerExit -eq 0 -and -not [string]::IsNullOrWhiteSpace(($result -join ''))){$read++}
          } finally {$crop.Dispose();$memory.Dispose()}
        }
        Write-Host ("OCR non-empty regions (up to 20): "+$read+"; this does not certify transcription accuracy.")
      } finally {$bmp.Dispose()}
    } finally {$original.Dispose()}
  } catch { Write-Warning ("Manga sample unavailable or evaluation failed: "+$_.Exception.Message) }
  finally { Remove-Item -LiteralPath $tmp -ErrorAction SilentlyContinue }
}
Write-Host ("Manga samples downloaded: "+$successfulDownloads)
