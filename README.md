<p align="center">
  <img src="assets/icon.png" width="88" alt="Mijia Taskbar Hub Icon" />
</p>

# Mijia Taskbar Hub（米家 Windows 11 底栏状态监控与游戏联动）

一个超轻量、原生 Win11 时钟风格的米家桌面底栏监控与游戏自动联动工具。基于 **Windows 官方 `UIAccess=true` 高层级透明渲染前端（C#）** + **Python `mijiaAPI` 纯数据后台** 架构，**无需注入 `explorer.exe`**，总常驻物理内存仅约 **10~20 MB**。

## 界面与结构预览

### 1. 底栏三栏「上 + 下」结构示意

![底栏多栏位上+下结构预览](assets/slots_preview.png)

### 2. 首次运行 3 步引导向导

| ① 米家账号扫码登录（二维码已模糊处理） | ② 绑定设备与栏位上下行数据选择 | ③ 底栏位置预设与滑块微调 |
| :---: | :---: | :---: |
| ![第1步：扫码登录](assets/wizard_step1_qr.png) | ![第2步：绑定设备与数据选择](assets/wizard_step2_data.png) | ![第3步：底栏位置选择](assets/wizard_step3_pos.png) |

## 核心特性

* **Win11 原生时钟风 · 2x 超采样 MiSans 渲染**：纯透明无边框融入深/浅色任务栏，自动适配高 DPI 缩放；内置透明底米家风格矢量图标（空心爱心 / 闭合弯月 / 居中 A / 电源）。
* **微软官方 `UIAccess=true` 高层级**：不注入系统进程，按 Win 键呼出开始菜单、打开应用动画、全屏呼出底栏均不被任务栏遮挡；同时内置截图工具全屏选区自动避让（支持 Win+Shift+S、微信/QQ、Snipaste、PixPin、ShareX 等）。
* **可扩展多栏位「上 + 下」自由组合方案 + 自定义数据来源渠道（右键随时配置）**：
  * 默认提供 **2 个栏位**，每个栏位左侧带独立复选框可一键启用/隐藏，支持通过 **「+ 增加栏位」** 自由扩展（1 ~ 6 栏）；每个栏位可独立配置 **上行（主数值）** 与 **下行（副数值）**，单行时自动垂直居中，取消勾选或双空时自动收窄不留白。
  * **内置全量可显示指标**：
    * **米家智能插座**：实时功率 (W)、今日累计电量（米家 `stat_day_v3` 精确日统计）、机身温度 (°C)、开关状态
    * **米家空气净化器**：模式图标与档位（心形/睡眠/自动/关机）、PM2.5、室内温度、室内湿度、滤芯剩余寿命
    * **本机硬件监控**：NVIDIA GPU 温度（直调 `nvml.dll`）、CPU 占用率（Win32 `GetSystemTimes`）、内存占用率（Win32 `GlobalMemoryStatusEx`）
    * **静态标签 / 留空**：今日电量、实时功率、留空
  * **3 路可扩展自定义数据来源渠道 (`custom_1` ~ `custom_3`)**：
    * `mijia_prop`：读取任意已登录米家设备的任意属性（支持从设备列表一键填入 DID）
    * `local_file`：定时读取本地 `.txt` 纯文本或 `.json` 文件（支持点路径如 `data.temp`）
    * `http_json`：定时请求任意 HTTP/JSON 接口并提取指定字段，自定义显示前后缀与刷新间隔
* **自定义游戏自动联动（关闭自动恢复原档位）**：
  * 右键「联动游戏管理...」支持通过 **Windows 系统文件选择器** 选择 `.exe` 或安装目录，也支持手动输入路径。
  * 检测到任意已启用的游戏或启动器运行时，自动快照空气净化器当前状态并切换至目标风速（默认 **最爱 6 档**）。
  * 所有联动游戏关闭并经过 6 秒防抖确认后，**自动精确恢复到打开游戏前的状态**（睡眠 / 自动 / 最爱原档位 / 关机）。
* **首次运行 3 步引导向导**：首次启动自动依次打开 **① 米家 App 扫码登录页 → ② 绑定设备与三栏显示数据选择页 → ③ 底栏位置预设与实时滑块微调页**。
* **高稳定性与低资源占用**：
  * 功率 3 秒 / 空气净化器 6 秒 / 今日电量 15 分钟分频独立请求；
  * 严格按 `(did, siid, piid)` 精确匹配返回值，内置异常毛刺防抖，网络抖动时保留上一轮有效数据不闪烁；
  * 自动工作集内存裁剪与 512 KB 日志轮转。

## 环境要求

* Windows 10 / Windows 11 (x64)
* Python 3.10+（已加入 `PATH`）
* Windows 内置 .NET Framework 4.x（系统自带，无需额外安装）
* 可选：NVIDIA 显卡（自动通过系统 `nvml.dll` 读取 GPU 温度）

## 一键安装

在 PowerShell 中克隆并运行安装脚本（首次安装会弹出一次 UAC 提权确认，用于本机代码签名与部署到 `C:\Program Files\MijiaTaskbarHub`，之后每次开机静默自启不再弹 UAC）：

```powershell
git clone https://github.com/Aurum807/mijia-taskbar-hub.git
cd mijia-taskbar-hub
powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1
```

安装完成后运行 `C:\Program Files\MijiaTaskbarHub\MijiaTaskbarOverlay.exe`（或重启电脑自动启动），首次运行将自动弹出 3 步引导向导完成扫码登录与配置。

## 日常交互

* **左键按住**：沿任务栏水平拖动位置，松手自动记忆。
* **右键任意位置**：弹出菜单，可立即刷新、自定义三栏数据、管理联动游戏、快捷切换净化器档位、重新运行初始向导或退出。
* **个人配置目录**：`%LOCALAPPDATA%\MijiaTaskbarHub\`（含 `config.json`、`mijia_hub.log`，不会污染源码目录）。

## 一键卸载

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\uninstall.ps1
```

将自动停止前后端进程、删除 `C:\Program Files\MijiaTaskbarHub`、移除开机自启快捷方式及本机自签名证书。

## 致谢

* 米家云端接口封装基于开源项目 [Do1e/mijia-api](https://github.com/Do1e/mijia-api)。

## License

[MIT](LICENSE)
