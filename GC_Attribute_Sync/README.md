# GC 属性同步（主模型 → 图纸）— DC2612 一键菜单版

整个 `GC_Attribute_Sync` 文件夹就是一个自包含的交付包：同步脚本、菜单定义、安装器和说明都在这里，不再依赖仓库其他目录。可以整体复制到其他位置或压缩后分发。

```text
GC_Attribute_Sync/
├─ application/
│  └─ sync_gc_attributes_master_to_drawing.py   ← 属性同步 Python 日志脚本
├─ startup/
│  └─ gc_attr_sync.men                          ← MenuScript 自定义菜单
├─ install.ps1                                  ← 安装/更新脚本
└─ README.md
```

`application`、`startup` 是 Designcenter 用户定制要求的两个子目录；它们和安装器都在同一个顶层文件夹内。

## 一键安装

1. **完全退出** Designcenter 2612（菜单只在 DC 启动时加载）。
2. 在本目录打开 PowerShell，运行：

   ```powershell
   pwsh -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
   ```

   也可以写绝对路径：

   ```powershell
   pwsh -NoProfile -ExecutionPolicy Bypass -File 'D:\Documents\Workspace\nx-drawing-template\GC_Attribute_Sync\install.ps1'
   ```

3. 重新启动 Designcenter 2612。主菜单会出现：

   > **GC 属性同步 → 同步属性（主模型到图纸）**

4. 打开并**显示**主模型图纸（如 `*_dwg1.prt`），保持主模型已加载，点击该菜单项即可同步属性。完成后弹出结果摘要；默认不保存，确认后按 `Ctrl+S`。

安装器只做以下三件事：

- 把 `application\sync_gc_attributes_master_to_drawing.py` 复制到用户定制目录的 `application`；
- 把 `startup\gc_attr_sync.men` 原样复制到用户定制目录的 `startup`；
- 若当前用户还没有 `UGII_USER_DIR`，将它设为 `%LOCALAPPDATA%\Siemens\Designcenter2612\UserCustomization`。这是当前用户的环境变量，不需要管理员权限，也不修改 DC 安装目录。

如果已有其他 `UGII_USER_DIR` 定制，安装器默认沿用该目录，只把本功能的两个文件复制进去，不会覆盖环境变量指向。重复运行会更新这两个文件。

> 本机已经运行过安装器，`UGII_USER_DIR` 指向 `UserCustomization`。本次只是把仓库交付文件合并到 `GC_Attribute_Sync`；以后改了脚本或菜单，再运行本目录的 `install.ps1` 即可刷新到 DC。

## 脚本功能与同步规则

脚本等价于：

> GC 工具箱 → GC 数据规范 → 属性工具 → 属性同步 → 主模型到图纸

- 没有属性勾选、模型选择或确认输入框；运行即执行。完成后仅显示一次摘要。
- 只同步当前 DC2612 的 `gc_tool.cfg` 中 `PART_ATTRIBUTE_START … END` 列出的属性。默认是 18 个 GB 属性（`DB_PART_NO`、`DB_PART_NAME`、`ORG_NAME`、`DESIGNER`、`WEIGHT`、`DB_PART_MATERIAL` 等）；在配置里追加的自定义属性会自动纳入，无需改脚本。
- 自动根据主模型图纸的装配组件关系找到唯一主模型；**只读取主模型，不修改主模型**。
- 主模型上**实际存在**的配置属性会同步到图纸：已有同名文本属性则更新，没有则在图纸上新增。主模型上该属性值为空时，也按空值同步。
- 主模型没有设置的配置属性不处理，图纸保持原值，避免清空图纸专用字段。
- 图纸上同名属性若为系统属性、已锁定、数组属性或非文本属性，会跳过并列出原因。写入失败或回读校验不一致的项目也会列入结果，不会伪报成功。
- 核心只使用公开的 NXOpen 属性 API，不依赖 GC 内部 DLL，不需要模拟菜单或鼠标。
- 摘要包括：图纸和主模型、使用的配置文件路径、更新/新增/未变化/跳过/失败数量、已更新属性的新旧值，以及主模型未设置而保持原值的属性。

### 可调选项（脚本顶部）

| 名称 | 默认值 | 说明 |
| --- | --- | --- |
| `AUTO_SAVE` | `False` | 设为 `True` 时，仅在本次确有更新/新增且回读校验通过后保存图纸；保存失败会进入摘要。 |
| `SHOW_MESSAGE_BOX` | `True` | 交互运行是否显示结果框；批处理运行只输出文本。 |
| 环境变量 `GC_TOOL_CFG_PATH` | 未设置 | 可指向另一份 `gc_tool.cfg` 的绝对路径。 |

默认配置依次在 `UGII_BASE_DIR\GCTOOLKIT\prc\gc_tools\configuration\gc_tool.cfg`、`UGII_BASE_DIR\LOCALIZATION\prc\gc_tools\configuration\gc_tool.cfg` 查找；找不到时使用脚本内置的 DC2612 默认 18 项，并在摘要中提示。

### 前置检查

当前没有显示图纸、当前显示的不是主模型图纸、未找到已加载主模型、存在多个主模型、图纸只读或无写权限时，会给出中文提示并在写入前停止。

## 不安装菜单时直接运行脚本

在 DC 中通过“开发人员 → 操作记录 → 播放”选择 `application\sync_gc_attributes_master_to_drawing.py` 即可。安装菜单后不需要再这样操作。

