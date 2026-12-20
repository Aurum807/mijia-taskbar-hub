$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$version = "2.3.2"
$releaseRoot = Join-Path $repoRoot "release"
$pkgName = "MijiaTaskbarHub-v$version-win-x64"
$pkgDir = Join-Path $releaseRoot $pkgName
$zipPath = Join-Path $releaseRoot "$pkgName.zip"

if (Test-Path $pkgDir) { Remove-Item -Recurse -Force $pkgDir }
if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
New-Item -ItemType Directory -Path $pkgDir -Force | Out-Null

# 复制必要源码与脚本（不含任何个人配置、.venv 或缓存）
New-Item -ItemType Directory -Path (Join-Path $pkgDir "backend") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $pkgDir "overlay") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $pkgDir "scripts") -Force | Out-Null

Copy-Item (Join-Path $repoRoot "backend\mijia_hub_backend.py") (Join-Path $pkgDir "backend\")
Copy-Item (Join-Path $repoRoot "overlay\MijiaTaskbarOverlay.cs") (Join-Path $pkgDir "overlay\")
Copy-Item (Join-Path $repoRoot "overlay\app.manifest") (Join-Path $pkgDir "overlay\")
Copy-Item (Join-Path $repoRoot "overlay\app.ico") (Join-Path $pkgDir "overlay\")
Copy-Item (Join-Path $repoRoot "scripts\install.ps1") (Join-Path $pkgDir "scripts\")
Copy-Item (Join-Path $repoRoot "scripts\uninstall.ps1") (Join-Path $pkgDir "scripts\")
Copy-Item (Join-Path $repoRoot "requirements.txt") (Join-Path $pkgDir "requirements.txt")
Copy-Item (Join-Path $repoRoot "CHANGELOG.md") (Join-Path $pkgDir "CHANGELOG.md")
Copy-Item (Join-Path $repoRoot "LICENSE") (Join-Path $pkgDir "LICENSE")

# 一键安装批处理（解压到固定目录后双击运行，自动 UAC 提权并启动）
$installBat = @"
@echo off
chcp 65001 >nul
echo ====================================================
echo   Mijia Taskbar Hub v$version - 一键构建与安装
echo ====================================================
echo 提示：请先将压缩包解压到固定目录（不要删掉解压后的文件夹）
echo       安装过程中会弹出一次管理员(UAC)确认用于本机代码签名。
echo.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\install.ps1"
if errorlevel 1 (
    echo.
    echo [安装失败] 请确认已安装 Python 3.10+ 且已加入 PATH。
    pause
    exit /b 1
)
echo.
echo 安装完成！正在启动米家底栏状态组件...
start "" explorer.exe "C:\Program Files\MijiaTaskbarHub\MijiaTaskbarOverlay.exe"
echo.
echo 首次运行将自动弹出 4 步引导向导（扫码登录 -> 选择数据 -> 调整位置 -> 右键快捷操作）。
timeout /t 3 >nul
"@
Set-Content -Path (Join-Path $pkgDir "一键安装.bat") -Value $installBat -Encoding UTF8

$uninstallBat = @"
@echo off
chcp 65001 >nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\uninstall.ps1"
echo.
echo 已完成卸载。
pause
"@
Set-Content -Path (Join-Path $pkgDir "一键卸载.bat") -Value $uninstallBat -Encoding UTF8

$readmeTxt = @"
Mijia Taskbar Hub v$version — 米家 Windows 11 底栏实时数据显示

【快速开始】
1. 确保电脑已安装 Python 3.10+（勾选 Add Python to PATH）。
2. 将本压缩包解压到一个固定目录（例如 D:\Apps\MijiaTaskbarHub，安装后请勿删除该目录）。
3. 双击运行「一键安装.bat」，在弹出的 UAC 提示中点「是」。
4. 安装完成后会自动启动并弹出 4 步引导向导：
   ① 米家 App 扫码登录 -> ② 绑定设备与配置多栏上下行数据 -> ③ 调整底栏位置 -> ④ 自定义右键菜单快捷操作（默认留空，可跳过）。

【日常交互】
- 左键按住底栏文字：沿任务栏水平拖动，松手自动记忆。
- 右键底栏任意位置：自定义 1~6 栏上下行数据、配置 3 路外部数据源、自定义右键快捷操作或管理可选游戏联动。
- 如需卸载：双击「一键卸载.bat」。

项目主页：https://github.com/Aurum807/mijia-taskbar-hub
"@
Set-Content -Path (Join-Path $pkgDir "README.txt") -Value $readmeTxt -Encoding UTF8

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($pkgDir, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)

$zipInfo = Get-Item $zipPath
Write-Host ("PACKAGED_ZIP: " + $zipInfo.FullName + " (" + [Math]::Round($zipInfo.Length / 1KB, 1) + " KB)")
