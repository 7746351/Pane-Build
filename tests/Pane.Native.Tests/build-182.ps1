$ErrorActionPreference='Stop'
$repo=(Resolve-Path "$PSScriptRoot/../..").Path
. "$repo/scripts/find-build-tools.ps1"
$vs=& (Find-PaneVsWhere) @('-latest','-products','*','-requires','Microsoft.VisualStudio.Component.VC.Tools.x86.x64','-property','installationPath')
Import-Module (Join-Path $vs 'Common7/Tools/Microsoft.VisualStudio.DevShell.dll')
Enter-VsDevShell -VsInstallPath $vs -SkipAutomaticLocation -DevCmdArguments '-arch=x64 -host_arch=x64' | Out-Null
$out=New-Item -ItemType Directory -Force "$repo/out/tests/182"
& cl.exe @('/nologo','/utf-8','/std:c++17','/EHsc','/W4','/WX',"$PSScriptRoot/LongShotAcquire182.cpp","/Fo$out/LongShotAcquire182.obj","/Fe$out/LongShotAcquire182.exe")
if($LASTEXITCODE){exit $LASTEXITCODE}
& "$out/LongShotAcquire182.exe"
exit $LASTEXITCODE
