param(
    [string]$Root = 'D:\相片\按日期整理',
    [string]$TestRotate = ''
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName PresentationCore
Add-Type -AssemblyName WindowsBase

[System.Windows.Forms.Application]::EnableVisualStyles()

# ================= 基础路径 =================
$AppDir = Split-Path -Parent $MyInvocation.MyCommand.Path
if ([string]::IsNullOrEmpty($AppDir)) { $AppDir = (Get-Location).Path }

# 载入 EXIF 无损旋转模块
. (Join-Path $AppDir 'ExifRotate.ps1')

$StateFile = Join-Path $AppDir 'state.json'
$LogFile   = Join-Path $AppDir 'decisions.csv'
$TrashDir  = Join-Path $AppDir '_已删除'
$ErrLog    = Join-Path $AppDir 'error.log'

$ImageExts = @('.jpg', '.jpeg', '.png', '.gif', '.webp', '.heic', '.heif', '.bmp', '.tif', '.tiff')

function Write-Err([string]$m) {
    try { Add-Content -LiteralPath $ErrLog -Value ('[{0}] {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m) -Encoding UTF8 } catch { }
}

# ================= 状态 =================
$script:decided = @{}
$script:virtual = @{}
$script:undo = New-Object System.Collections.ArrayList
$script:list = @()
$script:idx = 0
$script:imgStream = $null
$script:imgObj = $null

# ================= 图像解码（WIC，兼容 HEIC） =================
function Load-Preview {
    param([string]$path, [int]$maxW = 1500)

    $result = @{ Image = $null; Ms = $null; SrcW = 0; SrcH = 0; Error = $null }

    # 先取真实尺寸（只读头信息）
    try {
        $dec = [System.Windows.Media.Imaging.BitmapDecoder]::Create(
            (New-Object System.Uri($path)),
            [System.Windows.Media.Imaging.BitmapCreateOptions]::DelayCreation,
            [System.Windows.Media.Imaging.BitmapCacheOption]::None)
        $result.SrcW = $dec.Frames[0].PixelWidth
        $result.SrcH = $dec.Frames[0].PixelHeight
    } catch { }

    $bi = $null
    try {
        $bi = New-Object System.Windows.Media.Imaging.BitmapImage
        $bi.BeginInit()
        $bi.UriSource = New-Object System.Uri($path)
        $bi.CacheOption = [System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad
        $bi.CreateOptions = [System.Windows.Media.Imaging.BitmapCreateOptions]::IgnoreColorProfile
        if ($result.SrcW -gt $maxW) { $bi.DecodePixelWidth = $maxW }
        $bi.EndInit()
        $bi.Freeze()
    } catch {
        # 某些编码器不支持缩放解码，退回原尺寸
        try {
            $bi = New-Object System.Windows.Media.Imaging.BitmapImage
            $bi.BeginInit()
            $bi.UriSource = New-Object System.Uri($path)
            $bi.CacheOption = [System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad
            $bi.EndInit()
            $bi.Freeze()
        } catch {
            $result.Error = $_.Exception.Message
            Write-Err "decode $path :: $($_.Exception.Message)"
            return $result
        }
    }

    try {
        $enc = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
        $enc.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bi))
        $ms = New-Object System.IO.MemoryStream
        $enc.Save($ms)
        $ms.Position = 0
        $result.Image = [System.Drawing.Image]::FromStream($ms)
        $result.Ms = $ms
    } catch {
        $result.Error = $_.Exception.Message
        Write-Err "convert $path :: $($_.Exception.Message)"
    }
    return $result
}

# ================= 预览缓存 =================
$script:cache = @{}
$script:cacheOrder = New-Object System.Collections.ArrayList

function Get-CachedPreview {
    param([string]$path, [int]$maxW = 1200)

    if ($script:cache.ContainsKey($path)) {
        [void]$script:cacheOrder.Remove($path)
        [void]$script:cacheOrder.Add($path)
        return $script:cache[$path]
    }

    $res = Load-Preview -path $path -maxW $maxW
    if ($res.Image) {
        # 先按 EXIF 方向摆正，再叠加程序内的虚拟旋转
        try {
            $o = 1
            $ext = [IO.Path]::GetExtension($path).ToLower()
            if ($ext -eq '.jpg' -or $ext -eq '.jpeg') { $o = Get-FileOrientation $path }
            if ($o -gt 1) {
                $t = [Enum]::Parse([System.Drawing.RotateFlipType], (Get-OrientationTransform $o))
                $res.Image.RotateFlip($t)
            }
            $vr = 0
            if ($script:virtual.ContainsKey($path)) { $vr = [int]$script:virtual[$path] }
            $vr = (($vr % 360) + 360) % 360
            if ($vr -eq 90) { $res.Image.RotateFlip([System.Drawing.RotateFlipType]::Rotate90FlipNone) }
            elseif ($vr -eq 180) { $res.Image.RotateFlip([System.Drawing.RotateFlipType]::Rotate180FlipNone) }
            elseif ($vr -eq 270) { $res.Image.RotateFlip([System.Drawing.RotateFlipType]::Rotate270FlipNone) }
        } catch { }

        $script:cache[$path] = $res
        [void]$script:cacheOrder.Add($path)
        while ($script:cacheOrder.Count -gt 6) {
            $old = $script:cacheOrder[0]
            $script:cacheOrder.RemoveAt(0)
            if ($script:cache.ContainsKey($old)) {
                try { $script:cache[$old].Image.Dispose() } catch { }
                try { if ($script:cache[$old].Ms) { $script:cache[$old].Ms.Dispose() } } catch { }
                $script:cache.Remove($old)
            }
        }
    }
    return $res
}

# ================= 界面 =================
$fs = [System.Drawing.Font]::new('Microsoft YaHei UI', 10)
$fsBold = [System.Drawing.Font]::new('Microsoft YaHei UI', 11, [System.Drawing.FontStyle]::Bold)
$fsSmall = [System.Drawing.Font]::new('Microsoft YaHei UI', 9)
$fsMono = [System.Drawing.Font]::new('Consolas', 10)

$form = New-Object System.Windows.Forms.Form
$form.Text = '照片审阅'
$form.ClientSize = New-Object System.Drawing.Size(1240, 880)
$form.StartPosition = 'CenterScreen'
$form.MinimumSize = New-Object System.Drawing.Size(900, 640)
$form.BackColor = [System.Drawing.Color]::FromArgb(22, 24, 29)
$form.KeyPreview = $true
$form.Font = $fs

# --- 顶栏 ---
$top = New-Object System.Windows.Forms.Panel
$top.SetBounds(0, 0, 1240, 48)
$top.BackColor = [System.Drawing.Color]::FromArgb(28, 31, 37)
$top.Anchor = 'Top,Left,Right'
$form.Controls.Add($top)

$btnOpen = New-Object System.Windows.Forms.Button
$btnOpen.Text = '打开文件夹…'
$btnOpen.SetBounds(10, 9, 120, 30)
$btnOpen.FlatStyle = 'Flat'
$btnOpen.BackColor = [System.Drawing.Color]::FromArgb(52, 120, 200)
$btnOpen.ForeColor = [System.Drawing.Color]::White
$btnOpen.FlatAppearance.BorderSize = 0
$btnOpen.TabStop = $false
$top.Controls.Add($btnOpen)

$btnClean = New-Object System.Windows.Forms.Button
$btnClean.Text = '清理暂存'
$btnClean.SetBounds(140, 9, 100, 30)
$btnClean.FlatStyle = 'Flat'
$btnClean.BackColor = [System.Drawing.Color]::FromArgb(60, 66, 78)
$btnClean.ForeColor = [System.Drawing.Color]::White
$btnClean.FlatAppearance.BorderSize = 0
$btnClean.TabStop = $false
$top.Controls.Add($btnClean)

$lblRoot = New-Object System.Windows.Forms.Label
$lblRoot.SetBounds(252, 14, 970, 22)
$lblRoot.ForeColor = [System.Drawing.Color]::FromArgb(150, 158, 170)
$lblRoot.Font = $fsSmall
$lblRoot.Anchor = 'Top,Left,Right'
$lblRoot.Text = ''
$top.Controls.Add($lblRoot)

# --- 图片区 ---
$pic = New-Object System.Windows.Forms.PictureBox
$pic.SetBounds(0, 48, 1240, 656)
$pic.SizeMode = 'Zoom'
$pic.BackColor = [System.Drawing.Color]::FromArgb(14, 15, 18)
$pic.Anchor = 'Top,Bottom,Left,Right'
$form.Controls.Add($pic)

$lblEmpty = New-Object System.Windows.Forms.Label
$lblEmpty.SetBounds(0, 48, 1240, 656)
$lblEmpty.TextAlign = 'MiddleCenter'
$lblEmpty.ForeColor = [System.Drawing.Color]::FromArgb(120, 128, 140)
$lblEmpty.Font = [System.Drawing.Font]::new('Microsoft YaHei UI', 12)
$lblEmpty.Anchor = 'Top,Bottom,Left,Right'
$lblEmpty.BackColor = [System.Drawing.Color]::FromArgb(14, 15, 18)
$lblEmpty.Text = ''
$form.Controls.Add($lblEmpty)
$lblEmpty.BringToFront()

# --- 信息区 ---
$info = New-Object System.Windows.Forms.Panel
$info.SetBounds(0, 704, 1240, 76)
$info.BackColor = [System.Drawing.Color]::FromArgb(28, 31, 37)
$info.Anchor = 'Bottom,Left,Right'
$form.Controls.Add($info)

$lblName = New-Object System.Windows.Forms.Label
$lblName.SetBounds(14, 8, 900, 26)
$lblName.Font = $fsBold
$lblName.ForeColor = [System.Drawing.Color]::FromArgb(232, 236, 244)
$lblName.AutoEllipsis = $true
$info.Controls.Add($lblName)

$lblMeta = New-Object System.Windows.Forms.Label
$lblMeta.SetBounds(14, 38, 900, 24)
$lblMeta.Font = $fsSmall
$lblMeta.ForeColor = [System.Drawing.Color]::FromArgb(140, 148, 160)
$info.Controls.Add($lblMeta)

$lblStats = New-Object System.Windows.Forms.Label
$lblStats.SetBounds(920, 10, 306, 56)
$lblStats.Font = $fsSmall
$lblStats.TextAlign = 'MiddleRight'
$lblStats.ForeColor = [System.Drawing.Color]::FromArgb(180, 190, 205)
$lblStats.Anchor = 'Top,Right'
$info.Controls.Add($lblStats)

# --- 底栏 ---
$bottom = New-Object System.Windows.Forms.Panel
$bottom.SetBounds(0, 780, 1240, 62)
$bottom.BackColor = [System.Drawing.Color]::FromArgb(24, 27, 32)
$bottom.Anchor = 'Bottom,Left,Right'
$form.Controls.Add($bottom)

function New-ActionButton([string]$text, [int]$x, [int]$w, [System.Drawing.Color]$back) {
    $b = New-Object System.Windows.Forms.Button
    $b.SetBounds($x, 10, $w, 42)
    $b.Text = $text
    $b.FlatStyle = 'Flat'
    $b.BackColor = $back
    $b.ForeColor = [System.Drawing.Color]::White
    $b.FlatAppearance.BorderSize = 0
    $b.Font = [System.Drawing.Font]::new('Microsoft YaHei UI', 10, [System.Drawing.FontStyle]::Bold)
    $b.TabStop = $false
    $b.Cursor = 'Hand'
    return $b
}

$btnPrev = New-ActionButton '← 上一张' 14 110 ([System.Drawing.Color]::FromArgb(60, 66, 78))
$btnKeep = New-ActionButton '保留  (空格)' 134 180 ([System.Drawing.Color]::FromArgb(56, 142, 96))
$btnDel = New-ActionButton '删除  (Del)' 324 180 ([System.Drawing.Color]::FromArgb(190, 72, 72))
$btnUndo = New-ActionButton '撤销  (Ctrl+Z)' 514 160 ([System.Drawing.Color]::FromArgb(90, 90, 110))
$btnRotL = New-ActionButton '⟲ 左转 (Q)' 684 110 ([System.Drawing.Color]::FromArgb(70, 96, 140))
$btnRotR = New-ActionButton '⟳ 右转 (E)' 804 110 ([System.Drawing.Color]::FromArgb(70, 96, 140))
$btnQuit = New-ActionButton '退出' 1090 136 ([System.Drawing.Color]::FromArgb(50, 54, 62))
foreach ($b in @($btnPrev, $btnKeep, $btnDel, $btnUndo, $btnRotL, $btnRotR, $btnQuit)) { $bottom.Controls.Add($b) }

# ================= 逻辑 =================
function Get-Relative([string]$p) {
    if ($p.StartsWith($Root, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $p.Substring($Root.Length).TrimStart('\')
    }
    return $p
}

function Save-State {
    try {
        $arr = @()
        foreach ($k in $script:decided.Keys) { $arr += [pscustomobject]@{ p = $k; a = $script:decided[$k] } }
        $rot = @()
        foreach ($k in $script:virtual.Keys) { $rot += [pscustomobject]@{ p = $k; d = [int]$script:virtual[$k] } }
        $obj = [pscustomobject]@{ Root = $Root; Decisions = $arr; Rotations = $rot }
        $json = $obj | ConvertTo-Json -Depth 5
        [IO.File]::WriteAllText($StateFile, $json, (New-Object Text.UTF8Encoding($true)))
    } catch { Write-Err "save-state :: $($_.Exception.Message)" }
}

function Load-State {
    $script:decided = @{}
    $script:virtual = @{}
    if (-not (Test-Path -LiteralPath $StateFile)) { return }
    try {
        $obj = [IO.File]::ReadAllText($StateFile, [Text.Encoding]::UTF8) | ConvertFrom-Json
        if ($obj.Root -ne $Root) { return }
        foreach ($d in $obj.Decisions) {
            if ($d.p) { $script:decided[$d.p] = $d.a }
        }
        foreach ($r in $obj.Rotations) {
            if ($r.p) { $script:virtual[$r.p] = [int]$r.d }
        }
    } catch { Write-Err "load-state :: $($_.Exception.Message)" }
}

function Append-Log([string]$action, [string]$path) {
    try {
        $line = ('{0},"{1}","{2}"' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $action, $path)
        Add-Content -LiteralPath $LogFile -Value $line -Encoding UTF8
    } catch { }
}

function Initialize-List {
    $items = @()
    if (Test-Path -LiteralPath $Root) {
        $items = Get-ChildItem -LiteralPath $Root -File -Recurse -Force |
            Where-Object {
                $ImageExts -contains $_.Extension.ToLower() -and
                $_.FullName -notlike "*\_已删除\*" -and
                $_.FullName -notlike "*\_异常\*"
            }
        $items = $items | Sort-Object FullName
    }
    $script:list = @($items)
    $script:idx = 0
    for ($i = 0; $i -lt $script:list.Count; $i++) {
        if (-not $script:decided.ContainsKey($script:list[$i].FullName)) { $script:idx = $i; break }
        if ($i -eq $script:list.Count - 1) { $script:idx = 0 }
    }
    $lblRoot.Text = '根目录：' + $Root
    Update-Stats
}

function Update-Stats {
    $k = 0; $d = 0
    foreach ($v in $script:decided.Values) { if ($v -eq 'keep') { $k++ } elseif ($v -eq 'delete') { $d++ } }
    $lblStats.Text = ("共 {0} 张`r`n已保留 {1}    已删除 {2}" -f $script:list.Count, $k, $d)
}

function Show-Current {
    $total = $script:list.Count

    if ($total -eq 0) {
        $lblName.Text = '没有可审阅的图片'
        $lblMeta.Text = '点左上角「打开文件夹…」换一个目录'
        $pic.Image = $null
        $lblEmpty.Text = '空'
        $lblEmpty.Visible = $true
        return
    }

    if ($script:idx -lt 0) { $script:idx = 0 }
    if ($script:idx -ge $total) { $script:idx = $total - 1 }

    $f = $script:list[$script:idx]
    $rel = Get-Relative $f.FullName

    $lblName.Text = ('[{0}/{1}]  {2}' -f ($script:idx + 1), $total, $rel)

    if (-not (Test-Path -LiteralPath $f.FullName)) {
        $pic.Image = $null
        $lblEmpty.Text = '这张已经删除（在 _已删除 文件夹里可以找回）'
        $lblEmpty.Visible = $true
        $lblMeta.Text = $f.FullName
        return
    }

    $fi = Get-Item -LiteralPath $f.FullName

    $pic.Image = $null
    $lblEmpty.Text = '载入中…'
    $lblEmpty.Visible = $true
    [System.Windows.Forms.Application]::DoEvents()

    $res = Get-CachedPreview -path $f.FullName

    if ($res.Image) {
        $pic.Image = $res.Image
        $lblEmpty.Text = ''
        $lblEmpty.Visible = $false
        $dim = if ($res.SrcW -gt 0) { "{0}×{1}" -f $res.SrcW, $res.SrcH } else { '尺寸未知' }
        $lblMeta.Text = ('{0}   |   {1:N1} MB   |   {2}   |   {3}' -f $dim, ($fi.Length / 1MB), $fi.LastWriteTime.ToString('yyyy-MM-dd HH:mm'), $fi.Extension)
    } else {
        if ($res.Ms) { $res.Ms.Dispose() }
        $lblEmpty.Text = '无法预览此格式（缺少解码器），仍可选择保留或删除'
        $lblEmpty.Visible = $true
        $lblMeta.Text = ('{0:N1} MB   |   {1}   |   {2}' -f ($fi.Length / 1MB), $fi.LastWriteTime.ToString('yyyy-MM-dd HH:mm'), $fi.Extension)
    }

    $mark = ''
    if ($script:decided.ContainsKey($f.FullName)) {
        $mark = if ($script:decided[$f.FullName] -eq 'keep') { '   ← 已标记：保留' } else { '   ← 已标记：删除（实为已移入暂存）' }
    }
    if ($script:virtual.ContainsKey($f.FullName)) {
        $mark += ('   ⟳ 待应用 {0}°（仅本程序内）' -f $script:virtual[$f.FullName])
    }
    $lblName.Text = $lblName.Text + $mark
    Update-Stats
}

function Move-Next {
    if ($script:idx -lt $script:list.Count - 1) {
        $script:idx++
        Show-Current
    } else {
        [System.Windows.Forms.MessageBox]::Show('已经是最后一张了。', '提示') | Out-Null
    }
}

function Move-Prev {
    if ($script:idx -gt 0) { $script:idx--; Show-Current }
}

function Do-Keep {
    if ($script:list.Count -eq 0) { return }
    $p = $script:list[$script:idx].FullName
    if ($script:decided.ContainsKey($p) -and $script:decided[$p] -eq 'delete') { Move-Next; return }
    $script:decided[$p] = 'keep'
    $script:undo.Add([pscustomobject]@{ Path = $p; Action = 'keep'; Trash = $null })
    Append-Log 'keep' $p
    Save-State
    Move-Next
}

function Do-Delete {
    if ($script:list.Count -eq 0) { return }
    $p = $script:list[$script:idx].FullName
    if (-not (Test-Path -LiteralPath $p)) { Move-Next; return }

    if (-not (Test-Path -LiteralPath $TrashDir)) { New-Item -ItemType Directory -Path $TrashDir -Force | Out-Null }

    $src = Get-Item -LiteralPath $p
    $target = Join-Path $TrashDir $src.Name
    $i = 1
    while (Test-Path -LiteralPath $target) {
        $target = Join-Path $TrashDir ('{0}_{1}{2}' -f $src.BaseName, $i, $src.Extension)
        $i++
    }

    try {
        Move-Item -LiteralPath $p -Destination $target -Force
        $script:decided[$p] = 'delete'
        $script:undo.Add([pscustomobject]@{ Path = $p; Action = 'delete'; Trash = $target })
        Append-Log 'delete' $p
        Save-State
        Move-Next
    } catch {
        [System.Windows.Forms.MessageBox]::Show("删除失败：`r`n" + $_.Exception.Message, '错误') | Out-Null
        Write-Err "delete $p :: $($_.Exception.Message)"
    }
}

function Do-Undo {
    if ($script:undo.Count -eq 0) {
        [System.Windows.Forms.MessageBox]::Show('没有可撤销的操作。', '提示') | Out-Null
        return
    }
    $u = $script:undo[$script:undo.Count - 1]
    $script:undo.RemoveAt($script:undo.Count - 1)

    if ($u.Action -eq 'delete' -and $u.Trash -and (Test-Path -LiteralPath $u.Trash)) {
        try {
            Move-Item -LiteralPath $u.Trash -Destination $u.Path -Force
        } catch {
            [System.Windows.Forms.MessageBox]::Show("恢复失败：`r`n" + $_.Exception.Message, '错误') | Out-Null
        }
    }
    if ($script:decided.ContainsKey($u.Path)) { $script:decided.Remove($u.Path) }
    Save-State

    for ($i = 0; $i -lt $script:list.Count; $i++) {
        if ($script:list[$i].FullName -eq $u.Path) { $script:idx = $i; break }
    }
    Show-Current
}

function Do-CleanTrash {
    if (-not (Test-Path -LiteralPath $TrashDir)) {
        [System.Windows.Forms.MessageBox]::Show('暂存区是空的。', '提示') | Out-Null
        return
    }
    $items = @(Get-ChildItem -LiteralPath $TrashDir -File -Force)
    if ($items.Count -eq 0) {
        [System.Windows.Forms.MessageBox]::Show('暂存区是空的。', '提示') | Out-Null
        return
    }
    $mb = [math]::Round((($items | Measure-Object Length -Sum).Sum / 1MB), 1)
    $r = [System.Windows.Forms.MessageBox]::Show(
        ("暂存区有 {0} 个文件，共 {1} MB。`r`n`r`n要把它们全部送进回收站吗？" -f $items.Count, $mb),
        '清理暂存区', 'YesNo', 'Question')
    if ($r -ne 'Yes') { return }

    Add-Type -AssemblyName Microsoft.VisualBasic
    $ok = 0
    foreach ($it in $items) {
        try {
            [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteFile(
                $it.FullName,
                [Microsoft.VisualBasic.FileIO.UIOption]::OnlyErrorDialogs,
                [Microsoft.VisualBasic.FileIO.RecycleOption]::SendToRecycleBin)
            $ok++
        } catch { Write-Err "trash $($it.FullName) :: $($_.Exception.Message)" }
    }
    [System.Windows.Forms.MessageBox]::Show("已送回收站 $ok 个文件。", '完成') | Out-Null
}

# ================= 旋转并保存 =================
function Invoke-RotateFile {
    param([string]$path, [int]$degrees)

    $ext = ([IO.Path]::GetExtension($path)).ToLower()
    $isJpeg = ($ext -eq '.jpg' -or $ext -eq '.jpeg')
    if (-not ($isJpeg -or $ext -eq '.png' -or $ext -eq '.bmp' -or $ext -eq '.tif' -or $ext -eq '.tiff' -or $ext -eq '.gif')) {
        return 'unsupported'
    }

    $tmp = "$path.rotating.tmp"
    try {
        $fs = [IO.File]::Open($path, 'Open', 'Read', 'ReadWrite')
        try {
            $dec = [System.Windows.Media.Imaging.BitmapDecoder]::Create(
                $fs,
                [System.Windows.Media.Imaging.BitmapCreateOptions]::PreservePixelFormat,
                [System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad)
            $frame = $dec.Frames[0]

            $rot = New-Object System.Windows.Media.RotateTransform($degrees)
            $tb = New-Object System.Windows.Media.Imaging.TransformedBitmap($frame, $rot)
            $tb.Freeze()

            # 只有 JPEG 能安全携带元数据；其他格式挂元数据会让编码器报错
            $md = $null
            if ($isJpeg) {
                try {
                    if ($frame.Metadata) {
                        $md = $frame.Metadata.Clone()
                        try { $md.SetQuery('/app1/ifd/{ushort=274}', [uint16]1) } catch { }
                        if (-not $md.IsFrozen) { $md.Freeze() }
                    }
                } catch { $md = $null }
            }

            if ($isJpeg) {
                $enc = New-Object System.Windows.Media.Imaging.JpegBitmapEncoder
                $enc.QualityLevel = 96
            } elseif ($ext -eq '.png') {
                $enc = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
            } elseif ($ext -eq '.bmp') {
                $enc = New-Object System.Windows.Media.Imaging.BmpBitmapEncoder
            } elseif ($ext -eq '.gif') {
                $enc = New-Object System.Windows.Media.Imaging.GifBitmapEncoder
            } else {
                $enc = New-Object System.Windows.Media.Imaging.TiffBitmapEncoder
            }

            $saved = $false
            foreach ($useMeta in @($true, $false)) {
                $enc.Frames.Clear()
                $fr = $null
                if ($useMeta -and $md) {
                    try { $fr = [System.Windows.Media.Imaging.BitmapFrame]::Create($tb, $null, $md, $null) } catch { $fr = $null }
                }
                if (-not $fr) { $fr = [System.Windows.Media.Imaging.BitmapFrame]::Create($tb) }
                $enc.Frames.Add($fr)

                try {
                    $ofs = [IO.File]::Create($tmp)
                    try { $enc.Save($ofs) } finally { $ofs.Dispose() }
                    $saved = $true
                    break
                } catch {
                    $saved = $false
                }
            }

            if (-not $saved) { throw '所有编码方案均未成功' }
        } finally {
            $fs.Dispose()
        }

        Move-Item -LiteralPath $tmp -Destination $path -Force
        return 'ok'
    } catch {
        Write-Err "rotate $path :: $($_.Exception.Message)"
        try { if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force } } catch { }
        return ('error: ' + $_.Exception.Message)
    }
}

if ($TestRotate) {
    function _Dims([string]$p) {
        $fs = [IO.File]::Open($p, 'Open', 'Read', 'ReadWrite')
        try {
            $d = [System.Windows.Media.Imaging.BitmapDecoder]::Create($fs,
                [System.Windows.Media.Imaging.BitmapCreateOptions]::PreservePixelFormat,
                [System.Windows.Media.Imaging.BitmapCacheOption]::None)
            return ('{0}x{1}' -f $d.Frames[0].PixelWidth, $d.Frames[0].PixelHeight)
        } finally { $fs.Dispose() }
    }
    $copy = Join-Path $env:TEMP ('rot_test_' + [IO.Path]::GetFileName($TestRotate))
    Copy-Item -LiteralPath $TestRotate -Destination $copy -Force
    $before = _Dims $copy
    $sz1 = (Get-Item $copy).Length
    $r1 = Invoke-RotateFile -path $copy -degrees 90
    $after = _Dims $copy
    $sz2 = (Get-Item $copy).Length
    $r2 = Invoke-RotateFile -path $copy -degrees 270
    $back = _Dims $copy
    Write-Output ('文件      : ' + [IO.Path]::GetFileName($TestRotate))
    Write-Output ('右转返回  : ' + $r1)
    Write-Output ('旋转前    : ' + $before + '  (' + [math]::Round($sz1 / 1KB) + ' KB)')
    Write-Output ('右转后    : ' + $after + '  (' + [math]::Round($sz2 / 1KB) + ' KB)')
    Write-Output ('再左转回  : ' + $back + '   还原=' + ($back -eq $before))
    Remove-Item -LiteralPath $copy -Force -ErrorAction SilentlyContinue
    exit 0
}

function Drop-Cache([string]$path) {
    if ($script:cache.ContainsKey($path)) {
        try { $script:cache[$path].Image.Dispose() } catch { }
        try { if ($script:cache[$path].Ms) { $script:cache[$path].Ms.Dispose() } } catch { }
        $script:cache.Remove($path)
        [void]$script:cacheOrder.Remove($path)
    }
}

function Add-VirtualRotation([string]$p, [int]$deg) {
    $v = 0
    if ($script:virtual.ContainsKey($p)) { $v = [int]$script:virtual[$p] }
    $nv = ((($v + $deg) % 360) + 360) % 360
    if ($nv -eq 0) { $script:virtual.Remove($p) } else { $script:virtual[$p] = $nv }
    Save-State
}

function Do-Rotate([int]$deg) {
    if ($script:list.Count -eq 0) { return }
    $p = $script:list[$script:idx].FullName
    if (-not (Test-Path -LiteralPath $p)) { return }

    $ext = [IO.Path]::GetExtension($p).ToLower()
    $note = ''

    if ($ext -eq '.jpg' -or $ext -eq '.jpeg') {
        # 首选：改 EXIF 方向标记，像素零改动
        $cur = Get-FileOrientation $p
        $new = Compose-Orientation -cur $cur -deg $deg
        $r = Set-JpegOrientation -path $p -value $new

        if ($r -eq 'patched' -or $r -eq 'added' -or $r -eq 'new') {
            $note = '✔ 无损旋转（写入 EXIF 方向标记，未重编码）'
        } else {
            Add-VirtualRotation $p $deg
            $note = '⚠ EXIF 写入失败，改为记录式旋转（仅本程序内生效）'
            Write-Err "exif-rotate $p :: $r"
        }
    }
    elseif ($ext -eq '.png' -or $ext -eq '.bmp' -or $ext -eq '.tif' -or $ext -eq '.tiff') {
        # 这些格式是无损压缩，重新编码不丢画质
        $r = Invoke-RotateFile -path $p -degrees $deg
        if ($r -eq 'ok') {
            if ($script:virtual.ContainsKey($p)) { $script:virtual.Remove($p); Save-State }
            $note = '✔ 已旋转保存（无损格式，无画质损失）'
        } else {
            Add-VirtualRotation $p $deg
            $note = '⚠ 保存失败，改为记录式旋转（仅本程序内生效）'
            Write-Err "physical-rotate $p :: $r"
        }
    }
    else {
        # HEIC / WebP / DNG / GIF：没有可用编码器，只记录不写盘
        Add-VirtualRotation $p $deg
        $note = '⚠ 已记录旋转（' + $ext + ' 无法写入，仅本程序内生效）'
    }

    Drop-Cache $p
    Show-Current
    $lblMeta.Text = $lblMeta.Text + '   |   ' + $note
}

# ================= 事件 =================
$btnPrev.Add_Click({ Move-Prev })
$btnKeep.Add_Click({ Do-Keep })
$btnDel.Add_Click({ Do-Delete })
$btnUndo.Add_Click({ Do-Undo })
$btnRotL.Add_Click({ Do-Rotate -90 })
$btnRotR.Add_Click({ Do-Rotate 90 })
$btnQuit.Add_Click({ $form.Close() })
$btnClean.Add_Click({ Do-CleanTrash })

$btnOpen.Add_Click({
    $dlg = New-Object System.Windows.Forms.FolderBrowserDialog
    $dlg.Description = '选择要审阅的图片文件夹'
    $dlg.SelectedPath = $Root
    if ($dlg.ShowDialog() -eq 'OK') {
        $script:Root = $dlg.SelectedPath
        Initialize-List
        Show-Current
    }
})

$form.Add_KeyDown({
    param($s, $e)

    if ($e.Control -and $e.KeyCode -eq 'Z') { Do-Undo; $e.Handled = $true; return }

    switch ($e.KeyCode) {
        'Left'      { Move-Prev }
        'PageUp'    { Move-Prev }
        'Right'     { Move-Next }
        'PageDown'  { Move-Next }
        'Space'     { Do-Keep }
        'Delete'    { Do-Delete }
        'D'         { Do-Delete }
        'Q'         { Do-Rotate -90 }
        'E'         { Do-Rotate 90 }
        'Escape'    { $form.Close() }
    }
    $e.Handled = $true
})

$form.Add_FormClosing({
    Save-State
    foreach ($k in @($script:cache.Keys)) {
        try { $script:cache[$k].Image.Dispose() } catch { }
        try { if ($script:cache[$k].Ms) { $script:cache[$k].Ms.Dispose() } } catch { }
    }
    $script:cache.Clear()
})

$form.Add_Shown({
    Load-State
    Initialize-List
    Show-Current
    $form.Activate()
})

try {
    [System.Windows.Forms.Application]::Run($form)
} catch {
    Write-Err "fatal :: $($_.Exception.Message)"
    [System.Windows.Forms.MessageBox]::Show($_.Exception.Message, '程序异常') | Out-Null
}
