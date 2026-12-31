# DC2612 GC 属性同步、快捷键屏蔽与一键安装

本仓库包含两个**相互独立**的安装脚本：

- [install.ps1](install.ps1)：安装 GC 工具箱风格的属性同步菜单和 Python 脚本，并把 `Designcenter2612` 覆盖层备份后复制到 DC2612 的实际安装目录。
- [install_hotkey_guard.ps1](install_hotkey_guard.ps1)：可选，独立安装快捷键屏蔽工具，在 Designcenter 2612 中屏蔽 `Ctrl+Space` 触发的搜索，同时保留切换中英文输入法的功能；不修改 DC 安装文件，不需要管理员权限。

## 目录结构

```text
.
├─ install.ps1                         # GC 属性同步与覆盖层一键安装（菜单安装 + DC 安装目录覆盖）
├─ install_hotkey_guard.ps1            # 快捷键屏蔽工具独立一键安装（自带编译、自启、状态与卸载）
├─ README.md                               # 本说明
├─ Designcenter2612/                       # 要覆盖到 DC 安装目录的模板/配置
├─ GC_Attribute_Sync/
│  ├─ application/
│  │  └─ sync_gc_attributes_master_to_drawing.py   # 属性同步 Python 脚本
│  └─ startup/
│     └─ gc_attr_sync.men                          # 自定义菜单（GBK 无 BOM）
├─ DC2612_Hotkey_Guard/
│  ├─ DC2612HotkeyGuard.cs                  # 快捷键屏蔽程序源码（.NET Framework / C#）
│  └─ README.md                             # 快捷键屏蔽工具说明
├─ backup/                                 # 安装时自动生成的旧文件备份
└─ ...                                     # 原有其他文件
```

## 一键安装

1. **完全退出 Designcenter 2612**（脚本会检查 `ugraf` 进程，运行中会停止）。
2. 在仓库根目录运行：

   ```powershell
   pwsh -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
   ```

3. 普通用户对 `C:\Program Files\Siemens\Designcenter2612` 没有写权限时，脚本会自动弹出 UAC 请求管理员权限；同意后在提权窗口内继续。若安装目录本来可写，则不请求 UAC。
4. 看到 **安装完成** 后，重新启动 DC2612。主菜单会出现：

   > **GC 属性同步 → 同步属性（主模型到图纸）**

5. 打开并**显示**主模型图纸（如 `*_dwg1.prt`），保持对应主模型已加载，点击该菜单项即可。完成后显示结果摘要；默认不保存，按 `Ctrl+S` 保存（或将脚本顶部 `AUTO_SAVE = True`）。

如果资源管理器双击 `.ps1` 没有执行，请用上面的 PowerShell 命令。也可以不安装菜单，直接在 DC 中通过“开发人员 → 操作记录 → 播放”选择 [同步脚本](GC_Attribute_Sync/application/sync_gc_attributes_master_to_drawing.py) 运行。

## 快捷键屏蔽工具（可选，独立安装）

该工具与上面的 GC 菜单/覆盖层安装互不依赖，使用单独的 [install_hotkey_guard.ps1](install_hotkey_guard.ps1)。在仓库根目录运行：

```powershell
pwsh -NoProfile -ExecutionPolicy Bypass -File .\install_hotkey_guard.ps1
```

也可以用 Windows 自带的 `powershell`（5.1）执行同一脚本。脚本会用系统自带的 .NET Framework 编译器从 [DC2612HotkeyGuard.cs](DC2612_Hotkey_Guard/DC2612HotkeyGuard.cs) 编译程序，安装到 `%LOCALAPPDATA%\DC2612HotkeyGuard`，写入当前用户登录自启并启动；安装/重装不需要退出 DC，也不需要管理员权限。

