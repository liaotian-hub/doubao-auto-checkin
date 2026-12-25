# 豆包每日自动签到助手 (Doubao Auto Check-in)

轻量级、纯绿色的 **Windows + macOS 双平台**「豆包」桌面端自动签到助手。无论是每天开机启动，还是前一天晚上不关机 / 合盖休眠 / 锁屏，第二天都会自动帮你打开「豆包」桌面端，识别并点击左下角「立即签到」按钮，核验成功后自动最小化或隐藏窗口，让你再也不会忘记领每日免费额度。

> **Windows 单文件 ~52 KB** · **macOS 原生 Universal 通用版（支持 MacBook Air M1~M4 与 Intel）** · 零第三方依赖 · 不关机跨天自动签到 · 开源透明纯本地运行

---

## 功能特性

- **双平台原生打造，零第三方依赖**：
  - **Windows 版**：基于系统内置 `.NET Framework 4.8` 编译，单文件绿色版仅 ~52 KB，免装任何运行库；
  - **macOS 版**：基于纯原生 Swift（AppKit + Vision + LaunchAgent）打造，Universal 通用二进制同时原生支持 **Apple Silicon (M1/M2/M3/M4) 与 Intel Mac**。
- **全场景自动触发（彻底解决不关机漏签）**：
  - **开机自动签到**：Windows 写入当前用户自启注册表、macOS 写入用户级 `LaunchAgent`，均免管理员权限；
  - **不关机 / 合盖休眠 / 锁屏**：常驻系统托盘 / 顶部菜单栏，监听系统解锁与睡眠唤醒事件，次日早间（06:00 后）一解锁电脑即自动签到；
  - **通宵亮屏不锁屏**：内置后台跨天定时巡检（默认每日 `09:00`，界面可自由设置）；
  - **防刷屏保护**：每天仅自动签到一次；若遇断网或掉登录失败，自动进入 30 分钟冷却且单日最多自动尝试 3 次，绝不反复弹窗打扰。
- **双引擎精准识别，跨电脑自适应**：
  - 优先无障碍控件树（Windows UIA / macOS AXUIElement），兜底系统原生本地中文 OCR（Windows Native OCR / Apple Vision 框架），自动适配深浅色主题、Retina / DPI 缩放与不同分辨率；
  - 结合卡片上下文（`今日签到领200额度`）精准锁定按钮，防止误点聊天内容。
- **贴心防打扰**：点击前检测鼠标空闲、点击后还原鼠标位置、二次核验签到状态，完成后自动最小化（Windows）或隐藏豆包到后台（macOS）并发送系统通知。

---

## 快速下载与使用

前往本仓库右侧 [**Releases**](https://github.com/liaotian-hub/doubao-auto-checkin/releases) 页面下载对应系统版本：

### Windows 用户（Win10 / Win11 64 位）
1. 下载 `DoubaoAutoCheckIn-v1.2.0-win-x64.zip`（推荐，含使用说明）或单文件 `DoubaoAutoCheckIn-v1.2.0-win-x64.exe`。
2. 解压后放到固定目录（如 `D:\工具\` 或桌面），双击打开。
3. 确认已自动识别本机豆包路径，点击 **「▶ 立即签到测试」** 即可验证；关闭窗口会自动隐藏到右下角托盘继续守护（请勿右键退出）。

### macOS 用户（MacBook Air / Pro，M1~M4 与 Intel 通用）
1. 下载 `DoubaoAutoCheckIn-v1.2.0-macos-universal.zip`，解压后将 **「豆包每日自动签到助手.app」** 拖入 **「应用程序 (Applications)」** 文件夹。
2. **首次打开放行**（因未购买苹果开发者签名，仅首次需要）：右键点击应用 → 选择「打开」；若系统拦截，前往「系统设置 → 隐私与安全性」点击「仍要打开」（或终端执行 `xattr -dr com.apple.quarantine "/Applications/豆包每日自动签到助手.app"`）。
3. **开启 2 项必需权限**：主界面顶部内置一键跳转按钮，开启 **「辅助功能」**（模拟点击）和 **「屏幕录制」**（本地 Vision OCR 识别）权限后重启一次助手。
4. 点击 **「▶ 立即签到测试」** 验证，之后关闭窗口即常驻顶部菜单栏守护。

---

## 更新日志

### v1.2.0
- **重磅新增 macOS 原生菜单栏版**：支持 Apple Silicon（M1/M2/M3/M4）与 Intel Mac，内置苹果原生 Vision 中文 OCR、AXUIElement 识别、权限一键引导、LaunchAgent 开机自启、合盖唤醒/解锁及跨天定时巡检；
- 新增 GitHub Actions 双平台自动编译与发布流水线（Windows + macOS Universal）。

### v1.1.0
- 新增 **不关机跨天自动签到**：常驻监听系统解锁与睡眠/休眠唤醒事件，新增每日定时跨天巡检（默认 `09:00`）、跨天状态自动刷新与 30 分钟失败冷却防刷屏保护。

### v1.0.0
- 首个 Windows 正式版本发布：自动寻路、UIA + 双通道增强原生 OCR、开机自启与签到后自动最小化。

---

## 从源码自行编译

- **Windows（无需安装 Visual Studio）**：
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Version 1.2.0
  ```
- **macOS（需已安装 Xcode Command Line Tools）**：
  ```bash
  chmod +x ./mac/build_mac.sh
  ./mac/build_mac.sh 1.2.0
  ```

---

## 免责声明

本工具仅通过模拟用户正常桌面操作实现自动化便捷辅助，不涉及任何网络抓包、接口逆向、破解或数据上传行为，所有识别与日志均在本地运行。请遵守相关软件的用户协议，因软件版本更新导致界面变动或使用本工具产生的任何问题由使用者自行承担。
