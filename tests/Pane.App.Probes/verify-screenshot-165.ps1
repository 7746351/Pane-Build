param([Parameter(Mandatory=$true)][string]$Executable,[switch]$Memory,[switch]$Inside)
$ErrorActionPreference='Stop'
$repo=(Resolve-Path "$PSScriptRoot/../..").Path
Add-Type -Path "$repo/experiments/027-idle/HiddenDesktop.cs"
if(!$Inside) {
    $binary=(Resolve-Path -LiteralPath $Executable).Path
    $arguments=@('-NoProfile','-ExecutionPolicy','Bypass','-File',$PSCommandPath,'-Executable',$binary,'-Inside')
    if($Memory){$arguments+='-Memory'}
    exit [HiddenDesktop027]::Run((Get-Command powershell.exe).Source,$arguments,$repo,90000)
}
[HiddenDesktop027]::Require()
. "$repo/src/Pane.App/scripts/common.ps1"
$out=New-Item -ItemType Directory -Force "$repo/.codex-runs/165"
$prefix=Join-Path $out.FullName ([Guid]::NewGuid().ToString('N'))
$env:PANE_RESULT=$prefix
$env:PANE_INSTANCE=$prefix
$env:PANE_DATA_DIR="$prefix-data"
$env:PANE_DEMO='1'
$env:PANE_VERIFY='1'
if($Memory){$env:PANE_DEMO='0';$env:PANE_OBSERVE='1';$env:PANE_DEV_HOTKEYS='launcher=Ctrl+Alt+Shift+L;clipboard=Ctrl+Alt+Shift+C'}
$process=Start-Process -FilePath $Executable -PassThru -WindowStyle Hidden
try {
    Wait-Ready $process $prefix
    if($Memory) {
        Start-Sleep -Seconds 10
        $process.Refresh()
        "observe=1 $Executable workingMiB=$($process.WorkingSet64/1MB) privateMiB=$($process.PrivateMemorySize64/1MB)" |
            Out-File -Append -Encoding utf8 "$out/idle.txt"
        Stop-Pane $process $prefix
    } else {
        [IO.File]::WriteAllText("$prefix.screenshot-test",'')
        if(!$process.WaitForExit(40000)){throw '截图验证超时'}
        if($process.ExitCode){throw "截图验证退出码 $($process.ExitCode)"}
    }
} finally {
    if(!$process.HasExited){Stop-Pane $process $prefix}
    $process.Dispose()
}
