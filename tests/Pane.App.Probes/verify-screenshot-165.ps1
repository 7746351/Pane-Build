param([Parameter(Mandatory=$true)][string]$Executable,[switch]$Memory,[switch]$PinDrag,
    [Alias('165','-165')][switch]$Engine,[Alias('166','-166')][switch]$HostCases,
    [Alias('171','-171')][switch]$Commands,[Alias('173','-173')][switch]$Hotkeys,
    [Alias('174','-174')][switch]$Phase2,[Alias('175','-175')][switch]$Pins,[Alias('176','-176')][switch]$LongShot,[Alias('177','-177')][switch]$Record,
    [Alias('182','-182')][switch]$LongShotBrowser,
    [switch]$RecordWgc,[switch]$RecordPerformance,[switch]$RecordOffscreen,[switch]$VisibleFixture,[switch]$Inside)
$ErrorActionPreference='Stop'
$repo=(Resolve-Path "$PSScriptRoot/../..").Path
if($Commands){
    # 启动器命令在独立的搜索测试项目中验证，沿用假索引和执行器。
    & dotnet.exe @('run','--project',"$repo/tests/Pane.Launcher.Tests",'-c','Release','--','--171')
    exit $LASTEXITCODE
}
Add-Type -Path "$repo/experiments/027-idle/HiddenDesktop.cs"
if($VisibleFixture -and !$Pins){throw '可见夹具仅用于实时贴图'}
if($RecordOffscreen -and !($RecordWgc -or $RecordPerformance)){throw '屏幕外窗口仅用于窗口录制探针'}
if(!$Inside -and !$VisibleFixture -and !$RecordOffscreen -and !$LongShotBrowser) {
    $binary=(Resolve-Path -LiteralPath $Executable).Path
    $arguments=@('-NoProfile','-ExecutionPolicy','Bypass','-File',$PSCommandPath,'-Executable',$binary,'-Inside')
    if($Memory){$arguments+='-Memory'}
    if($PinDrag){$arguments+='-PinDrag'}
    if($Pins){$arguments+='-Pins'}
    if($Record){$arguments+='-Record'}
    if($RecordWgc){$arguments+='-RecordWgc'}
    if($RecordPerformance){$arguments+='-RecordPerformance'}
    if($Phase2){$arguments+='-Phase2'}
    if($LongShot){$arguments+='-LongShot'}
    if($Engine){$arguments+='-Engine'}
    if($HostCases){$arguments+='-HostCases'}
    if($Hotkeys){$arguments+='-Hotkeys'}
    exit [HiddenDesktop027]::Run((Get-Command powershell.exe).Source,$arguments,$repo,180000)
}
if($VisibleFixture){$env:PANE_VERIFY_LIVE_PIXELS='1'}elseif(!$RecordOffscreen -and !$LongShotBrowser){[HiddenDesktop027]::Require()}
. "$repo/src/Pane.App/scripts/common.ps1"
$out=New-Item -ItemType Directory -Force "$repo/.codex-runs/165"
$prefix=Join-Path $out.FullName ([Guid]::NewGuid().ToString('N'))
$env:PANE_RESULT=$prefix
$env:PANE_INSTANCE=$prefix
$env:PANE_DATA_DIR="$prefix-data"
$env:PANE_DEMO='1'
$env:PANE_VERIFY='1'
$env:PANE_VERIFY_SCREENSHOT_SUITE=if($Engine){'165'}elseif($HostCases){'166'}elseif($Hotkeys){'173'}else{$null}
if($LongShotBrowser){
    & powershell.exe @('-NoProfile','-ExecutionPolicy','Bypass','-File',"$repo/tests/Pane.Native.Tests/build-182.ps1")
    if($LASTEXITCODE){throw '长截图原生帧读取用例失败'}
    # 复用应用发布时已经还原的 WebView2 SDK；夹具使用独立的浏览器数据目录。
    $assets=Get-Content -Raw "$repo/src/Pane.App/obj/project.assets.json" | ConvertFrom-Json
    $package=$assets.libraries.psobject.Properties | Where-Object Name -like 'Microsoft.Web.WebView2/*' | Select-Object -First 1
    $sdk=$assets.packageFolders.psobject.Properties.Name | ForEach-Object {Join-Path $_ $package.Value.path} | Where-Object {Test-Path $_} | Select-Object -First 1
    $core=Join-Path $sdk 'lib/net462/Microsoft.Web.WebView2.Core.dll'
    [void][Reflection.Assembly]::LoadFrom($core)
    Add-Type -Path "$PSScriptRoot/LongShotBrowserSource.cs" -ReferencedAssemblies System.Drawing,System.Windows.Forms,$core
    $env:PANE_VERIFY_BROWSER_WINDOW=[LongShotBrowserSource]::Start("$prefix-web",(Join-Path $sdk 'runtimes/win-x64/native')).ToInt64().ToString()
    $env:PANE_VERIFY_BROWSER_RENDERER=[LongShotBrowserSource]::Renderer
}
if($LongShot){
    [HiddenDesktop027]::Require()
    Add-Type -Path "$PSScriptRoot/LongShotSource.cs" -ReferencedAssemblies System.Drawing,System.Windows.Forms
    $env:PANE_VERIFY_LONG_WINDOW=[LongShotSource]::Start("$prefix-page.png").ToInt64().ToString()
}
if($Record -or $RecordWgc -or $RecordPerformance){
    if($RecordOffscreen){$env:PANE_RECORD_OFFSCREEN='1'}else{[HiddenDesktop027]::Require()}
    $env:PANE_VERIFY_SCREENSHOT_SUITE=if($RecordPerformance){'177-perf'}elseif($RecordWgc){'177-wgc'}else{'177'}
    if($RecordPerformance){
        Add-Type -Path "$PSScriptRoot/RecordTimerSource.cs" -ReferencedAssemblies System.Drawing,System.Windows.Forms
        $env:PANE_RECORD_TIMER=[RecordTimerSource]::Start([bool]$RecordOffscreen).ToInt64().ToString()
    }
}
if($Pins){
    Add-Type -Path "$PSScriptRoot/LivePinSource.cs" -ReferencedAssemblies System.Drawing,System.Windows.Forms
    $env:PANE_VERIFY_LIVE_SOURCE=[LivePinSource]::Start().ToInt64().ToString()
}
if($PinDrag){$env:PANE_VERIFY_PIN_MOVE='1'}
if($Phase2){
    Add-Type -AssemblyName System.Drawing
    $sample=[Drawing.Bitmap]::new(1920,1080)
    $graphics=[Drawing.Graphics]::FromImage($sample)
    $font=[Drawing.Font]::new('Microsoft YaHei UI',32,[Drawing.GraphicsUnit]::Pixel)
    try {
        $graphics.Clear([Drawing.Color]::White)
        $graphics.DrawString('截图测试',$font,[Drawing.Brushes]::Black,40,30)
        $graphics.DrawString('Hello Pane',$font,[Drawing.Brushes]::Black,40,90)
        $sample.Save("$prefix-ocr.png",[Drawing.Imaging.ImageFormat]::Png)
    } finally { $font.Dispose(); $graphics.Dispose(); $sample.Dispose() }
    $env:PANE_VERIFY_SCREENSHOT_174="$prefix-ocr.png"
}
if($Memory){$env:PANE_DEMO='0';$env:PANE_OBSERVE='1';$env:PANE_DEV_HOTKEYS='launcher=Ctrl+Alt+Shift+L;clipboard=Ctrl+Alt+Shift+C'}
$process=$null
try {
    $process=Start-Process -FilePath $Executable -PassThru -WindowStyle Hidden
    Wait-Ready $process $prefix
    if($Memory) {
        Start-Sleep -Seconds 10
        $process.Refresh()
        "observe=1 $Executable workingMiB=$($process.WorkingSet64/1MB) privateMiB=$($process.PrivateMemorySize64/1MB)" |
            Out-File -Append -Encoding utf8 "$out/idle.txt"
        Stop-Pane $process $prefix
    } else {
        [IO.File]::WriteAllText("$prefix.screenshot-test",'')
        $timeout=if($RecordPerformance){140000}elseif($Record){90000}else{40000}
        if(!$process.WaitForExit($timeout)){throw '截图验证超时'}
        if($process.ExitCode){throw "截图验证退出码 $($process.ExitCode)"}
        if($Phase2 -and !(Select-String -LiteralPath "$prefix.screenshot-result" -Pattern '^PASS screenshot-174$' -Quiet)){throw '截图二期验证失败'}
        if($Pins -and !(Select-String -LiteralPath "$prefix.screenshot-result" -Pattern '^PASS screenshot-175$' -Quiet)){throw '贴图进阶验证失败'}
        if($LongShot -and !(Select-String -LiteralPath "$prefix.screenshot-result" -Pattern '^PASS screenshot-176$' -Quiet)){throw '长截图验证失败'}
        if($LongShotBrowser -and !(Select-String -LiteralPath "$prefix.screenshot-result" -Pattern '^PASS screenshot-182$' -Quiet)){throw '浏览器长截图验证失败'}
        if($PinDrag -and !(Select-String -LiteralPath "$prefix.screenshot-result" -Pattern '^PASS pin-drag$' -Quiet)){throw "贴图拖动验证断言失败"}
    }
} finally {
    if($LongShotBrowser){[LongShotBrowserSource]::Stop()}
    if($RecordPerformance){[RecordTimerSource]::Stop()}
    if($process){
        if(!$process.HasExited){Stop-Pane $process $prefix}
        $process.Dispose()
    }
}
