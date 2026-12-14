<#
.SYNOPSIS
    一键构建、签名并安装 Mijia Taskbar Hub (Windows 11 UIAccess 原生底栏状态与游戏联动组件)
.DESCRIPTION
    需要管理员权限以将本机自签名代码签名证书导入受信任根证书库，并将签名后的前端部署至 C:\Program Files\MijiaTaskbarHub。
#>
param(
    [string]$PythonExe = "python",
    [string]$StartupUserDir = ""
)

$ErrorActionPreference = 'Stop'

# 若当前非管理员，自动弹出 UAC 提权执行
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $userStartup = [Environment]::GetFolderPath('Startup')
    $argList = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -PythonExe `"$PythonExe`" -StartupUserDir `"$userStartup`""
    Start-Process -FilePath 'powershell.exe' -Verb RunAs -ArgumentList $argList -Wait
    exit $LASTEXITCODE
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$venvDir = Join-Path $repoRoot '.venv'
$pywPath = Join-Path $venvDir 'Scripts\pythonw.exe'
$pipPath = Join-Path $venvDir 'Scripts\pip.exe'
$backendScript = Join-Path $repoRoot 'backend\mijia_hub_backend.py'
$overlayCs = Join-Path $repoRoot 'overlay\MijiaTaskbarOverlay.cs'
$manifestPath = Join-Path $repoRoot 'overlay\app.manifest'
$iconPath = Join-Path $repoRoot 'overlay\app.ico'
$builtExe = Join-Path $repoRoot 'overlay\MijiaTaskbarOverlay.exe'
$installDir = 'C:\Program Files\MijiaTaskbarHub'
$dstExe = Join-Path $installDir 'MijiaTaskbarOverlay.exe'
$backendMeta = Join-Path $installDir 'backend_path.txt'
$resultFile = Join-Path $repoRoot 'install_result.txt'
$certSubject = 'CN=MijiaTaskbarHub Local UIAccess'

try {
    # 1. 停止旧进程
    Get-Process -Name 'MijiaTaskbarOverlay' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Get-CimInstance Win32_Process -Filter "Name='pythonw.exe'" |
        Where-Object { $_.CommandLine -like '*mijia_taskbar_hub.py*' -or $_.CommandLine -like '*mijia_hub_backend.py*' } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Milliseconds 500

    # 2. 创建 Python venv 并安装依赖
    if (-not (Test-Path $pywPath)) {
        & $PythonExe -m venv $venvDir
    }
    & $pipPath install --quiet -r (Join-Path $repoRoot 'requirements.txt')

    # 3. 编译原生 C# UIAccess 前端
    $csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    if (-not (Test-Path $csc)) {
        throw "未找到 .NET Framework 4.x 编译器: $csc"
    }
    $cscArgs = @(
        '/nologo', '/target:winexe', '/platform:x64', '/optimize+',
        "/win32manifest:$manifestPath",
        "/out:$builtExe",
        '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll'
    )
    if (Test-Path $iconPath) {
        $cscArgs += "/win32icon:$iconPath"
    }
    $cscArgs += $overlayCs
    & $csc @cscArgs
    if ($LASTEXITCODE -ne 0) {
        throw "编译 MijiaTaskbarOverlay.exe 失败"
    }

    # 4. 生成/复用本机代码签名证书并导入受信任根证书库（UIAccess 必需）
    $cert = Get-ChildItem Cert:\LocalMachine\My | Where-Object { $_.Subject -eq $certSubject } | Select-Object -First 1
    if (-not $cert) {
        $cert = New-SelfSignedCertificate `
            -Type CodeSigningCert `
            -Subject $certSubject `
            -CertStoreLocation 'Cert:\LocalMachine\My' `
            -NotAfter (Get-Date).AddYears(10)
    }

    $cerTmp = Join-Path $env:TEMP 'MijiaTaskbarHub_UIAccess.cer'
    Export-Certificate -Cert $cert -FilePath $cerTmp -Force | Out-Null
    Import-Certificate -FilePath $cerTmp -CertStoreLocation 'Cert:\LocalMachine\Root' | Out-Null
    Import-Certificate -FilePath $cerTmp -CertStoreLocation 'Cert:\LocalMachine\TrustedPublisher' | Out-Null
    Remove-Item $cerTmp -Force -ErrorAction SilentlyContinue

    # 5. 部署至 C:\Program Files 受信任目录并签名
    New-Item -ItemType Directory -Force -Path $installDir | Out-Null
    Copy-Item -Path $builtExe -Destination $dstExe -Force
    $sig = Set-AuthenticodeSignature -FilePath $dstExe -Certificate $cert -HashAlgorithm SHA256
    if ($sig.Status -ne 'Valid') {
        throw "代码签名校验未通过: $($sig.Status) - $($sig.StatusMessage)"
    }

    # 写入后端路径索引（供前端自动拉起对应仓库里的 Python 后端）
    @($pywPath, $backendScript) | Set-Content -Path $backendMeta -Encoding UTF8

    # 6. 配置开机自启快捷方式
    if ([string]::IsNullOrWhiteSpace($StartupUserDir)) {
        $StartupUserDir = [Environment]::GetFolderPath('Startup')
    }
    $lnkPath = Join-Path $StartupUserDir '米家桌面状态与联动.lnk'
    $ws = New-Object -ComObject WScript.Shell
    $sc = $ws.CreateShortcut($lnkPath)
    $sc.TargetPath = $dstExe
    $sc.Arguments = ''
    $sc.WorkingDirectory = $installDir
    $sc.IconLocation = "$dstExe,0"
    $sc.Description = 'Mijia Taskbar Hub - 米家底栏状态监控与游戏联动 (UIAccess)'
    $sc.Save()

    "OK|Signed=$($sig.Status)|Dst=$dstExe" | Set-Content -Path $resultFile -Encoding UTF8
    Write-Host "安装成功！已部署至 $dstExe" -ForegroundColor Green
}
catch {
    "ERROR|$($_.Exception.Message)" | Set-Content -Path $resultFile -Encoding UTF8
    Write-Error $_
    exit 1
}
