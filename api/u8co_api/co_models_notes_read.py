"""应收 / 应付票据的只读模型：/v1/co/notes/get 的请求和响应，以及 vouchers/list 另收的票据类型。

票据（AP_Note）不是单据类型：只能列表（vouchers/list 的 type=ar_note / ap_note）和按 id 或票据号读取，不能经 vouchers/* 写入。
"""

from __future__ import annotations

from typing import Annotated, Any, Literal

from pydantic import BaseModel, Field, StrictInt, model_validator

from u8co_api.co_models import _ID_MAX, CoAuth
from u8co_api.co_models_gl import PASS, Scalar

# 与 u8co_kinds.NOTE_KINDS 同一名单（API 一侧镜像，夹具 co/client/tests/fixtures/arap_sets.json）。
NoteType = Literal["ar_note", "ap_note"]
NoteCode = Annotated[str, Field(pattern=r"^[^\x00-\x1f\x7f-\x9f]{1,60}$")]

NOTE_GET_SUMMARY = "读取票据"
NOTE_GET_HELP = (
    "按 id 或 code（票据号）读一张应收票据（ar_note）或应付票据（ap_note），二者给且只给一个。"
    "返回表头 head 和处理记录 subs（结算、退回、贴现、背书）。"
)


class CoNoteGetIn(CoAuth):
    type: NoteType = Field(..., description="ar_note 应收票据，ap_note 应付票据")
    id: StrictInt | None = Field(None, gt=0, le=_ID_MAX, description="票据主键 AP_Note.Auto_ID，1 到 2147483647；与 code 二选一")
    code: NoteCode | None = Field(None, description="票据号（cVouchID），1 到 60 个字符；与 id 二选一")

    @model_validator(mode="after")
    def _one_key(self) -> CoNoteGetIn:
        if (self.id is None) == (self.code is None):
            raise ValueError("id 和 code 必须给且只给一个")
        return self

    def audit_ref(self) -> str:
        return f"{self.type}:{self.id if self.id is not None else self.code}"


class CoNoteGetOut(BaseModel):
    model_config = PASS
    ok: bool = Field(description="是否读到票据")
    type: Scalar = Field(None, description="ar_note 或 ap_note")
    head: dict[str, Any] | None = Field(
        None, description="票据表头：票据号、金额、余额、结算方式、到期日、收款单主键等。金额和 ufts 是字符串"
    )
    subs: list[dict[str, Any]] | None = Field(
        None, description="处理记录（按主键排序）：处理方式 9A 结算、9C 退回、9D 贴现、9E 背书，带处理号 cancel_no、凭证号 gl_ref"
    )
    subs_truncated: Scalar = Field(None, description="处理记录超过 500 条时为 true，只给前 500 条")
