# 照片审阅 PhotoTriage

逐张看大图，决定**保留**还是**删除**。为"舍不得删、又用不上"的照片清理场景写的。

Python + Tkinter，单文件 exe，绿色免安装。

---

## 功能

- **大图浏览**：自适应窗口缩放，最近 6 张缓存，来回翻是秒开的
- **一键决策**：`空格` 保留，`Del` 删除，`Ctrl+Z` 撤销
- **删除可逆**：删除只是移动到 `<根目录>\_已删除\`，随时撤销；确认无误后再一键送进回收站
- **断点续审**：每做一次决定就落盘，下次打开自动从第一张未处理的继续
- **旋转**：`Q` / `E` 左右转 90°，自动保存
  - JPEG 走 EXIF 方向标记，**零画质损失**
  - PNG / BMP / TIFF 物理旋转，这些格式本身无损
  - HEIC / WebP / DNG / GIF 只能记录式旋转（见下方说明）
- **纯本地**：不联网、不上传，所有文件都在本地处理

---

## 下载使用

到 [Releases](../../releases) 下载，解压即用。

| 文件 | 架构 | HEIC 支持 | 说明 |
|---|---|---|---|
| `PhotoTriage-x64.exe` | 64 位 | ✅ 支持 | 推荐，绝大多数电脑用这个 |
| `PhotoTriage-x86.exe` | 32 位 | ❌ 不支持 | 给 32 位系统 / 老机器用 |

> 两个 exe 都**不需要安装 Python**，双击就能跑。
>
> **32 位版为什么不支持 HEIC**：解码 HEIC 依赖 `pillow-heif`，而它只发布 64 位预编译包，32 位环境装不上。32 位版打开 HEIC 会提示"缺少解码器"，此时仍可以保留或删除，只是看不了图。

首次运行会弹出文件夹选择框；之后每次打开会自动回到上次审阅的目录（记录在 `state.json` 里）。
也可以把路径作为参数传给 exe：`PhotoTriage-x64.exe "D:\照片"`。

---

## 从源码运行

### 1. 安装 Python

需要 **Python 3.9+**（开发与测试用的是 3.15）。

<https://www.python.org/downloads/>

安装时勾选 **Add Python to PATH**。

### 2. 安装依赖（重要）

```bash
pip install -r requirements.txt
```

三个依赖分别负责：

| 包 | 作用 | 是否必需 |
|---|---|---|
| `Pillow` | 图像解码 / 缩放 / 旋转 | 必需 |
| `piexif` | 读写 JPEG 的 EXIF 方向标记（无损旋转的关键） | 必需 |
| `pillow-heif` | HEIC / HEIF 解码 | 可选，且**只有 64 位有轮子** |

如果只想要核心功能、或者用的是 32 位 Python：

```bash
pip install Pillow piexif
```

缺少 `piexif` 时，JPEG 旋转会退化为"记录式旋转"（只在程序内生效），不会报错。
缺少 `pillow-heif` 时，HEIC 无法预览，其他格式不受影响。

### 3. 启动

```bash
python PhotoTriage.py
# 或者指定目录
python PhotoTriage.py "D:\相片\按日期整理"
```

也可以作为模块运行：

```bash
set PYTHONPATH=src
python -m phototriage
```

---

## 操作

| 动作 | 按钮 | 快捷键 |
|---|---|---|
| 保留，看下一张 | 保留 | `空格` |
| 删除（移入暂存区） | 删除 | `Del` 或 `D` |
| 上一张 | ← 上一张 | `←` / `PageUp` |
| 下一张 | 下一张 → | `→` / `PageDown` |
| 撤销上一步 | 撤销 | `Ctrl+Z` |
| 左转 90° | ⟲ 左转 | `Q` |
| 右转 90° | ⟳ 右转 | `E` |
| 退出 | 退出 | `Esc` |

---

## 目录与文件

程序是绿色版，所有状态都写在 **exe 所在目录**（源码运行时写在当前工作目录）：

| 文件 | 内容 |
|---|---|
| `state.json` | 已处理清单 + 记录式旋转，用于断点续审 |
| `decisions.csv` | 每次操作的追加日志，含时间戳 |
| `error.log` | 出错时的记录 |

删除的照片进入 `<根目录>\_已删除\`，不会立刻消失。点顶部「清理暂存」才会送进 Windows 回收站。

换一个文件夹审阅时，如果 `state.json` 里记录的是别的根目录，会自动忽略，不会串味。

---

## 旋转是怎么做到无损的

### JPEG：只改 2 个字节

照片里有个 `Orientation` 标签（值 1–8，表示"应该怎么摆"）。程序只改写这个标签，
**一个像素都不动、不重新编码**，所以画质零损失，文件大小几乎不变。

| 情况 | 处理 |
|---|---|
| 已有方向标签 | 改写那 2 个字节 |
| 完全没有 EXIF | 新建一个最小 EXIF 段 |
| 有 EXIF 但没这个标签 | 在现有结构里插入条目，并同步修正偏移 |

写入后会立即读回校验，不一致就不落盘。

> 前提是查看软件认这个标签。Windows 照片、资源管理器、手机相册、主流网站都认；
> 少数老软件会忽略，那种情况需要物理旋转。可以自己先转一张，用系统看图确认。

### PNG / BMP / TIFF：物理旋转

这三种格式的压缩本身是无损的，重新编码不会丢失任何信息，直接转像素。

### HEIC / WebP / DNG / GIF：记录式旋转

这几个格式在纯 Python 环境里没有可靠的写回方案（HEIC 需要 HEVC 编码器，
DNG 是相机原始数据）。程序会把旋转角度记在 `state.json` 里，
**本程序内**按旋转后的样子显示，文件名旁标注 `⟳ 待应用 90°`。

**注意：这种旋转不会写进文件**，Windows 照片和其他软件仍显示原方向。
要用到别处，需要先转成 JPG。

---

## 支持的格式

| 格式 | 预览 | 无损旋转 | 说明 |
|---|---|---|---|
| JPG / JPEG | ✅ | ✅ EXIF | 主力格式 |
| PNG | ✅ | ✅ 物理 | |
| BMP / TIFF | ✅ | ✅ 物理 | |
| GIF | ✅ | ⚠ 记录式 | 物理旋转会丢动画 |
| WebP | ✅ | ⚠ 记录式 | |
| HEIC / HEIF | ✅ 64 位 / ❌ 32 位 | ⚠ 记录式 | 需 pillow-heif |
| DNG | ❌ | ⚠ 记录式 | 原始格式，Pillow 解不了 |

---

## 自己打包

```bash
pip install -r requirements-dev.txt
```

Windows：

```powershell
# 64 位
powershell -ExecutionPolicy Bypass -File build\build.ps1

