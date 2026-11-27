# 一键发布到 GitHub
#
# 用法：
#   powershell -ExecutionPolicy Bypass -File publish.ps1 -RepoUrl https://github.com/你的用户名/phototriage.git
#
# 说明：
#   - 第一次推送会弹出 GitHub 登录窗口（Git Credential Manager），登录一次即可
#   - 默认只推 main 分支
#   - 加 -PushTag 会额外推 v1.0.0 标签，触发 GitHub Actions 自动构建并发布 Release
#     （如果打算手动上传 dist 里的 exe，就不要加 -PushTag）

param(
    [Parameter(Mandatory = $true)]
    [string]$RepoUrl,
    [string]$Tag = 'v1.0.0',
    [switch]$PushTag
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if (-not (Test-Path '.git')) {
    throw '当前目录不是 git 仓库，请在 D:\PhotoTriage 下运行'
}

Write-Host "== 检查远程 ==" -ForegroundColor Cyan
$existing = git remote 2>$null
if ($existing -contains 'origin') {
    $current = git remote get-url origin
    Write-Host "  已有 origin: $current"
    if ($current -ne $RepoUrl) {
        git remote set-url origin $RepoUrl
        Write-Host "  已更新为: $RepoUrl"
    }
} else {
    git remote add origin $RepoUrl
    Write-Host "  已添加 origin: $RepoUrl"
}

Write-Host "== 推送 main ==" -ForegroundColor Cyan
git push -u origin main
if ($LASTEXITCODE -ne 0) { throw '推送失败' }

if ($PushTag) {
    Write-Host "== 推送标签 $Tag ==" -ForegroundColor Cyan
    $tags = git tag
    if ($tags -notcontains $Tag) {
        git tag $Tag
    }
    git push origin $Tag
    if ($LASTEXITCODE -ne 0) { throw '标签推送失败' }
    Write-Host '  已推送，GitHub Actions 会自动构建并发布 Release' -ForegroundColor Green
} else {
    Write-Host ''
    Write-Host '下一步（手动发布 Release）：' -ForegroundColor Yellow
    Write-Host "  1. 打开 $RepoUrl/releases/new"
    Write-Host "  2. Tag 填 v1.0.0，标题填 PhotoTriage 1.0.0"
    Write-Host '  3. 上传 dist\PhotoTriage-x64.exe 与 dist\PhotoTriage-x86.exe'
    Write-Host '  4. 发布'
}

Write-Host ''
Write-Host '完成' -ForegroundColor Green
