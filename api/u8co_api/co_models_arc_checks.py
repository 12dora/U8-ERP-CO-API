"""archives/create、update 的 fields 格式校验的分派：各类档案的检查（桥各档案的登录前校验）按固定顺序排在一起。"""

from __future__ import annotations

from typing import Any

from u8co_api.co_fa_card_write import check_fa_update, check_fa_write
from u8co_api.co_models_arc_partner import check_partner_write
from u8co_api.co_models_arc_rw import check_code_tag, check_exch_write, check_gl_write, is_gl_archive
from u8co_api.co_models_arc_sa import check_sa_write

_PROJECT = "project"


def check_project_write(archive: str, fields: dict[str, Any], template: str | None, creating: bool) -> None:
    """project 新增必须有 citemccode，不收 template（桥 ArcProjectWrite.Check）；额外栏目由桥按项目结构校验。"""
    if archive != _PROJECT:
        return
    if any(tag.lower() == "code" for tag in fields):
        raise ValueError("项目编码不能放在 fields 里")
    if template is not None:
        raise ValueError("项目档案不支持 template")
    if creating and "citemccode" not in fields:
        raise ValueError("新增项目必须给 citemccode（所属末级分类）")
    close = fields.get("bclose")
    if close is not None and close not in (True, False, 0, 1, "0", "1"):
        raise ValueError("bclose 必须是布尔或 0 / 1")


_BATCH_TAGS = frozenset(f"cbatchproperty{number}" for number in range(6, 10))


def check_batch_update(archive: str, fields: dict[str, Any]) -> None:
    """batch_property 只改文本批次属性 cBatchProperty6–9（桥 ArcBatchWrite）。"""
    if archive != "batch_property":
        return
    unknown = sorted(tag for tag in fields if tag.lower() not in _BATCH_TAGS)
    if unknown:
        raise ValueError("batch_property 只能写文本批次属性 cBatchProperty6–9，不能写 " + ", ".join(unknown))


def check_category_write(archive: str, fields: dict[str, Any], template: str | None) -> None:
    """project_category 只收 name，不收 template（桥 ArcProjectCat.Check）。"""
    if archive != "project_category":
        return
    if set(fields) != {"name"}:
        raise ValueError("project_category 只能写 name")
    if template is not None:
        raise ValueError("项目分类不支持 template")


def check_create_fields(archive: str, code: str, fields: dict[str, Any], template: str | None, keyed: bool) -> None:
    """新增：keyed 为 true 的档案（两列主键、汇率）不收 template，总账档案也不收。"""
    check_code_tag(archive, fields, True)
    check_gl_write(archive, code, fields, True)
    check_project_write(archive, fields, template, True)
    check_category_write(archive, fields, template)
    check_sa_write(archive, fields, template, True)
    check_partner_write(archive, code, fields, True)
    check_exch_write(archive, code, fields, True)
    check_fa_write(archive, fields, template)  # 固定资产卡片、设备台账
    if template is not None and (keyed or is_gl_archive(archive)):
        raise ValueError(f"档案 {archive} 不支持 template")


def check_update_fields(archive: str, code: str, fields: dict[str, Any]) -> None:
    check_code_tag(archive, fields, False)
    check_gl_write(archive, code, fields, False)
    check_project_write(archive, fields, None, False)
    check_category_write(archive, fields, None)
    check_sa_write(archive, fields, None, False)
    check_partner_write(archive, code, fields, False)
    check_exch_write(archive, code, fields, False)
    check_batch_update(archive, fields)
    check_fa_update(archive, fields)  # 固定资产卡片只改 name、spec、location、keeper
