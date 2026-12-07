"""历史单据表头修正 /v1/co/vouchers/head_fix：只改已审核发货单的收货地址编码和业务员，并同步下游销售出库单、发票。

走专用受控 SQL，不经单据修改（vouchers/update）：已审核且已有下游单据的发货单，U8 客户端不让改这两项。
金额、数量、日期、部门、总账、单据状态一律不动。
"""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, Field, StrictInt, StrictStr, ValidationInfo, field_validator, model_validator

from u8co_api.co_models import _ID_MAX, CoAuth
from u8co_api.co_models_arc_cus import check_text
from u8co_api.co_models_dry import DryRunFlag
from u8co_api.co_models_gl import PASS, Scalar

HEAD_FIX_KEYS = ("addr_code", "person_code")
# 写入值的最长字符数（DispatchList.caddcode nvarchar(30)、cPersonCode nvarchar(20)）。
_LIMIT = {"addr_code": 30, "person_code": 20}
# undo：字段 → 允许列出的下游表（Ar_Detail 只随业务员改）；每个列表最多 500 个主键。
_UNDO_TABLES = {
    "addr_code": ("rdrecord32", "SaleBillVouch"),
    "person_code": ("rdrecord32", "SaleBillVouch", "Ar_Detail"),
}
_UNDO_MAX = 500
UndoRows = dict[str, dict[str, list[StrictInt]]]

HEAD_FIX_HELP = (
    "修正已审核发货单的收货地址编码（addr_code）、业务员（person_code），并同步下游销售出库单和销售发票，不改金额、数量。"
    "必须用 expect 给出表头当前值，回滚时把响应的 undo 原样放回请求。"
)


def _check_fields(fields: dict[str, str]) -> None:
    if not fields:
        raise ValueError("fields 至少要有一项")
    unknown = sorted(set(fields) - set(HEAD_FIX_KEYS))
    if unknown:
        raise ValueError(f"fields 有不认识的键: {', '.join(unknown)}；可用 {'、'.join(HEAD_FIX_KEYS)}")
    for key, value in fields.items():
        # addr_code 允许空串（清空）；person_code 不能为空。
        if value == "" and key == "person_code":
            raise ValueError("fields.person_code 不能为空")
        check_text(value, f"fields.{key}", _LIMIT[key])


def _check_expect(fields: dict[str, str], expect: dict[str, str]) -> None:
    missing = [key for key in fields if key not in expect]
    if missing:
        raise ValueError(f"expect 必须给出 {'、'.join(missing)} 的当前值；空串表示当前为空")
    extra = sorted(set(expect) - set(fields))
    if extra:
        raise ValueError(f"expect 有不在 fields 里的键: {', '.join(extra)}")
    for key, value in expect.items():
        # 当前值只核对，不要求写法合规（旧数据可以有首尾空白）。
        check_text(value, f"expect.{key}", _LIMIT[key], trimmed=False)


def _check_undo(fields: dict[str, str], undo: UndoRows) -> None:
    extra = sorted(set(undo) - set(fields))
    unknown = [key for key in extra if key not in _UNDO_TABLES]
    if unknown:
        raise ValueError(f"undo 有不认识的键: {', '.join(unknown)}；可用 {'、'.join(HEAD_FIX_KEYS)}")
    if extra:
        raise ValueError(f"undo 有不在 fields 里的键: {', '.join(extra)}")
    for key, tables in undo.items():
        bad = sorted(set(tables) - set(_UNDO_TABLES[key]))
        if bad:
            raise ValueError(f"undo.{key} 有不认识的表: {', '.join(bad)}；可用 {'、'.join(_UNDO_TABLES[key])}")
        for table, ids in tables.items():
            _check_ids(f"undo.{key}.{table}", ids)


def _check_ids(where: str, ids: list[int]) -> None:
    if len(ids) > _UNDO_MAX:
        raise ValueError(f"{where} 最多 {_UNDO_MAX} 个主键")
    if any(not 0 < item <= _ID_MAX for item in ids):
        raise ValueError(f"{where} 的主键必须是 1 到 {_ID_MAX} 的整数")
    if len(set(ids)) != len(ids):
        raise ValueError(f"{where} 有重复的主键")


class VoucherHeadFixIn(CoAuth):
    type: Literal["dispatch"] = Field(..., description="单据类型，目前只收 dispatch（发货单，红蓝字都可）")
    id: int = Field(..., gt=0, le=_ID_MAX, description="发货单主键（DispatchList.DLID），1 到 2147483647")
    fields: dict[str, StrictStr] = Field(
        description="要改的表头列：addr_code 收货地址编码（空串清空）、person_code 业务员编码（不能为空）",
        examples=[{"addr_code": "02", "person_code": "P900002"}],
    )
    expect: dict[str, StrictStr] = Field(
        description="fields 里每一项的表头当前值；空串表示当前为空",
        examples=[{"addr_code": "01", "person_code": "P900001"}],
    )
    undo: UndoRows | None = Field(
        None,
        description=(
            "回滚时放入正向响应的 undo：字段 → 表（rdrecord32、SaleBillVouch，业务员另有 Ar_Detail）→ 主键列表。"
            "给了就只恢复列出的下游行；键须是 fields 的子集，每个列表最多 500 个且不重复"
        ),
        examples=[{"addr_code": {"rdrecord32": [900000002], "SaleBillVouch": [900000003]}}],
    )
    dry_run: DryRunFlag = False

    def audit_ref(self) -> str:
        return f"dispatch:{self.id}"

    # fields 单独校验，出错时响应能指出字段 fields（模型级校验只报「请求参数无效」）。
    @field_validator("fields")
    @classmethod
    def _fields_ok(cls, value: dict[str, str]) -> dict[str, str]:
        _check_fields(value)
        return value

    # undo 的键要对照 fields；fields 自己出错时不再重复报。
    @field_validator("undo")
    @classmethod
    def _undo_ok(cls, value: UndoRows | None, info: ValidationInfo) -> UndoRows | None:
        fields = info.data.get("fields")
        if value is not None and fields is not None:
            _check_undo(fields, value)
        return value

    @model_validator(mode="after")
    def _check(self) -> VoucherHeadFixIn:
        _check_expect(self.fields, self.expect)
        return self


class VoucherHeadFixOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否已完成")
    type: Scalar = Field(None, description="单据类型")
    id: Scalar = Field(None, description="发货单主键")
    code: Scalar = Field(None, description="发货单号")
    changed: bool | None = Field(None, description="发货单表头是否改了；请求值都已等于当前值时为 false")
    before: dict[str, Scalar] | None = Field(None, description="修改前表头的 addr_code、person_code（空为空串）")
    after: dict[str, Scalar] | None = Field(None, description="修改后（写后回读）表头的 addr_code、person_code")
    downstream: list[dict[str, Any]] | None = Field(
        None,
        description=(
            "下游单据的处理结果：table、id、code、action（updated / skipped）、reason、value；"
            "应收明细为 table=Ar_Detail、invoice、rows"
        ),
    )
    undo: dict[str, Any] | None = Field(
        None,
        description=(
            "实际写了哪些下游行，形状同请求的 undo（字段 → 表 → 主键，Ar_Detail 是 Auto_ID）；没有下游被改时为空。"
            "回滚时原样放进请求"
        ),
    )
