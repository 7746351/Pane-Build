param([Parameter(Mandatory=$true)][string]$Source,[Parameter(Mandatory=$true)][string]$Output,[Parameter(Mandatory=$true)][string]$Version,[string]$Date=(Get-Date -Format 'yyyy-MM-dd'))
$ErrorActionPreference='Stop'
# 先全部校验，再写生成目录；源文件永不改写。
$notes=@();$versions=@{}
foreach($file in Get-ChildItem -LiteralPath $Source -Filter '*.json' -File){
    try {
        $note=Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
        $next=$file.Name -eq 'next.json'
        if($next -and $note.PSObject.Properties.Name -contains 'version'){throw 'next.json 不能带 version'}
        if($note.PSObject.Properties.Name -contains 'notice' -and $note.notice -isnot [string]){throw 'notice 必须是字符串'}
        if($null -eq $note.items -or $note.items -isnot [Array]){throw 'items 必须是数组'}
        foreach($item in $note.items){
            if($item.kind -cnotin @('new','improved','fixed')){throw '无效 kind'}
            if($item.text -isnot [string] -or [string]::IsNullOrWhiteSpace($item.text)){throw 'text 不能为空'}
        }
        if($next){
            if($note.items.Count -eq 0){continue}
            $note | Add-Member -NotePropertyName version -NotePropertyValue $Version
            $note | Add-Member -NotePropertyName date -NotePropertyValue $Date -Force
        }
        if($note.version -notmatch '^\d+\.\d+\.\d+(\.\d+)?$'){throw '无效 version'}
        $v=[version]$note.version
        $key='{0}.{1}.{2}.{3}' -f $v.Major,$v.Minor,$v.Build,[Math]::Max(0,$v.Revision)
        if($versions.ContainsKey($key)){throw "重复版本，与 $($versions[$key]) 冲突"}
        $versions[$key]=$file.Name
        $notes+=,$note
    }catch{throw "$($file.Name): $($_.Exception.Message)"}
}
New-Item -ItemType Directory -Path $Output -Force | Out-Null
# 单个汇总文件避免增量构建残留旧 next 版本。
[IO.File]::WriteAllText((Join-Path $Output 'catalog.json'),(ConvertTo-Json -InputObject @($notes) -Depth 8),[Text.UTF8Encoding]::new($false))
$current=$notes | Where-Object { [version]$_.version -eq [version]$Version } | Select-Object -First 1
$blocks = @()
$banner = "docs/images/release/v$Version.png"
if (Test-Path -LiteralPath (Join-Path $PSScriptRoot "../public/$banner") -PathType Leaf) {
    $blocks += '<p align="center"><img src="https://raw.githubusercontent.com/LBEILC/Pane/v{0}/{1}" alt="Pane {0}" width="720"></p>' -f $Version, $banner
}
if (![string]::IsNullOrWhiteSpace($current.notice)) {
    $blocks += "> [!IMPORTANT]`n> " + ($current.notice -replace '\r\n?|\n', "`n> ")
}

$titles = [ordered]@{ new = '新增'; improved = '改进'; fixed = '修复' }
foreach ($kind in $titles.Keys) {
    $highlights = @()
    $others = @()
    foreach ($item in $current.items) {
        if ($item.kind -ne $kind) { continue }
        if ([object]::Equals($item.highlight, $true)) {
            $highlights += '- ' + $item.text
        } else {
            $others += '- ' + $item.text
        }
    }
    $lines = $highlights + $others
    if ($lines.Count) {
        $blocks += "## $($titles[$kind])`n`n" + ($lines -join "`n")
    }
}

$footer = @'
## 下载与校验

<details>
<summary><b>下载哪个文件</b></summary>

| 文件 | 说明 |
|---|---|
| `Pane-Setup-{V}.exe` | **安装包（推荐）**：只装给当前用户，不需要管理员权限；已安装的 Pane 会在后台自动更新 |
| `Pane-Portable-{V}.zip` | **便携版**：解压到单独的文件夹即可使用，数据存在程序旁边的 `data` 文件夹中，不自动更新 |
| `Pane-Patch-*.zip`、`Pane-Manifest-{V}.json` | 软件内增量更新使用，不需要手动下载 |
| `SHA256SUMS.txt` | 以上文件的 SHA-256 校验值 |

安装包没有代码签名，Windows SmartScreen 拦截时，点击「更多信息 → 仍要运行」。完整说明见 [README](https://github.com/LBEILC/Pane#安装)

</details>

<details>
<summary><b>校验文件</b></summary>

在下载目录中运行下面的命令，结果与 `SHA256SUMS.txt` 中对应的一行一致即可：

```powershell
Get-FileHash .\Pane-Setup-{V}.exe -Algorithm SHA256
```

</details>

GitHub 下载较慢时，已有 Mirror酱 CDK 可以 [前往 Mirror酱 高速下载](https://mirrorchyan.com/zh/get-start?source=Pane)；Pane 云会员可以在 [官网](https://pane.lubeiluchen.com/#download) 高速下载 · QQ 交流群 [1131911368](https://qm.qq.com/q/x1BlWfEO2e)
'@
$blocks += $footer.Replace('{V}', $Version)
$markdown = (($blocks -join "`n`n") -replace '\r\n?', "`n") + "`n"
[IO.File]::WriteAllText((Join-Path $Output 'release-notes.md'), $markdown, [Text.UTF8Encoding]::new($false))
