param([ValidateSet('jit','aot')][string]$Mode='jit',[switch]$HiddenChild,[string]$Result)
$ErrorActionPreference='Stop'
$repo=(Resolve-Path "$PSScriptRoot/../..").Path
Add-Type -Path "$repo/experiments/027-idle/HiddenDesktop.cs"
if(!$HiddenChild){
    $out=New-Item -ItemType Directory -Force -Path "$repo/out/recent-drag"
    $run=New-Item -ItemType Directory -Path (Join-Path $out.FullName ([Guid]::NewGuid().ToString('N')))
    $resultFile=Join-Path $run.FullName 'result.txt'
    $arguments=@('-NoProfile','-STA','-File',$PSCommandPath,'-Mode',$Mode,'-HiddenChild','-Result',$resultFile)
    try {
        $code=[HiddenDesktop027]::Run((Get-Command powershell.exe).Source,$arguments,$repo,45000)
        if(Test-Path -LiteralPath $resultFile){Get-Content -LiteralPath $resultFile}
        if($code){throw "Hidden probe exit $code"}
    } finally {
        . "$repo/scripts/remove-tree.ps1"
        if($run.Parent.FullName -eq $out.FullName){Remove-LinkSafeTree $run.FullName}
    }
    return
}
[HiddenDesktop027]::Require()
Add-Type -AssemblyName System.Windows.Forms
Add-Type -Name DragReceiver178 -Namespace PaneTest -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")]
public static extern bool ShowWindow(System.IntPtr window, int command);
'@
. "$repo/src/Pane.App/scripts/common.ps1"
$prefix=Join-Path (Split-Path $Result -Parent) 'panel'
$receiver=New-Object Windows.Forms.Form
$receiver.StartPosition='Manual'
$receiver.SetBounds(30,30,560,360)
$receiver.AllowDrop=$true
$receiver.Add_DragEnter({param($s,$e) if($e.Data.GetDataPresent([Windows.Forms.DataFormats]::FileDrop)){$e.Effect='Copy'}})
$script:received=$false
$receiver.Add_DragDrop({param($s,$e)
    $paths=$e.Data.GetData([Windows.Forms.DataFormats]::FileDrop)
    $script:received=$paths.Count -eq 1 -and $paths[0] -eq $fixture
})
$process=$null
try {
    $receiver.Show()
    [void][PaneTest.DragReceiver178]::ShowWindow($receiver.Handle,5)
    $env:PANE_DRAG_TEST_RECEIVER=$receiver.Handle.ToInt64().ToString()
    $env:PANE_VERIFY='1'
    $env:PANE_BIN_DIR=Join-Path $repo 'src/Pane.App/bin'
    $data=New-Item -ItemType Directory -Path ($prefix+'-data')
    $fixture=Join-Path $data.FullName 'drag-fixture.txt'
    [IO.File]::WriteAllText($fixture,'178')
    $process=Start-Pane $Mode $prefix $true $data.FullName
    $limit=[DateTime]::UtcNow.AddSeconds(25)
    while(!(Test-Path -LiteralPath "$prefix.ready")){
        if(Test-Path -LiteralPath "$prefix.error"){throw 'App initialization error'}
        if($process.HasExited -or [DateTime]::UtcNow -gt $limit){throw 'App initialization timeout'}
        [Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 20
    }
    [IO.File]::WriteAllText("$prefix.recent-drag-probe",'')
    $limit=[DateTime]::UtcNow.AddSeconds(12)
    while(!(Test-Path -LiteralPath "$prefix.recent-drag-result")){
        if(Test-Path -LiteralPath "$prefix.error"){throw [IO.File]::ReadAllText("$prefix.error")}
        if($process.HasExited -or [DateTime]::UtcNow -gt $limit){throw 'No probe result'}
        [Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 20
    }
    $line=[IO.File]::ReadAllText("$prefix.recent-drag-result")
    if($line -notmatch 'covered=True beforeHit=input dragHit=receiver hiddenHit=receiver faded=0/0 typed=True'){
        throw "Unexpected host state: $line"
    }
    [IO.File]::WriteAllText($Result,"$Mode $line CF_HDROP=$script:received")
} catch {
    [IO.File]::WriteAllText($Result,"$Mode probe failed: "+$_.Exception.Message.Replace($repo,'<repo>').Replace($env:USERPROFILE,'<profile>'))
    throw
} finally {
    try {Stop-Pane $process $prefix} finally {$receiver.Dispose()}
}
