# 打包脚本：生成 dist\PhotoTriage-x64.exe（以及可选的 x86 版本）
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File build\build.ps1
#   powershell -ExecutionPolicy Bypass -File build\build.ps1 -Arch x86 -Python "D:\Py32\python.exe"

param(
    [ValidateSet('x64', 'x86')]
    [string]$Arch = 'x64',
    [string]$Python = 'python',
    [string]$OutDir = 'dist'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

$name = if ($Arch -eq 'x86') { 'PhotoTriage-x86' } else { 'PhotoTriage-x64' }
$work = Join-Path $repo ("build\work-" + $Arch)

Write-Host "== 构建 $name ==" -ForegroundColor Cyan
Write-Host "解释器: $Python"
& $Python -c "import platform,sys;print('  实际:', sys.version.split()[0], platform.architecture()[0])"

$args = @(
    '-m', 'PyInstaller', '--noconfirm', '--clean', '--onefile', '--windowed',
    '--name', $name,
    '--icon', (Join-Path $repo 'assets\icon.ico'),
    '--paths', (Join-Path $repo 'src'),
    '--distpath', (Join-Path $repo $OutDir),
    '--workpath', $work,
    '--specpath', (Join-Path $repo 'build\spec')
)

# 32 位没有 pillow-heif 轮子，跳过收集
& $Python -c "import pillow_heif" 2>$null
if ($LASTEXITCODE -eq 0) {
    $args += @('--collect-all', 'pillow_heif')
} else {
    Write-Host "  未安装 pillow-heif，本次构建不含 HEIC 支持" -ForegroundColor Yellow
}

$args += (Join-Path $repo 'PhotoTriage.py')

& $Python @args
if ($LASTEXITCODE -ne 0) { throw 'PyInstaller 构建失败' }

$exe = Join-Path $repo (Join-Path $OutDir ($name + '.exe'))
if (-not (Test-Path $exe)) { throw "未找到产物 $exe" }

$size = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host "完成: $exe  ($size MB)" -ForegroundColor Green
