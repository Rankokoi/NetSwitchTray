# 双线网卡切换（NetSwitchTray v1.32）

面向 **Windows 11** 的轻量深色系统托盘双宽带管理工具（纯 WinForms + Win32 原生 API，零第三方依赖、零内核驱动），支持自定义管理两张网络适配器（默认 **「电信」** 与 **「移动」**）。

<p align="center">
  <img src="docs/screenshots/main-console.png" alt="双线网卡切换 v1.32 控制台界面" width="600" />
</p>

## 核心功能

### 1. 一体化单窗深色界面（无边框 4 标签切换）
- **控制台**：
  - **融合双网卡卡片**：每张卡片集成实时 IP、跃点、活跃网速（收托盘自动停采、零占用）、右上角 Win11 拨片启停开关与底部一键「设为默认（零断流）」/「单线硬切」。
  - **原地纯 IPv4 出口探测**：基于原生 IPv4 TCP + TLS 1.2 直连，毫秒级探测当前公网 IPv4、中文归属地/运营商与线路延迟（点击可复制 IP，平时零后台流量）。
  - **2×2 快捷自动化磁贴**：免 UAC 计划任务自启、早晚双时段定时切换、双线断网自动切备线守护（Failover）、自定义全局切线热键。
- **应用走线**：仅列出当前打开的桌面程序（如微信、RustDesk、WeGame、浏览器，自动归并多进程子进程与提取真实图标），精准识别各自走的电信/移动出口，支持一键清理非默认线路上的粘滞 TCP 连接（原生 `SetTcpEntry`）。
- **日志**：内嵌滚动运行日志查看、打开日志目录与清空。
- **设置**：一站式配置受管双网卡、早晚双时段定时（支持改跃点零断流 / 硬切 / 双启 5 种模式）与全局热键原地键盘录制。

### 2. 高 DPI 矢量托盘图标与交互
- **1:1 原生 DPI 像素直出（4× 超采样 + 32-bit 完整 Alpha ICO）**：钴蓝圆角徽章 `T`（电信）与翠绿圆角徽章 `M`（移动），双启用时满画幅显示当前默认主标 + 右下角镂空副色圆点。
- **快捷操作**：左键打开主窗口，**中键托盘一键秒切电信 ↔ 移动**，右键打开深色托盘菜单；按 `Esc` 或关闭/最小化自动收进托盘并记住窗口位置。

### 3. 事件驱动低占用与保护机制
- 基于 Windows 原生 `iphlpapi.dll`（`NotifyRouteChange2` / `NotifyIpInterfaceChange` / `GetIpForwardTable`）毫秒级感知网络变化，零空闲 WMI 轮询。
- 双启用改跃点采用 **固定 `10 ↔ 100` 互换** + 默认路由基数归零，彻底杜绝跃点递增。
- 单线切换具备链路就绪校验、失效自动回滚及防指令冲突暂停保护。

## 下载与零 SDK 一键构建（Windows 11）

无需安装 `.NET 8 SDK`，直接复用 Windows 11 内置的 `.NET Framework 4.8` 编译器（`csc.exe`）：

1. 从 [Releases 页面](https://github.com/Rankokoi/NetSwitchTray/releases) 下载最新 `NetSwitchTray-v1.32.zip` 并解压，或 `git clone` 本仓库到本地任意目录。
2. 双击运行 **`build.bat`**（约 1 秒完成编译）。
3. 运行生成的单文件可执行程序：**`dist\NetSwitchTray.exe`**。

> 日志路径：`%LocalAppData%\NetSwitchTray\logs\app.log`
