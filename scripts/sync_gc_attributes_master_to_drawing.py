# -*- coding: utf-8 -*-
"""一键同步 GC 属性工具中的「主模型 → 图纸」属性。

用法
----
在 Designcenter 2612 中打开并显示主模型图纸（即 ``NX_NON_MASTER=drawing``
的部件），保持主模型已加载，然后播放本日志脚本。

脚本等效于：
    GC 工具箱 → GC 数据规范 → 属性工具 → 属性同步 → 主模型到图纸

同步范围取自当前 DC2612 的 ``gc_tool.cfg`` 中
``PART_ATTRIBUTE_START`` 与 ``PART_ATTRIBUTE_END`` 之间的属性。
脚本只读取、不修改主模型；不弹任何选择对话框，执行完成后给出结果摘要。
默认不自动保存图纸（可将 ``AUTO_SAVE`` 改为 True）。
"""

from __future__ import annotations

import os

import NXOpen


# 默认不保存：脚本只完成属性同步，是否落盘仍由用户决定。
# 如希望真正“一键到底”，可改为 True；即同步成功后自动保存图纸部件。
AUTO_SAVE = False

# 交互式运行时显示结果提示框；批处理（run_journal）只输出文本。
SHOW_MESSAGE_BOX = True

# 可选：设置该环境变量可指定另一份 gc_tool.cfg。
CONFIG_ENV_VAR = "GC_TOOL_CFG_PATH"

# 本机 GC 工具箱的配置文件通常位于以下位置（按顺序查找）。
_CONFIG_RELATIVE_PATHS = (
    ("GCTOOLKIT", "prc", "gc_tools", "configuration", "gc_tool.cfg"),
    ("LOCALIZATION", "prc", "gc_tools", "configuration", "gc_tool.cfg"),
)

# 找不到 gc_tool.cfg 时使用，内容与 DC2612 默认配置一致。
_DEFAULT_ATTRIBUTE_NAMES = (
    "DB_PART_NO",
    "DB_PART_NAME",
    "ORG_NAME",
    "DESIGNER",
    "DESIGNER_DATE",
    "CHECKER",
    "CHECKER_DATE",
    "AUDITOR",
    "AUDITOR_DATE",
    "PROCESS",
    "PROCESS_DATE",
    "STANDARD",
    "STANDARD_DATE",
    "APPROVER",
    "APPROVER_DATE",
    "DB_PART_MATERIAL",
    "WEIGHT",
    "REMARK",
)

_START_MARKER = "KEY_WORD PART_ATTRIBUTE_START"
_END_MARKER = "KEY_WORD PART_ATTRIBUTE_END"
_NON_MASTER_ATTRIBUTE = "NX_NON_MASTER"


class SyncAttributesError(RuntimeError):
    """适合直接展示给用户的同步前检查/结果错误。"""


def _read_config_text(path):
    with open(path, "rb") as stream:
        raw = stream.read()

    if raw.startswith((b"\xff\xfe", b"\xfe\xff")):
        return raw.decode("utf-16")

    for encoding in ("utf-8-sig", "gb18030"):
        try:
            return raw.decode(encoding)
        except UnicodeDecodeError:
            pass
    return raw.decode("mbcs")


def parse_attribute_names(config_text):
    """从 gc_tool.cfg 文本中提取 PART_ATTRIBUTE 段的属性名（第二列）。"""
    names = []
    seen = set()
    inside = False
    found_section = False

    for raw_line in config_text.splitlines():
        line = raw_line.strip().lstrip("\ufeff").strip()
        if not line or line.startswith("!"):
            continue

        marker = " ".join(line.upper().split())
        if marker == _START_MARKER:
            inside = True
            found_section = True
            continue
        if marker == _END_MARKER and inside:
            inside = False
            break
        if not inside:
            continue

        fields = [field.strip() for field in line.split(",")]
        if len(fields) < 2:
            continue
        name = fields[1]
        if name and name not in seen:
            names.append(name)
            seen.add(name)

    if not found_section or not names:
        raise SyncAttributesError(
            "gc_tool.cfg 中没有找到有效的 PART_ATTRIBUTE_START/END 属性配置。"
        )
    return names


