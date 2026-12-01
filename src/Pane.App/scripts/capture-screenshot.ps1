param(
    [ValidateSet('jit','aot')][string]$Mode='jit',
    [ValidateSet('Light','Dark')][string]$Theme='Dark',
    [string[]]$States=@('idle','select','marks','picked','text','mosaic','edge','pin','pin-menu'),
    [string]$BinDir=''
)
# 截图界面的设计核对（设计负责人，2026-11-27）：演示模式、隔离数据目录，用原型画的假屏幕代替真实冻结画面，
# 每个状态打开一次截图层（或贴图），程序自己截一张主显示器后退出。截图层会盖满主显示器约 2 秒、不抢前台。
# 假屏幕由 Edge 无头模式渲染 prototype/screenshot.html?s=screen（2560 × 1440）；输出在 docs/research/refs/011/screenshot-*.png。
. "$PSScriptRoot/common.ps1"
$repo=Split-Path (Split-Path $root -Parent) -Parent
$out=Join-Path $repo 'docs/research/refs/011';New-Item -ItemType Directory -Force $out|Out-Null
if($BinDir){$env:PANE_BIN_DIR=$BinDir}

# ---- 假屏幕 ----
$screen=Join-Path $out 'screenshot-screen.png';$layout=[IO.Path]::ChangeExtension($screen,'.json')
$page=Join-Path $repo 'prototype/screenshot.html'
if(!(Test-Path -LiteralPath $screen) -or (Get-Item -LiteralPath $page).LastWriteTime -gt (Get-Item -LiteralPath $screen).LastWriteTime){
    $edge=@("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe","$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe")|Where-Object {Test-Path -LiteralPath $_}|Select-Object -First 1
    if(!$edge){throw '没有找到 Edge，无法渲染假屏幕'}
    $profile=Join-Path $out 'screenshot-edge-profile'
    $url=([Uri]$page).AbsoluteUri+'?s=screen'
    $common=@('--headless=new','--disable-gpu','--hide-scrollbars','--no-first-run',"--user-data-dir=$profile",'--force-device-scale-factor=2','--window-size=1280,720','--virtual-time-budget=3000')
    $p=Start-Process -FilePath $edge -ArgumentList ($common+@("--screenshot=$screen",$url)) -PassThru -Wait -WindowStyle Hidden
    if($p.ExitCode -ne 0 -or !(Test-Path -LiteralPath $screen)){throw '假屏幕渲染失败'}
    $dom=Join-Path $out 'screenshot-dom.html'
    $p=Start-Process -FilePath $edge -ArgumentList ($common+@('--dump-dom',$url)) -PassThru -Wait -WindowStyle Hidden -RedirectStandardOutput $dom -RedirectStandardError (Join-Path $out 'screenshot-dom.log')
    $text=[IO.File]::ReadAllText($dom)
    if($text -notmatch '<pre id="snap-rects"[^>]*>([^<]*)</pre>'){throw '没有取到假屏幕的窗口矩形'}
    [IO.File]::WriteAllText($layout,[Net.WebUtility]::HtmlDecode($Matches[1]))
}

# ---- 逐个状态 ----
foreach($state in @($States|ForEach-Object {$_ -split ','}|Where-Object {$_})){
    $prefix=Join-Path $out ("screenshot-$Mode-$Theme-$state-"+[Guid]::NewGuid().ToString('N'))
    $shot=Join-Path $out "screenshot-$Mode-$Theme-$state.png"
    Remove-Item -LiteralPath $shot -ErrorAction SilentlyContinue
    $settings=@{PANE_THEME=$Theme;PANE_WALLPAPER=([Uri](Join-Path $repo 'prototype/wallpapers/shapes.svg')).AbsoluteUri;PANE_DESIGN_OPEN='screenshot';PANE_DESIGN_SCREENSHOT=$state;PANE_DESIGN_SCREEN=$screen;PANE_DESIGN_SHOT=$shot}
    $old=@{};$process=$null
    try {
        foreach($key in $settings.Keys){$old[$key]=[Environment]::GetEnvironmentVariable($key);[Environment]::SetEnvironmentVariable($key,$settings[$key])}
        $process=Start-Pane $Mode $prefix $true
        Wait-Ready $process $prefix 'ready' 60
        Wait-Ready $process $prefix 'screenshot-shot' 40
        [IO.File]::WriteAllText("$prefix.exit",'')
        if(!$process.WaitForExit(15000)){throw '程序没有按时退出'}
        Write-Host "$state -> $shot"
    } finally {
        foreach($key in $old.Keys){[Environment]::SetEnvironmentVariable($key,$old[$key])}
        if($process -and !$process.HasExited){$process.Kill();$process.WaitForExit(5000)|Out-Null}
        Get-ChildItem -LiteralPath $out -Filter ((Split-Path $prefix -Leaf)+'*')|ForEach-Object {Remove-LinkSafeTree $_.FullName}
    }
}
