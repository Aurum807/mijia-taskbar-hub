<p align="center">
  <img src="assets/icon.png" width="96" alt="Mijia Taskbar Hub">
</p>

<h1 align="center">米家任务栏数据中心 · Mijia Taskbar Hub</h1>

<p align="center">
  <b>Native taskbar, live Mijia — ultra-light smart home &amp; PC metrics on Windows 10/11 without injecting Explorer.</b><br>
  <b>原生任务栏，米家直显 —— 约 15 MB 常驻、零注入、四边自适应，在 Windows 任务栏实时查看米家全量设备与本机数据。</b>
</p>

<p align="center">
  <a href="https://github.com/Aurum807/mijia-taskbar-hub/releases/latest">下载最新版</a> ·
  <a href="#界面预览">界面预览</a> ·
  <a href="#核心亮点">核心亮点</a> ·
  <a href="#架构与对比">架构对比</a> ·
  <a href="#快速安装推荐">快速安装</a> ·
  <a href="#可选进阶游戏联动散热">游戏联动</a> ·
  <a href="#常见问题排查">常见问题</a> ·
  <a href="CHANGELOG.md">更新日志</a>
</p>

<p align="center">
  <img alt="Platform" src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D4?logo=windows&logoColor=white">
  <img alt="Memory" src="https://img.shields.io/badge/RAM-10~20%20MB-16A34A">
  <img alt="Explorer Injection" src="https://img.shields.io/badge/Explorer%20Injection-None-2563EB">
  <img alt="Release" src="https://img.shields.io/badge/Release-v2.3.3-6366F1">
  <img alt="License" src="https://img.shields.io/badge/License-MIT-0EA5E9">
</p>