def _session_base_dir(session):
    base_dir = os.environ.get("UGII_BASE_DIR")
    if base_dir:
        return base_dir
    try:
        return session.GetEnvironmentVariableValue("UGII_BASE_DIR")
    except Exception:
        return None


def _find_config_path(session):
    override = os.environ.get(CONFIG_ENV_VAR)
    if override:
        override = os.path.abspath(os.path.expandvars(override.strip().strip('"')))
        if not os.path.isfile(override):
            raise SyncAttributesError(
                "环境变量 %s 指向的配置文件不存在：\n%s" % (CONFIG_ENV_VAR, override)
            )
        return override

    base_dir = _session_base_dir(session)
    if base_dir:
        for relative_path in _CONFIG_RELATIVE_PATHS:
            candidate = os.path.join(base_dir, *relative_path)
            if os.path.isfile(candidate):
                return candidate
    return None


def load_attribute_names(session):
    """返回 (属性名称列表, 配置文件路径或 None, 提示信息或 None)。"""
    config_path = _find_config_path(session)
    if config_path is None:
        return (
            list(_DEFAULT_ATTRIBUTE_NAMES),
            None,
            "未找到 gc_tool.cfg，已使用 DC2612 默认属性清单。",
        )
    return parse_attribute_names(_read_config_text(config_path)), config_path, None


def _attribute_map(part):
    # GetUserAttributes() 返回实际已设置的部件属性；未设置的模板不会出现在结果中。
    result = {}
    for info in part.GetUserAttributes():
        # 配置文件中的属性均为单值属性，同名数组属性不作为普通属性处理。
        if info.Title not in result:
            result[info.Title] = info
    return result


def _is_drawing(part):
    info = _attribute_map(part).get(_NON_MASTER_ATTRIBUTE)
    if info is None:
        return False
    return str(info.StringValue).strip().lower() == "drawing"


def find_master_model(drawing):
    """从主模型图纸装配关系中找出唯一的主模型部件。"""
    try:
        root = drawing.ComponentAssembly.RootComponent
    except Exception as exc:
        raise SyncAttributesError("无法读取图纸的装配关系：%s" % exc) from exc

    if root is None:
        raise SyncAttributesError("当前图纸中没有主模型组件，请确认主模型已加载。")

    masters = []
    seen_tags = set()
    try:
        children = list(root.GetChildren())
    except Exception as exc:
        raise SyncAttributesError("无法读取图纸的主模型组件：%s" % exc) from exc

    for component in children:
        try:
            prototype = component.Prototype
        except Exception:
            # 未加载组件无法取得原型；由后面的“未找到主模型”统一提示。
            continue
        if not isinstance(prototype, NXOpen.Part):
            continue
        if prototype.Tag == drawing.Tag or _is_drawing(prototype):
            continue
        if prototype.Tag not in seen_tags:
            masters.append(prototype)
            seen_tags.add(prototype.Tag)

    if not masters:
        raise SyncAttributesError(
            "未找到已加载的主模型组件。\n"
            "请先加载该图纸对应的主模型，或确认当前显示的是主模型图纸部件。"
        )
    if len(masters) > 1:
        names = "、".join(master.Leaf for master in masters)
        raise SyncAttributesError(
            "当前图纸中检测到多个主模型：\n%s\n"
            "为避免写错属性，脚本已停止。请只保留一个主模型后再试。" % names
        )
    return masters[0]


def _short(value, limit=54):
    text = str(value).replace("\r", " ").replace("\n", " ").strip()
    if not text:
        return "（空）"
    if len(text) > limit:
        return text[: limit - 1] + "…"
    return text


def _exception_text(exc, limit=160):
    text = " ".join(str(exc).split())
    if len(text) > limit:
        text = text[: limit - 1] + "…"
    return text