行为：仅当 Designcenter 2612 的 `ugraf.exe` 位于前台时，屏蔽 `Ctrl+Space` 触发的搜索，并通过输入法转换模式的 `IME_CMODE_NATIVE` 位双向切换微软拼音中英文状态；`Ctrl+Shift+Space`、其他带修饰键的组合以及其他应用中的 `Ctrl+Space` 均不受影响。鼠标点击右上角搜索框仍然可用。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\install_hotkey_guard.ps1 -Status
powershell -NoProfile -ExecutionPolicy Bypass -File .\install_hotkey_guard.ps1 -Uninstall
```

详细说明、参数和日志位置见 [快捷键屏蔽工具说明](DC2612_Hotkey_Guard/README.md)。

## 安装脚本做了什么

### 1. 内联安装 GC 属性同步菜单

[install.ps1](install.ps1) 直接读取 `GC_Attribute_Sync` 下的两个文件并安装：

- `application\sync_gc_attributes_master_to_drawing.py` 复制到用户定制目录的 `application`；
- `startup\gc_attr_sync.men` 原样复制到用户定制目录的 `startup`；
- 默认沿用已有的用户级 `UGII_USER_DIR`；若没有，则使用/设置：
  `%LOCALAPPDATA%\Siemens\Designcenter2612\UserCustomization`。

如果 `UGII_USER_DIR` 已指向其他目录，脚本会沿用那个目录，不会覆盖环境变量指向。`application`、`startup` 是 DC 加载脚本和菜单要求的子目录，文件名不含空格。菜单内部 ID 为 `DC_GC_ATTR_SYNC_MENU`、`DC_GC_ATTR_SYNC_TO_DRAWING`。

### 2. 自动获取 DC 安装目录

不传 `-DesigncenterRoot` 时按以下顺序查找，并要求目录内存在 `NXBIN\ugraf.exe`：

1. 环境变量 `UGII_BASE_DIR`；
2. 注册表 `HKLM\SOFTWARE\Siemens\Designcenter 2612`、`HKLM\SOFTWARE\WOW6432Node\Siemens\Designcenter 2612`、`HKCU\SOFTWARE\Siemens\Designcenter 2612` 下的 `UGII_BASE_DIR`、`INSTALLDIR` 或默认值；
3. 默认路径 `C:\Program Files\Siemens\Designcenter2612`。

都找不到时脚本会报错，可用 `-DesigncenterRoot '实际安装目录'` 显式指定。本机实际检测到 `C:\Program Files\Siemens\Designcenter2612`。

### 3. 备份并覆盖 `Designcenter2612`

- 递归处理 `Designcenter2612` 下全部文件并保持相对路径。
- 目标内容与源文件 **SHA-256 相同**：跳过，不覆盖也不产生冗余备份。
- 目标已存在且内容不同：先复制到
  `backup\install_YYYYMMDD_HHMMSS_fff\Designcenter2612\<相对路径>`，
  对备份再做 SHA-256 校验，确认与原文件一致后才开始覆盖。
- 目标不存在：作为新增文件直接复制，没有旧文件可备份。
- 覆盖时处理安装目录常见的 `ReadOnly` 属性；复制后再次校验 SHA-256，并设置成源文件属性。
- 每次实际产生备份时生成 `backup\install_...\manifest.csv`，包含相对路径、原 SHA-256、替换后 SHA-256、原属性、备份相对路径和备份时间。
- 只改 `Designcenter2612` 覆盖层涉及的安装文件；不会覆盖 `backup` 中已有的旧备份，每次备份使用唯一的时间戳子目录。
- 本次没有覆盖任何旧文件时，不创建空的备份批次目录，重复运行不会堆积空备份。

### 4. 失败回滚

- 所有被覆盖旧文件先备份并校验，之后才写入安装目录。
- 某个文件复制或校验失败时，按相反顺序从本次备份恢复已覆盖文件，并删除本次新增文件。
- 回滚后再次校验恢复文件 SHA-256；若回滚本身失败，会列出路径并打印备份目录供手工恢复。
- 菜单安装先于覆盖。如果后续覆盖失败，脚本会提示菜单已写入，但 `Designcenter2612` 的改动已回滚，可修复问题后重新运行。

## 可选参数

| 参数 | 用途 |
| --- | --- |
| `-DesigncenterRoot <目录>` | 指定 DC 安装目录，绕过自动检测；测试或自动检测失败时使用。 |
| `-BackupRoot <目录>` | 指定备份根目录；默认是脚本所在目录下的 `backup`。 |
| `-InstallRoot <目录>` | 指定菜单/脚本的用户定制目录。默认沿用已保存的 `UGII_USER_DIR`，没有则用默认用户目录。 |
| `-SkipUserEnvironmentVariable` | 只复制菜单/脚本，不写入用户级 `UGII_USER_DIR`。 |
| `-NoPause` | 结束后不等待回车，便于自动化调用。 |

隔离测试示例（不改真实安装目录和用户环境变量）：

```powershell
.\install.ps1 -DesigncenterRoot 'D:\Test\Designcenter2612' `
  -BackupRoot 'D:\Test\backup' -InstallRoot 'D:\Test\UserCustomization' `
  -SkipUserEnvironmentVariable -NoPause