> [!NOTE]
> **官方来源与安全说明**：本项目仅通过 [GitHub Releases](https://github.com/Aurum807/mijia-taskbar-hub/releases) 发布，无任何第三方镜像或下载站。前端采用微软官方 `UIAccess=true` 高层级机制并在安装时于本机生成自签名证书部署至 `C:\Program Files\MijiaTaskbarHub`（首次安装需确认一次 UAC，后续开机静默自启不再弹窗），全程**不注入 `explorer.exe`**，所有账号凭据与配置均仅保存在本机 `%LOCALAPPDATA%\MijiaTaskbarHub\`。

---

## 界面预览

### 1. 任务栏多栏位「上 + 下」结构示意

<p align="center">
  <img src="assets/slots_preview.png" width="760" alt="任务栏多栏位上+下结构预览">
</p>

<sub>*默认提供 2 个栏位，可自由扩展 1 ~ 6 栏；每个栏位独立配置上行（主数值）与下行（副数值），取消勾选或双空时自动收窄不留白。*</sub>

### 2. 首次运行 4 步极简向导

<table>
  <tr>
    <th align="center">① 米家账号扫码登录</th>
    <th align="center">② 绑定设备与数据选择</th>
    <th align="center">③ 任务栏位置微调</th>
    <th align="center">④ 右键快捷操作（可选）</th>
  </tr>
  <tr>
    <td align="center"><img src="assets/wizard_step1_qr.png" width="210" alt="第1步：扫码登录"></td>
    <td align="center"><img src="assets/wizard_step2_data.png" width="210" alt="第2步：绑定设备与数据选择"></td>
    <td align="center"><img src="assets/wizard_step3_pos.png" width="210" alt="第3步：位置预设与微调"></td>
    <td align="center"><img src="assets/wizard_step4_menu.png" width="210" alt="第4步：右键快捷操作"></td>
  </tr>
  <tr>
    <td align="center"><sub>米家 App 扫码即登，Token 过期自动无感续期</sub></td>
    <td align="center"><sub>自定义 1 ~ 6 栏上下行指标与设备绑定</sub></td>
    <td align="center"><sub>预设定位 + 滑块微调，支持直接拖拽</sub></td>
    <td align="center"><sub>默认留空保持简洁，按需添加控制项</sub></td>
  </tr>
</table>

<sub>*以上预览图中的二维码已强模糊处理，设备列表与状态为演示示意，不包含任何真实个人账号信息。*</sub>

---

## 核心亮点

- **超轻量常驻（约 10 ~ 20 MB）**：C# 原生透明分层前端 + Python 纯数据后台，无 Electron / WebView 运行时，定时执行工作集内存裁剪与 512 KB 日志轮转。
- **全面适配四边与小号任务栏**：自动识别底 / 顶 / 左 / 右四边停靠位置与实时尺寸变化；在左侧或右侧垂直任务栏上自动切换为竖向堆叠布局、水平细分隔线与小一号字号（`13.5 / 10.5`）并留足左右安全边距；小号/窄任务栏自动等比缩小字号、图标与间距防止截断，支持横向/纵向自由拖拽与四边自适应右键菜单弹出方向。
- **2x 超采样 MiSans 原生时钟风**：纯透明融入深/浅色任务栏，自动跟随高 DPI 缩放；内置透明底米家风格矢量图标（空心爱心 / 闭合弯月 / 居中 A / 电源）。
- **零侵入高层级渲染 + 截图/全屏智能避让**：基于官方 `UIAccess=true` 实现，不注入系统进程；按 Win 键呼出开始菜单、切换应用动画、全屏呼出任务栏均不被遮挡，并内置全屏游戏与截图工具选区自动避让（支持 Win+Shift+S、微信/QQ、Snipaste、PixPin、ShareX 等）。
- **支持米家账号下所有已接入设备 + 3 路自定义数据源**：
  - 通过设备列表一键绑定或自定义源（`mijia_prop`）接入账号下**任意已联网设备的可读取/可操控属性**（温湿度、开关、亮度、电量、风速等）；
  - 内置开箱即用示例：**米家智能插座**（实时功率 / 今日 `stat_day_v3` 精确电量 / 机身温度 / 开关状态）、**米家空气净化器**（模式图标与档位 / PM2.5 / 室温 / 湿度 / 滤芯寿命）、**本机硬件**（NVIDIA GPU 温度 / CPU 与内存占用率）；
  - 扩展渠道支持 `mijia_prop`（米家属性）、`local_file`（本地 txt/json 点路径）、`http_json`（任意 HTTP/JSON 接口），自由设定前后缀与刷新间隔。
- **右键菜单快捷操作完全自定义（默认留空）**：在设置窗口或引导向导第 4 步按需勾选增删（最多 10 项），支持自定义显示名称与一键方案（清空 / 净化器常用 / 插座开关）；新安装默认留空，不强加无用菜单项。
- **分频采集 + 自动续期不掉线**：功率 3 秒 / 净化器 6 秒 / 今日电量 15 分钟独立轮询，严格按 `(did, siid, piid)` 校验并防抖过滤异常毛刺；米家 Token 过期返回 `code: 3, auth error` 时后台自动调用 `_refresh_token()` 无感续期并重试当次请求。

---

## 架构与对比

| 对比项 | 注入式任务栏插件 / 重型桌面端 | Mijia Taskbar Hub |
| :--- | :---: | :---: |
| **常驻物理内存** | 100 ~ 500+ MB | **约 10 ~ 20 MB** |
| **系统侵入性** | 注入 `explorer.exe` / 易随更新崩溃 | **零注入（官方 `UIAccess=true`）** |
| **任务栏方向与尺寸** | 多数仅支持底部默认高度 | **底 / 顶 / 左 / 右四边 + 小号任务栏自适应** |
| **数据覆盖范围** | 固定单一设备或本地指标 | **米家全量设备 + 本机硬件 + 3 路外部源** |
| **Token 过期处理** | 经常停更报错需手动重登 | **自动无感续期 + 当次请求自动重试** |
| **卸载还原** | 易残留 DLL / 注册表项 | **一键脚本完整清理** |

| 分层 | 组件 | 职责 |
| :--- | :--- | :--- |
| **前端渲染层** | `MijiaTaskbarOverlay.exe` (C# / .NET 4.x) | `UIAccess=true` 透明分层窗口、2x 超采样 MiSans 绘制、四边与小号任务栏自适应、原生 Win32 右键菜单、4 步引导与设置界面 |
| **IPC 通信层** | `%LOCALAPPDATA%\MijiaTaskbarHub\*.json` | 原子写入 `state.json` / `config.json` / `cmd.json` / `devices.json`，前后端解耦、零常驻端口监听 |
| **数据采集层** | `backend\mijia_hub_backend.py` (Python) | 封装 `mijiaAPI` 分频采集、Token 自动续期、硬件监控（`nvml.dll` / Win32 API）、自定义数据源与可选游戏联动线程 |

---

## 快速安装（推荐）

### 环境要求

- Windows 10 / Windows 11 (x64)
- Python 3.10+（已加入 `PATH`）
- Windows 内置 .NET Framework 4.x（系统自带，无需额外安装）
- 可选：NVIDIA 显卡（自动调用系统 `nvml.dll` 读取 GPU 温度）

### 方式一：下载 Release 一键包

1. 前往 [**GitHub Releases**](https://github.com/Aurum807/mijia-taskbar-hub/releases/latest) 下载最新的 **`MijiaTaskbarHub-v2.3.3-win-x64.zip`**（完整变更见 [CHANGELOG.md](CHANGELOG.md)）。
2. 解压到一个固定目录（如 `D:\Apps\MijiaTaskbarHub`），双击运行 **`一键安装.bat`**。
3. 首次安装会弹出一次 UAC 提权确认（用于本机自签名证书生成与部署到 `C:\Program Files\MijiaTaskbarHub`），完成后自动启动并弹出 4 步引导向导，后续开机静默自启不再弹窗。

### 方式二：从源码安装

```powershell
git clone https://github.com/Aurum807/mijia-taskbar-hub.git
cd mijia-taskbar-hub
powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1
```

安装完成后运行 `C:\Program Files\MijiaTaskbarHub\MijiaTaskbarOverlay.exe` 即可（下次开机自动启动）。

---

## 日常交互

- **左键按住拖动**：横向任务栏沿水平方向调整位置，左侧/右侧垂直任务栏沿垂直方向调整位置，松手自动记忆。
- **右键任意区域**：弹出自适应方向菜单，可立即刷新、自定义多栏上下行数据与数据源、自定义右键快捷操作、重新运行 4 步向导、管理可选游戏联动或退出。
- **数据与日志目录**：`%LOCALAPPDATA%\MijiaTaskbarHub\`（与源码目录完全隔离）。

---

## 可选进阶：游戏联动散热

> [!NOTE]
> **适用说明**：本功能面向使用 **「小米空气净化器 + 笔记本电脑转换散热底座」** 的玩家（通过导风底座将净化器出风口接入笔记本底部辅助散热）。**没有这套设备的用户直接忽略即可**，保持联动列表为空或在右键菜单取消勾选「启用游戏自动联动」，不影响任何任务栏数据显示功能。

- **仅识别游戏本体**：支持选择游戏 `.exe` 或安装目录；选择目录时自动忽略各类启动器、更新器与反作弊辅助进程，确保游戏本体真正启动后才触发调速。
- **自定义联动前 / 联动后状态**：在 **「联动游戏管理...」** 中分别设置：
  - **联动前状态（游戏启动切至）**：最爱 1 ~ 10 档 / 自动 / 睡眠 / 关机（默认 **最爱 6 档**）。
  - **联动后状态（游戏关闭切至）**：恢复联动前状态（自动记忆）/ 最爱 1 ~ 10 档 / 睡眠 / 自动 / 关机 / 保持不变（默认 **恢复联动前状态**）。
- **防抖恢复**：后台轻量轮询进程，全部联动游戏关闭并经过 6 秒防抖确认后自动执行联动后状态。

---

## 一键卸载与还原

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\uninstall.ps1
```

脚本会自动停止前后端进程、删除 `C:\Program Files\MijiaTaskbarHub`、移除开机自启快捷方式及本机自签名证书。

---

## 常见问题排查

- **数据突然不刷新或控制失效**：先在右键菜单点击 **「立即刷新全部数据」**（会强制触发 Token 无感续期并重连）；若仍提示登录失效，点击 **「重新运行初始向导」** 重新扫码即可。
- **全屏游戏或截图时遮挡画面**：程序内置全屏窗口与常见截图工具避让；若使用小众截图工具导致未自动隐藏，可反馈其进程名以便补充。
- **未显示 GPU 温度**：当前仅通过 NVIDIA `nvml.dll` 直读独显温度，非 N 卡或未装驱动时会保留占位不报错。
- **查看诊断日志**：`%LOCALAPPDATA%\MijiaTaskbarHub\mijia_hub.log`（512 KB 自动轮转）。

---

## 免责声明与致谢

- 米家云端接口封装基于开源项目 [Do1e/mijia-api](https://github.com/Do1e/mijia-api)。
- 本项目为社区开源工具，非小米/米家官方软件；“米家”“MiSans”等相关名称与字体版权归其各自权利人所有。
- 本项目不收集、不上传任何用户账号信息或设备数据，所有凭据仅在本地与米家官方接口通信。

## License

[MIT](LICENSE)