def synchronize_attributes(session=None):
    """执行同步并返回结果字典；不弹窗，便于复用或自动化测试。"""
    session = session or NXOpen.Session.GetSession()
    drawing = session.Parts.Display
    if drawing is None:
        raise SyncAttributesError(
            "当前没有打开的图纸部件。\n请先打开主模型图纸，再运行本脚本。"
        )

    if not isinstance(drawing, NXOpen.Part) or not _is_drawing(drawing):
        active_name = drawing.Leaf if drawing is not None else "（无）"
        raise SyncAttributesError(
            "当前显示的不是主模型图纸部件。\n"
            "当前部件：%s\n"
            "请激活主模型图纸（例如 *_dwg1.prt）后再运行。" % active_name
        )

    if drawing.IsReadOnly or not drawing.HasWriteAccess:
        raise SyncAttributesError("当前图纸是只读的，无法写入属性。\n%s" % drawing.FullPath)

    master = find_master_model(drawing)
    attribute_names, config_path, config_notice = load_attribute_names(session)

    master_attributes = _attribute_map(master)
    drawing_attributes = _attribute_map(drawing)

    updated = []       # (名称, 旧值, 新值)
    added = []         # (名称, 新值)
    unchanged = []     # 名称
    missing_on_master = []
    skipped = []       # (名称, 原因)
    failed = []        # (名称, 原因)

    # 先完成全部判断，再写入，避免判断到一半时图纸已被部分修改。
    pending_updates = []
    pending_additions = []
    for title in attribute_names:
        source = master_attributes.get(title)
        if source is None:
            # 主模型没有设置的属性不改动图纸，避免把绘图专用字段清空。
            missing_on_master.append(title)
            continue
        if source.Array:
            skipped.append((title, "主模型中的同名属性是数组属性"))
            continue

        new_value = source.StringValue
        if new_value is None:
            new_value = ""
        target = drawing_attributes.get(title)
        if target is None:
            pending_additions.append((title, new_value))
            continue

        if target.Array or target.Type != NXOpen.NXObject.AttributeType.String:
            skipped.append((title, "图纸中的同名属性不是单值文本属性"))
            continue
        if target.Locked or target.OwnedBySystem:
            if target.StringValue == new_value:
                unchanged.append(title)
            else:
                skipped.append((title, "图纸中的同名属性已锁定或为系统属性"))
            continue
        if target.StringValue == new_value:
            unchanged.append(title)
        else:
            pending_updates.append((title, target.StringValue, new_value))

    # 写入。使用字符串用户属性，与 GC 属性同步写入的文本属性类型一致。
    for title, old_value, new_value in pending_updates:
        try:
            drawing.SetUserAttribute(
                title, -1, new_value, NXOpen.Update.Option.Now
            )
        except Exception as exc:
            failed.append((title, "写入失败：" + _exception_text(exc)))
        else:
            updated.append((title, old_value, new_value))

    for title, new_value in pending_additions:
        try:
            drawing.SetUserAttribute(
                title, -1, new_value, NXOpen.Update.Option.Now
            )
        except Exception as exc:
            failed.append((title, "新增失败：" + _exception_text(exc)))
        else:
            added.append((title, new_value))

    # 回读校验，确认 NX 会话中的值确实已经更新。
    expected = {}
    expected.update({title: new_value for title, _old, new_value in updated})
    expected.update({title: new_value for title, new_value in added})
    if expected:
        actual = _attribute_map(drawing)
        for title, new_value in expected.items():
            info = actual.get(title)
            if info is None or info.StringValue != new_value:
                failed.append((title, "回读校验失败，属性值未按预期写入"))
                updated = [entry for entry in updated if entry[0] != title]
                added = [entry for entry in added if entry[0] != title]

    saved = False
    save_note = None
    if AUTO_SAVE and (updated or added):
        try:
            status = drawing.Save(
                NXOpen.BasePart.SaveComponents.FalseValue,
                NXOpen.BasePart.CloseAfterSave.FalseValue,
            )
            if status.NumberUnsavedParts:
                save_note = (
                    "属性已写入，但保存图纸时有 %d 个部件未保存成功。"
                    % status.NumberUnsavedParts
                )
            elif drawing.IsModified:
                save_note = "属性已写入，但图纸仍处于已修改状态，请手动保存。"
            else:
                saved = True
        except Exception as exc:
            save_note = "属性已写入，但保存图纸失败：" + _exception_text(exc)

    return {
        "drawing": drawing.Leaf,
        "drawing_path": drawing.FullPath,
        "master": master.Leaf,
        "master_path": master.FullPath,
        "config_path": config_path,
        "config_notice": config_notice,
        "updated": updated,
        "added": added,
        "unchanged": unchanged,
        "missing_on_master": missing_on_master,
        "skipped": skipped,
        "failed": failed,
        "saved": saved,
        "save_note": save_note,
    }