# 32 位（需要先装 32 位 Python，并用 -Python 指定路径）
powershell -ExecutionPolicy Bypass -File build\build.ps1 -Arch x86 -Python "D:\Py32\python.exe"
```

手动一行版：

```bash
python -m PyInstaller --onefile --windowed --name PhotoTriage ^
  --icon assets\icon.ico --paths src --collect-all pillow_heif PhotoTriage.py
```

> PyInstaller 打出来的是**当前解释器的位数**。想要 32 位 exe，就必须用 32 位 Python 来打包。

仓库里带了 GitHub Actions（`.github/workflows/build.yml`）：仓库页面 → Actions → build → Run workflow，
会同时构建 x64 / x86 两个版本，产物在运行结果的 Artifacts 里。

---

## 自检

```bash
python tests/test_exif.py "some-photo.jpg"
```

会验证方向映射表，并在临时副本上做一次无损旋转，检查方向值和可解码性。

打包后的 exe 也可以自检：

```bash
PhotoTriage.exe --selftest
```

结果写到 exe 同目录的 `selftest.txt`，包含 Python 版本、依赖版本、HEIC 可用性。

---

## 已知限制

- 32 位版不支持 HEIC（依赖没有 32 位轮子）
- HEIC / WebP / DNG 的旋转只在本程序内生效
- 一次只能审阅一个根目录，`state.json` 只记一份
- 大目录（上万张）首次扫描需要几秒

---

## 许可证

[MIT](LICENSE)
