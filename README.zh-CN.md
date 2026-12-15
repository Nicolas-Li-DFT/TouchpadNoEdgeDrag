# TouchpadNoEdgeDrag

[English](README.md) | **简体中文**

彻底关闭 Windows 精确式触摸板（Precision Touchpad）在**按住拖拽滑到边缘时，光标继续沿原方向飘移**的行为。

---

## 背景与痛点

在搭载**微软精确式触摸板（Precision Touchpad）**的 Windows 10 / 11 笔记本上，当你按住左键拖拽（例如框选文字、拖动窗口）滑到触摸板边缘并停住手指时，Windows 内核（`win32kbase.sys`）会自动触发内置的边缘续滑机制（`PTPElasticDragMode`），导致光标继续缓慢往边缘外飘移。

与老式 Synaptics（*EdgeMotion*）或 ELAN（*Smart Motion*）驱动控制面板不同，微软在原生精确式触摸板中**没有提供任何系统设置开关或注册表选项**来关闭这一行为。

**TouchpadNoEdgeDrag** 以纯用户态方案精准解决这一痛点：
- **零驱动、不改系统文件**：单文件 C# 源码（`TouchpadNoEdgeDrag.cs`），直接用 Windows 系统内置编译器生成约 20 KB 的原生程序。
- **零第三方依赖**：不需要安装任何运行库或外部框架。
- **完全不影响外接鼠标**：触摸板无手指接触时 100% 放行所有鼠标事件。
- **一键永久配置**：自动注册最高权限登录自启计划任务（不限电池、无 72 小时自动终止限制，对任务管理器、管理员终端等高权限窗口同样生效），同时自动关闭 Windows 11 原生双指边缘自动滚动（`EdgeAutoPanningEnabled = 0`）。

---

## 快速开始（一键安装）

1. 下载或克隆本仓库到本地。
2. 双击运行 **`Setup.bat`**。
3. 点击 UAC 弹窗中的「是」授予管理员权限，输入 **`1`** 回车即可。

脚本会自动完成以下全部操作：
1. 调用 Windows 内置 `csc.exe` 现场编译 `TouchpadNoEdgeDrag.cs`，安装到固定目录 `%ProgramData%\TouchpadNoEdgeDrag\TouchpadNoEdgeDrag.exe`。
2. 自动关闭 Windows 11 原生双指边缘自动滚动（`EdgeAutoPanningEnabled = 0`）。
3. 注册最高权限开机自启计划任务（`TouchpadNoEdgeDrag`），已解除“用电池不启动 / 拔电停止 / 72 小时超时”等默认限制。
4. 立即启动生效，任务栏右下角托盘会出现一个盾牌图标。

> 安装完成后可随时删除下载的临时目录。如需卸载，再次双击 `Setup.bat` 选择 **`2`** 即可彻底清理。

### 托盘操作
- **双击**托盘盾牌图标：一键暂停 / 恢复拦截（方便随时对比手感）。
- **右键**托盘盾牌图标：查看实时拦截次数或退出程序。

---

## 实现原理

Windows 精确式触摸板的输入分为两层：
1. **硬件 HID 层**：触摸板以高频率直接上报每根手指的原始物理坐标 `(X, Y)` 与贴合状态（`TipSwitch`），遵循标准 HID Precision Touchpad 规范（`UsagePage = 0x0D`, `Usage = 0x05`）。
2. **系统内核层（`win32kbase.sys`）**：将手指位移翻译成鼠标移动消息（`WM_MOUSEMOVE`）；按住拖拽停在边缘时，即使硬件坐标已静止，内核仍会定时凭空注入假的移动消息。

`TouchpadNoEdgeDrag` 的核心思路是**拿硬件原始坐标当裁判，审查并拦下内核伪造的鼠标移动**：
- **Raw Input（`WM_INPUT`）+ `hid.dll`**：旁路直读触摸板多指真实物理坐标；
- **低级鼠标钩子（`WH_MOUSE_LL`）**：在光标实际移动前检查每一次 `WM_MOUSEMOVE`。

核心判定状态机（`EdgeDragFilter`）：
- **无关场景零干扰**：未按住鼠标键、触摸板无触点（外接鼠标）、或手指位于中间区域时，全部直接放行。
- **18 ms 边缘锁存（Edge Latch）**：按住拖拽且手指进入外围 16% 边缘区后，若连续 18 ms 内无真实物理位移（> ~0.32 mm），立即锁存并吞掉内核后续伪造的 `WM_MOUSEMOVE`。
- **单向棘轮 + 方向性解锁**：锁存后，按压边框导致的指腹压扁/往外侧形变只单向更新边界锚点、不触发误解锁；一旦向触摸板内侧回拉（≥ ~0.57 mm）、沿边缘明显移动（≥ ~1.1 mm），或双指按压拖拽时中间手指移动，立即解锁并恢复顺滑拖拽。

---

## 手动编译与命令行参数

可直接使用 Windows 自带的 .NET Framework 4.x 编译器编译（无需安装 Visual Studio 或 .NET SDK）：

```powershell
& "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /out:TouchpadNoEdgeDrag.exe TouchpadNoEdgeDrag.cs
```

可选命令行参数：
- `TouchpadNoEdgeDrag.exe --self-test`：运行内置状态机自检断言（全部通过返回退出码 `0`）。
- `TouchpadNoEdgeDrag.exe --diag`：在程序同目录生成实时诊断日志 `diag.log`，记录原始 HID 坐标与钩子拦截详情，便于调参排查。

---

## 运行要求

- Windows 10 / Windows 11（64 位），配备**微软精确式触摸板（Precision Touchpad）**
- Windows 系统自带 .NET Framework 4.x（默认预装）

---

## 开源协议

本项目基于 [MIT](LICENSE) 协议开源。
