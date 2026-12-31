# DC2612HotkeyGuard（快捷键屏蔽工具）

一个仅针对 Designcenter 2612 的 `Ctrl+Space` 处理工具：在 DC2612 位于前台时不再触发右上角搜索，并在 DC2612 内保留 `Ctrl+Space` 切换微软拼音中英文的能力。程序使用 Windows 自带的 .NET Framework 编译和运行，不需要安装 AutoHotkey、PowerToys 或额外运行库。

本功能完全独立于仓库里的 [GC 属性同步安装脚本](../install.ps1)。它不会修改 Designcenter 的安装目录，也不需要管理员权限。

## 行为

- 仅当 Designcenter 2612 的 `ugraf.exe` 位于前台时，吞掉单独的 `Ctrl+Space` 组合（包括按下、重复和抬起的完整序列），因此不会触发 Designcenter 的搜索框。
- 吞掉该组合后，通过前台窗口的默认 IME 窗口发送 `IMC_GETOPENSTATUS` / `IMC_SETOPENSTATUS`，把微软拼音的中/英输入状态取反，等效于切换输入法。
- 不拦截 `Ctrl+Shift+Space`、`Ctrl+Alt+Space`、`Ctrl+Win+Space`。
- 其他应用中的 `Ctrl+Space` 完全放行，因此可以正常切换输入法。
- 不修改 Designcenter 安装文件；鼠标点击右上角搜索框仍然可用。
- 通过 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 注册为当前用户登录自启，不需要管理员权限。
- 同一时间只允许一个实例运行；日志位于 `%LOCALAPPDATA%\DC2612HotkeyGuard\guard.log`。

## 一键安装

在仓库根目录运行以下任一命令（Windows PowerShell 5.1 或 PowerShell 7 均可）：

```powershell
pwsh -NoProfile -ExecutionPolicy Bypass -File .\install_hotkey_guard.ps1
```

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\install_hotkey_guard.ps1
```

脚本会一步完成：

1. 使用系统自带的 `csc.exe` 从本目录的 [DC2612HotkeyGuard.cs](DC2612HotkeyGuard.cs) 编译程序；
2. 安装到 `%LOCALAPPDATA%\DC2612HotkeyGuard\DC2612HotkeyGuard.exe`，并校验编译产物与安装文件的 SHA-256；
3. 写入当前用户的登录自启项；
4. 启动常驻程序并确认进程正在运行。

安装/重装不需要退出 Designcenter；脚本只重启快捷键屏蔽程序本身，不修改 DC 文件。安装完成后在 DC2612 中按 `Ctrl+Space` 应只切换中英文、不打开搜索；在记事本等其他应用中按 `Ctrl+Space` 仍可正常切换输入法。

## 查看状态与卸载

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\install_hotkey_guard.ps1 -Status
powershell -NoProfile -ExecutionPolicy Bypass -File .\install_hotkey_guard.ps1 -Uninstall
```

`-Status` 显示进程、登录自启、程序路径和日志末尾；`-Uninstall` 会停止当前目录下运行的屏蔽程序并删除指向它的登录自启项，但保留程序文件和日志。如需彻底清理，在确认已停止并取消自启后手动删除 `%LOCALAPPDATA%\DC2612HotkeyGuard`。

## 安装脚本参数

| 参数 | 用途 |
| --- | --- |
| `-InstallDir <目录>` | 安装到指定目录，默认 `%LOCALAPPDATA%\DC2612HotkeyGuard`。 |
| `-Status` | 查看进程、自启项和日志，不做修改。 |
| `-Uninstall` | 停止当前目录下的程序，并删除指向当前程序的登录自启项；保留文件与日志。 |
| `-NoAutostart` | 不写入登录自启项。 |
| `-NoStart` | 只写入程序文件，不启动进程。 |
| `-NoPause` | 结束时不等待回车，便于自动化调用。 |
| `-RunKeyPath <注册表路径>` | 指定写入自启项的注册表路径，默认当前用户 `Run` 项；主要用于隔离测试。 |

## 目标进程与日志

目标进程路径默认固定为 `C:\Program Files\Siemens\Designcenter2612\NXBIN\ugraf.exe`。如需调试其他安装路径，可在启动前设置用户或进程环境变量 `DC2612_HOTKEY_GUARD_TARGET`，再重新启动屏蔽程序（使用登录自启时应保存为用户环境变量）。

日志位于 `%LOCALAPPDATA%\DC2612HotkeyGuard\guard.log`，超过 1 MB 时轮转为 `guard.log.old`。拦截成功时一般会出现 `blocked Ctrl+Space in Designcenter` 和 `IME toggled 1->0`（或 `0->1`）。

诊断命令（参数为 Designcenter 主窗口句柄，句柄随程序启动变化；该命令会临时切换后立即恢复输入法状态）：

```powershell
& "$env:LOCALAPPDATA\DC2612HotkeyGuard\DC2612HotkeyGuard.exe" --ime-probe <Designcenter主窗口句柄>
```

结果写入 `guard.log`，成功时末尾为 `ime-probe PASS`。

## 判定逻辑

快捷键只在以下条件全部满足时被吞掉：

1. 按下的键是空格，并且 Designcenter 窗口位于前台；
2. 左或右 Ctrl 处于按下状态；
3. Shift、Alt、Win 均未按下；
4. 当前前台窗口的进程可执行文件完整路径等于目标路径（默认即 Designcenter 2612 的 `ugraf.exe`）。

拦截后，程序在后台线程对同一个前台窗口的默认 IME 窗口取反 open status，并在日志中记录 `IME toggled before-after`。`Ctrl+Space` 的空格事件从按下到抬起会完整吞掉，不再交给 Designcenter，避免出现不完整的按键序列。其他按键事件立即交给 `CallNextHookEx`，不做拦截。
