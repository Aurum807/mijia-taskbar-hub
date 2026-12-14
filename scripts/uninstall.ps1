<#
.SYNOPSIS
    一键卸载 Mijia Taskbar Hub（停止进程、删除 Program Files 安装目录、移除开机自启项与本机自签名证书）
#>
param(
    [string]$StartupUserDir = ""
)

$ErrorActionPreference = 'SilentlyContinue'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $userStartup = [Environment]::GetFolderPath('Startup')
    Start-Process -FilePath 'powershell.exe' -Verb RunAs -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -StartupUserDir `"$userStartup`"" -Wait
    exit $LASTEXITCODE
}

$certSubject = 'CN=MijiaTaskbarHub Local UIAccess'

Get-Process -Name 'MijiaTaskbarOverlay' | Stop-Process -Force
Get-CimInstance Win32_Process -Filter "Name='pythonw.exe'" |
    Where-Object { $_.CommandLine -like '*mijia_hub_backend.py*' -or $_.CommandLine -like '*mijia_taskbar_hub.py*' } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force }

Remove-Item 'C:\Program Files\MijiaTaskbarHub' -Recurse -Force

if ([string]::IsNullOrWhiteSpace($StartupUserDir)) {
    $StartupUserDir = [Environment]::GetFolderPath('Startup')
}
Remove-Item (Join-Path $StartupUserDir '米家桌面状态与联动.lnk') -Force

foreach ($store in @('Cert:\LocalMachine\My', 'Cert:\LocalMachine\Root', 'Cert:\LocalMachine\TrustedPublisher')) {
    Get-ChildItem $store | Where-Object { $_.Subject -eq $certSubject } | Remove-Item -Force
}

Write-Host "Mijia Taskbar Hub 已彻底卸载完成。" -ForegroundColor Green