```

## 属性同步脚本功能与规则

脚本等效于：

> GC 工具箱 → GC 数据规范 → 属性工具 → 属性同步 → 主模型到图纸

- 没有属性勾选、模型选择或确认输入框；运行即执行，完成后只显示一次摘要。
- 只同步当前 DC2612 的 `gc_tool.cfg` 中 `PART_ATTRIBUTE_START … END` 列出的属性。默认是 18 个 GB 属性（`DB_PART_NO`、`DB_PART_NAME`、`ORG_NAME`、`DESIGNER`、`WEIGHT`、`DB_PART_MATERIAL` 等）；配置里追加的自定义属性会自动纳入，无需改脚本。
- 自动按主模型图纸的装配组件关系找到唯一主模型；**只读取主模型，不修改主模型**。
- 主模型上**实际存在**的配置属性会同步到图纸：已有同名文本属性则更新，没有则新增。主模型上值为空时也按空值同步。
- 主模型没有设置的配置属性不处理，图纸保持原值，避免清空图纸专用字段。
- 图纸上同名属性若为系统属性、已锁定、数组属性或非文本属性，会跳过并列出原因。写入失败或回读校验不一致的项目也会列入结果，不会伪报成功。
- 核心使用公开的 NXOpen 属性 API，不依赖 GC 内部 DLL，不需要模拟鼠标或 GC 对话框。
- 摘要包含：图纸和主模型、配置文件路径、更新/新增/未变化/跳过/失败数量、更新项的新旧值，以及主模型未设置而保持原值的属性。

### 同步脚本选项（文件顶部）

| 名称 | 默认值 | 说明 |
| --- | --- | --- |
| `AUTO_SAVE` | `False` | 设为 `True` 时，仅在本次确有更新/新增且回读校验通过后保存图纸；保存失败会进入摘要。 |
| `SHOW_MESSAGE_BOX` | `True` | 交互运行是否显示结果框；批处理运行只输出文本。 |
| 环境变量 `GC_TOOL_CFG_PATH` | 未设置 | 可指向另一份 `gc_tool.cfg` 的绝对路径。 |

默认配置依次在 `UGII_BASE_DIR\GCTOOLKIT\prc\gc_tools\configuration\gc_tool.cfg`、`UGII_BASE_DIR\LOCALIZATION\prc\gc_tools\configuration\gc_tool.cfg` 查找；找不到时使用脚本内置的 DC2612 默认 18 项，并在摘要中提示。

### 前置检查

当前没有显示图纸、当前显示的不是主模型图纸、未找到已加载主模型、存在多个主模型、图纸只读或无写权限时，会给出中文提示并在写入前停止。

## 做成直接工具栏按钮或快捷键（可选）

安装并重启后，菜单命令已由 MenuScript 注册。若要少点一次：

1. 在 DC 中打开 **定制**（Customize）；
2. 在“命令”页搜索 `同步属性`；
3. 把 **同步属性（主模型到图纸）** 拖到功能区 / 快速访问工具栏，或到“键盘”页分配快捷键；
4. 保存界面布局。以后点击按钮或按快捷键即可同步。

## 手工安装菜单（不运行一键脚本时）

1. 在 `%LOCALAPPDATA%\Siemens\Designcenter2612\UserCustomization` 下建立 `startup`、`application`。
2. 把 [同步脚本](GC_Attribute_Sync/application/sync_gc_attributes_master_to_drawing.py) 复制到 `application`。
3. 把 [菜单文件](GC_Attribute_Sync/startup/gc_attr_sync.men) 原样（保持 GBK 字节）复制到 `startup`。
4. 设置当前用户环境变量 `UGII_USER_DIR` 为该 `UserCustomization` 目录。
5. 完全退出并重启 DC。

手工步骤只安装菜单/脚本；`Designcenter2612` 覆盖层约 21 个文件仍由 `install.ps1` 备份覆盖，不建议手工逐个复制。

> `gc_attr_sync.men` 是 GBK（代码页 936）无 BOM；用编辑器按 UTF-8 重存会使中文标签乱码。重复运行 `install.ps1` 可恢复包内正确副本。

## 从备份恢复与卸载

### 恢复被覆盖的安装文件

1. 完全退出 DC2612。
2. 打开 `backup\install_时间戳\`，用 `manifest.csv` 找到要恢复的行；备份文件在同一目录的 `Designcenter2612\<相对路径>`。
3. 将需要的备份文件复制回实际安装目录的同名相对路径（目标可能是只读，先清除只读属性）。
4. 重启 DC。不要动 `backup` 中更早的备份批次。

### 卸载菜单

1. 退出 DC。
2. 删除用户定制目录下 `startup\gc_attr_sync.men`、`application\sync_gc_attributes_master_to_drawing.py`。
3. 如果安装前没有其他 `UGII_USER_DIR` 定制，可在“系统属性 → 环境变量”里删除用户变量 `UGII_USER_DIR`。
4. 覆盖层文件如需还原，按上面的 `manifest.csv` 备份批次恢复。

## 若重启后没有看到菜单

- 确认 DC 已**完全退出并重新启动**，不是只关闭图纸。
- 在新的 PowerShell 中检查用户环境变量和文件：

  ```powershell
  [Environment]::GetEnvironmentVariable('UGII_USER_DIR', 'User')
  Get-ChildItem -LiteralPath "$env:LOCALAPPDATA\Siemens\Designcenter2612\UserCustomization\startup"
  ```

  应能看到 `gc_attr_sync.men`，同级 `application` 中应有 `sync_gc_attributes_master_to_drawing.py`。
- 环境变量正确但菜单还没出现，可退出 DC 后注销/重新登录 Windows 再启动。
- 确认 `gc_attr_sync.men` 仍是 GBK 无 BOM，脚本文件名仍为 `sync_gc_attributes_master_to_drawing.py` 且位于 `application`。
- 重新运行 `install.ps1` 可刷新菜单/脚本副本。

## 已做的验证

### 属性同步脚本

用 DC2612 的 `run_journal.exe` 在与工程原文件隔离的副本上实测：

- 改旧图纸的 `WEIGHT`、`DB_PART_NAME`，并只在主模型内存副本中设置 `CHECKER`：正确更新 2 项、新增 1 项（新增项带模板显示别名 `05 - 校对`），其余未变化；再次运行没有更新或新增。
- 保存后在新进程重新打开副本，属性值仍在。
- `AUTO_SAVE=True` 时能自动保存，图纸 `IsModified=False`，重开后值正确。
- 无显示部件时被前置检查拦截；验证仅在隔离副本进行。

### 一键安装

用当前已安装 DC 文件的副本在工作区构造模拟安装目录；只把测试子进程的 `UGII_BASE_DIR` 指向测试目录，没有覆盖真实 `C:\Program Files\Siemens\Designcenter2612`：

- 首次运行：21 个源文件中覆盖 12 个内容不同的已有文件、跳过 9 个相同文件；12 个原文件全部备份，备份哈希及 `manifest.csv` 与原安装文件逐项一致；覆盖后 21 个目标文件哈希与源一致，只读属性按源设置。
- 隔离 `-InstallRoot` + `-SkipUserEnvironmentVariable` 下，`application` 得到脚本、`startup` 得到菜单，哈希与 `GC_Attribute_Sync` 源一致，真实用户级 `UGII_USER_DIR` 未改。
- 再次运行：21 个全部相同，覆盖 0、新增 0、备份 0，`backup` 目录数不变。
- 删除一个目标文件后运行：正确作为“新增 1 个”补回，不多建空备份目录。
- 人工制造后段路径冲突：已成功覆盖 12 个文件后触发失败，脚本自动逐个恢复这 12 个文件，恢复后哈希逐项等于原安装文件，并返回失败提示和备份位置。
- 自动检测在真实环境变量/注册表上核对到 `C:\Program Files\Siemens\Designcenter2612`；普通权限写该目录不可行，脚本会走 UAC 自提权分支，实际写入需用户运行并确认 UAC。

### 快捷键屏蔽工具一键安装

- [install_hotkey_guard.ps1](install_hotkey_guard.ps1) 已分别通过 PowerShell 7 和 Windows PowerShell 5.1 的语法解析。
- 在隔离安装目录、隔离测试注册表项下实测：编译、SHA-256 校验、写入并回读登录自启、启动进程、查看状态、卸载时停止进程并删除自启项均通过；测试过程未覆盖真实安装目录中的程序文件，也未改动真实登录自启项。
- 1.3.0 改用 `IMC_GETCONVERSIONMODE` / `IMC_SETCONVERSIONMODE` 配合 `IMC_SETOPENSTATUS`：切英文时按“清 `NATIVE` → `open=0`”写入，切中文时按“`open=1` → 置 `NATIVE`”写入，避免微软拼音的英文模式回弹。诊断探针实测中英文往返通过，并在切换后 350 ms 与 1.25 秒均确认模式保持（`ime-probe PASS`）；实际 `Ctrl+Space` 的最终键盘效果可在 Designcenter 2612 中按一次确认，日志写入 `%LOCALAPPDATA%\DC2612HotkeyGuard\guard.log`。
- 1.4.0 移除硬编码的 `ugraf.exe` 完整路径，改为按环境变量覆盖、运行中的 `ugraf.exe`、`UGII_BASE_DIR`、注册表、`Program Files` 扫描自动获取，并在未找到时采用前台 `ugraf.exe`。已在本机验证运行进程、`UGII_BASE_DIR`、注册表和安装目录扫描四种来源均解析到实际安装路径。

## 参考

MenuScript 的目录与语法依据 Siemens Designcenter Open 文档：

- [Executing Journals](https://docs.sw.siemens.com/documentation/external/PL20251024323638784/en-US/nx_api/nxopen_prog_guide/iov1734216494843/kui1734216495196/new_menu_executing_journals.html)
- [Adding a Custom Menu to go with the Custom Application](https://docs.sw.siemens.com/documentation/external/PL20251024323638784/en-US/nx_api/nxopen_prog_guide/iov1734216494843/thx1734216497354/genid_adding_a_custom_menu_to_go_with_the_custom_application_25_2561.html)
- [User directories](https://docs.sw.siemens.com/documentation/external/PL20240507114647081/en-US/nx_api/nx/2412/nx_api/en-US/menuscript/id1138136/env_vrbls_user.html)