也可以只是执行下面命令把同步脚本复制到已有的用户定制目录，不写入用户环境变量：

```powershell
.\install.ps1 -InstallRoot 'C:\Users\Haraella\AppData\Local\Siemens\Designcenter2612\UserCustomization' -SkipUserEnvironmentVariable
```

## 想要直接一个工具栏按钮或快捷键（可选）

安装并重启后，菜单命令已由 MenuScript 注册。若想少点一次：

1. 在 DC 中打开 **定制**（Customize）；
2. 在“命令”页搜索 `同步属性`；
3. 把 **同步属性（主模型到图纸）** 拖到功能区 / 快速访问工具栏，或在“键盘”页分配快捷键；
4. 保存界面布局。以后点击按钮或按快捷键即可同步。

这一步只是使用 DC 的界面定制工具布置已注册命令，不需要再复制脚本。

## 文件说明

- `application\sync_gc_attributes_master_to_drawing.py`：同步脚本源文件，也是安装时复制的文件。默认 `AUTO_SAVE=False`，故点菜单后还需要按 `Ctrl+S`；想完全自动保存就把它改为 `True`。
- `startup\gc_attr_sync.men`：MenuScript 菜单定义。**编码为 GBK（代码页 936）、无 BOM**，因为 DC 的 MenuScript 按本地 ANSI 代码页读取中文标签；如果编辑器按 UTF-8 重存，中文可能乱码。内部 ID 是 `DC_GC_ATTR_SYNC_MENU`、`DC_GC_ATTR_SYNC_TO_DRAWING`，不会和内置命令重名。
- `install.ps1`：只需要本文件夹内的上面两个文件。支持 `-InstallRoot <目录>` 和 `-SkipUserEnvironmentVariable`（仅复制、不写用户环境变量）。

## 手工安装（不用安装器）

1. `%LOCALAPPDATA%\Siemens\Designcenter2612\UserCustomization` 下创建 `startup`、`application`。
2. 把 `application\sync_gc_attributes_master_to_drawing.py` 复制到安装目录的 `application`（文件名不要含空格）。
3. 把 `startup\gc_attr_sync.men` 原样（保持 GBK 字节）复制到安装目录的 `startup`。
4. 设置当前用户的 `UGII_USER_DIR` 为 `%LOCALAPPDATA%\Siemens\Designcenter2612\UserCustomization`。
5. 完全退出并重启 DC。

无需编辑 `<UGII_BASE_DIR>\UGII\menus\custom_dirs.dat` 或 `ugii_env.dat`。

## 卸载

1. 退出 DC。
2. 删除用户定制目录 `startup\gc_attr_sync.men`、`application\sync_gc_attributes_master_to_drawing.py`。
3. 如果安装前没有其他 `UGII_USER_DIR` 定制，可在“系统属性 → 环境变量”里删除用户变量 `UGII_USER_DIR`，再启动 DC。

## 若重启后没有看到菜单

- 确认 DC 已**完全退出并重新启动**，不是只关闭图纸。
- 在**新开的** PowerShell 中确认：

  ```powershell
  [Environment]::GetEnvironmentVariable('UGII_USER_DIR', 'User')
  Get-ChildItem -LiteralPath "$env:USERPROFILE\AppData\Local\Siemens\Designcenter2612\UserCustomization\startup"
  ```

  应能看到 `gc_attr_sync.men`，且同级的 `application` 中有 `sync_gc_attributes_master_to_drawing.py`。
- 若环境变量正确但菜单还没出现，退出 DC 后注销/重新登录 Windows 再启动。
- `gc_attr_sync.men` 必须是 GBK 无 BOM；重复运行本目录的 `install.ps1` 可以恢复正确副本。
- 同步脚本文件名必须保持 `sync_gc_attributes_master_to_drawing.py`，并位于 `application` 子目录。

## 已做的验证

用 DC2612 的 `run_journal.exe` 在与工程原文件隔离的副本上实测：

- 故意改旧图纸的 `WEIGHT`、`DB_PART_NAME`，并只在主模型内存副本中设置 `CHECKER`：正确更新 2 项、新增 1 项（新增项带模板显示别名 `05 - 校对`），其余未变化；再次运行没有任何更新或新增。
- 保存后在新进程重开副本，属性值仍在。
- `AUTO_SAVE=True` 时能自动保存，图纸 `IsModified=False`，重开后值正确。
- 无显示部件时被前置检查拦截；验证只在隔离副本进行。
- 安装器复制逻辑在独立目录用 `-SkipUserEnvironmentVariable` 实测过，复制后的脚本哈希与源一致。

## 参考

MenuScript 的目录与语法依据 Siemens Designcenter Open 文档：

- [Executing Journals](https://docs.sw.siemens.com/documentation/external/PL20251024323638784/en-US/nx_api/nxopen_prog_guide/iov1734216494843/kui1734216495196/new_menu_executing_journals.html)
- [Adding a Custom Menu to go with the Custom Application](https://docs.sw.siemens.com/documentation/external/PL20251024323638784/en-US/nx_api/nxopen_prog_guide/iov1734216494843/thx1734216497354/genid_adding_a_custom_menu_to_go_with_the_custom_application_25_2561.html)
- [User directories](https://docs.sw.siemens.com/documentation/external/PL20240507114647081/en-US/nx_api/nx/2412/nx_api/en-US/menuscript/id1138136/env_vrbls_user.html)
