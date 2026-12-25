# 在 DC2612 主菜单增加「GC 属性同步」一键命令

本目录提供可直接安装的 MenuScript 定制文件，不修改 DC 安装目录。
安装后，DC2612 主菜单会多出：

> **GC 属性同步 → 同步属性（主模型到图纸）**

点击该菜单项即执行上一任务交付的同步脚本，不再需要每次“播放日志”选择文件。

## 安装（推荐）

1. **完全退出** Designcenter 2612（定制文件只在 DC 启动时加载）。
2. 在仓库根目录运行：

   ```powershell
   pwsh -NoProfile -ExecutionPolicy Bypass -File .\customization\install.ps1
   ```

3. 重新启动 Designcenter 2612。打开并显示主模型图纸、保持主模型已加载，点击 **GC 属性同步 → 同步属性（主模型到图纸）**。

安装脚本做三件事：

- 把 [同步脚本](../scripts/sync_gc_attributes_master_to_drawing.py) 复制到
  `%LOCALAPPDATA%\Siemens\Designcenter2612\UserCustomization\application\sync_gc_attributes_master_to_drawing.py`；
- 把 [菜单文件](startup/gc_attr_sync.men) 复制到上面的 `...\UserCustomization\startup\gc_attr_sync.men`；
- 为当前 Windows 用户设置 `UGII_USER_DIR=%LOCALAPPDATA%\Siemens\Designcenter2612\UserCustomization`（仅用户环境变量，不改系统级环境变量，不需要管理员权限）。

若已有其他 `UGII_USER_DIR` 定制，安装脚本默认沿用该目录，把本功能的两个文件放入它的 `application`、`startup` 子目录，不会覆盖环境变量指向。安装脚本不会改动 DC 安装目录；重复运行会更新安装的两个文件。

> 安装脚本已用 `-SkipUserEnvironmentVariable` 在工作区的隔离目录验证了复制结果。实际写入用户环境变量并重启 DC 的步骤，请在你的 DC 关闭后运行上述命令完成。

## 参数

```powershell
# 安装到已有定制目录，只复制文件，不写用户环境变量
pwsh -NoProfile -ExecutionPolicy Bypass -File .\customization\install.ps1 -InstallRoot 'D:\MyDcCustom' -SkipUserEnvironmentVariable
```

## 想要直接一个工具栏按钮（可选）

重启后，菜单命令已经可以由 MenuScript 加载。若想少点一次，可在 DC 中打开 **定制**（即 `Customize`）：

1. 在“命令”页的“搜索”框输入 `同步属性` 或 `GC 属性同步`；
2. 在结果中把 **同步属性（主模型到图纸）** 拖到功能区 / 快速访问工具栏，或在该对话框分配一个快捷键；
3. 关闭定制并保存界面布局。以后点击工具栏按钮或按快捷键即可执行。

这一步只是把已由 MenuScript 注册的命令做成 DC 界面按钮，不是再次复制脚本。

## 文件说明

- `startup/gc_attr_sync.men`：MenuScript 菜单定义。**文件为 GBK（代码页 936）无 BOM 编码**，因为 DC 的 MenuScript 按本地 ANSI 代码页读取中文标签；用编辑器改成 UTF-8 可能乱码。若需修改，请选择 GBK/ANSI 保存。菜单内部 ID 为 `DC_GC_ATTR_SYNC_MENU`、`DC_GC_ATTR_SYNC_TO_DRAWING`，与内置命令不重名。
- `install.ps1`：安装/更新脚本。只写用户定制目录和用户级 `UGII_USER_DIR`。
- 同步脚本以仓库的 [scripts/sync_gc_attributes_master_to_drawing.py](../scripts/sync_gc_attributes_master_to_drawing.py) 为源文件；每次运行安装脚本都会复制最新版到 DC 的 `application` 目录。

## 手工安装（不用安装脚本）

1. 创建目录 `%LOCALAPPDATA%\Siemens\Designcenter2612\UserCustomization\startup` 和 `...\application`。
2. 把 [scripts/sync_gc_attributes_master_to_drawing.py](../scripts/sync_gc_attributes_master_to_drawing.py) 复制到 `application`（文件名不要含空格）。
3. 把 [customization/startup/gc_attr_sync.men](startup/gc_attr_sync.men) 原样（保持 GBK 字节）复制到 `startup`。
4. 在 Windows 用户环境变量中新建 `UGII_USER_DIR`，值为 `%LOCALAPPDATA%\Siemens\Designcenter2612\UserCustomization`。
5. 完全退出并重启 DC。

无需编辑 `<UGII_BASE_DIR>\UGII\menus\custom_dirs.dat`，也无需修改 `ugii_env.dat`；DC 启动时会读取 `UGII_USER_DIR` 下的 `startup` 与 `application`。

## 卸载

1. 退出 DC。
2. 删除上面 `UserCustomization\startup\gc_attr_sync.men` 和 `...\application\sync_gc_attributes_master_to_drawing.py`。
3. 如果安装前没有其他 `UGII_USER_DIR` 定制，可在“系统属性 → 环境变量”里删除用户变量 `UGII_USER_DIR`（或让值为空），再重启 DC。

## 若重启后菜单未出现

- 确认 DC 已**完全退出并重新启动**，不是只关掉图纸窗口。
- 在**新开的** PowerShell 中检查：

  ```powershell
  [Environment]::GetEnvironmentVariable('UGII_USER_DIR', 'User')
  Get-ChildItem -LiteralPath "$env:LOCALAPPDATA\Siemens\Designcenter2612\UserCustomization\startup"
  ```

  应能看到定制目录和 `gc_attr_sync.men`。
- 若环境变量正确但仍未加载，退出 DC 后重新登录 Windows，再启动 DC。
- 检查 `gc_attr_sync.men` 是否仍是 GBK 无 BOM；不要用 UTF-8 重新保存。
- 确认同步脚本文件名仍为 `sync_gc_attributes_master_to_drawing.py` 且位于 `application` 子目录。

## 参考依据

做法依据 Siemens Designcenter Open 文档：

- [Executing Journals](https://docs.sw.siemens.com/documentation/external/PL20251024323638784/en-US/nx_api/nxopen_prog_guide/iov1734216494843/kui1734216495196/new_menu_executing_journals.html)：Python 日志作为按钮 `ACTIONS`，日志必须放在 `application` 目录。
- [Adding a Custom Menu to go with the Custom Application](https://docs.sw.siemens.com/documentation/external/PL20251024323638784/en-US/nx_api/nxopen_prog_guide/iov1734216494843/thx1734216497354/genid_adding_a_custom_menu_to_go_with_the_custom_application_25_2561.html)：`EDIT UG_GATEWAY_MAIN_MENUBAR`、`TOP_MENU`、`CASCADE_BUTTON`、`MENU`、`BUTTON`、`ACTIONS` 的结构。
- [User directories](https://docs.sw.siemens.com/documentation/external/PL20240507114647081/en-US/nx_api/nx/2412/nx_api/en-US/menuscript/id1138136/env_vrbls_user.html)：`UGII_USER_DIR` 下的 `startup` 放菜单文件、`application` 放动作脚本。