def format_summary(result):
    lines = [
        "图纸：%s" % result["drawing"],
        "主模型：%s" % result["master"],
    ]
    if result["config_path"]:
        lines.append("属性清单：%s" % result["config_path"])
    if result["config_notice"]:
        lines.append("提示：%s" % result["config_notice"])

    lines.append("")
    lines.append(
        "更新 %d 项，新增 %d 项，未变化 %d 项，跳过 %d 项，失败 %d 项。"
        % (
            len(result["updated"]),
            len(result["added"]),
            len(result["unchanged"]),
            len(result["skipped"]),
            len(result["failed"]),
        )
    )

    if result["updated"]:
        lines.append("")
        lines.append("已更新：")
        for title, old_value, new_value in result["updated"]:
            lines.append(
                "  %s：%s → %s"
                % (title, _short(old_value), _short(new_value))
            )
    if result["added"]:
        lines.append("")
        lines.append("已新增：")
        for title, new_value in result["added"]:
            lines.append("  %s：%s" % (title, _short(new_value)))
    if result["skipped"]:
        lines.append("")
        lines.append("已跳过：")
        for title, reason in result["skipped"]:
            lines.append("  %s：%s" % (title, reason))
    if result["failed"]:
        lines.append("")
        lines.append("失败（请检查后重试）：")
        for title, reason in result["failed"]:
            lines.append("  %s：%s" % (title, reason))
    if result["missing_on_master"]:
        lines.append("")
        lines.append(
            "主模型未设置、图纸保持原值 %d 项：%s"
            % (
                len(result["missing_on_master"]),
                "、".join(result["missing_on_master"]),
            )
        )

    lines.append("")
    if result["save_note"]:
        lines.append(result["save_note"])
    elif result["saved"]:
        lines.append("图纸已保存。")
    elif result["updated"] or result["added"]:
        lines.append("图纸已修改，请按 Ctrl+S 保存。")
    elif result["failed"]:
        lines.append("没有可确认成功的修改，图纸属性未按预期同步。")
    else:
        lines.append("图纸属性已是最新，无需修改。")
    return "\n".join(lines)


def _show_message(title, message, is_error=False):
    session = NXOpen.Session.GetSession()
    if session.IsBatch or not SHOW_MESSAGE_BOX:
        print("\n" + title + "\n" + message)
        return
    try:
        message_type = (
            NXOpen.NXMessageBox.DialogType.Error
            if is_error
            else NXOpen.NXMessageBox.DialogType.Information
        )
        NXOpen.NXMessageBox.Show(title, message_type, message)
    except Exception:
        # 极少数会话中 UI 服务不可用，至少保证结果可见。
        print("\n" + title + "\n" + message)


def main():
    """NX/Designcenter 日志入口。"""
    title = "GC 属性同步（主模型 → 图纸）"
    try:
        result = synchronize_attributes()
        message = format_summary(result)
        _show_message(title, message, is_error=bool(result["failed"]))
        return 1 if result["failed"] else 0
    except SyncAttributesError as exc:
        _show_message(title + " - 未执行", str(exc), is_error=True)
        return 1
    except Exception as exc:
        _show_message(
            title + " - 执行异常",
            "执行过程中出现未预期错误：\n%s" % _exception_text(exc, 500),
            is_error=True,
        )
        return 1


if __name__ == "__main__":
    main()
