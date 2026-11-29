"""人员设置 / 取消业务员（archives/person_salesperson，走人员档案的 EAI 修改）：arc_person_salesperson。混入 U8CoClient。

salesperson=True 设为业务员（须有业务部门：dept 缺省取人员档案的部门；valid_date 缺省取登录日期），False 取消；
dept、valid_date 只在设为业务员时给；expect 是调用方认为的当前是否业务员（省略不校验）。
当前已是请求的状态时桥不调 U8，响应 changed:false。取消已在总账辅助核算中使用的人员 U8 拒绝（409 u8_rejected）。
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import TYPE_CHECKING, Any

from co.client.u8co_arc_person_operator import U8CoArcPersonOperatorMixin  # 人员对应操作员：随本混入类并入 U8CoClient
from co.client.u8co_gl_arc import _common, _text, _ymd
from co.client.u8co_idem import with_key

if TYPE_CHECKING:
    from co.client.u8co_client import U8Call

_CODE_MAX = 30
_DEPT_MAX = 12


@dataclass(frozen=True)
class PersonSalesperson:
    """一次设置：code 人员编码；salesperson 目标状态；dept / valid_date 只在设为业务员时给；expect 当前状态。"""

    code: str
    salesperson: bool
    dept: str | None = None
    valid_date: str | None = None
    expect: bool | None = None


class U8CoArcPersonSalesMixin(U8CoArcPersonOperatorMixin):
    def call(self, route: str, fields: dict[str, Any]) -> dict[str, Any]:
        raise NotImplementedError

    def arc_person_salesperson(
        self, call: U8Call, ask: PersonSalesperson, idempotency_key: str | None = None
    ) -> dict[str, Any]:
        body = _common(call)
        body["code"] = _text(ask.code, "档案编码 code", _CODE_MAX)
        body["salesperson"] = _flag(ask.salesperson, "salesperson")
        if not ask.salesperson and (ask.dept is not None or ask.valid_date is not None):
            raise ValueError("dept、valid_date 只在设为业务员时使用")
        if ask.dept is not None:
            body["dept"] = _dept(ask.dept)
        if ask.valid_date is not None:
            body["valid_date"] = _ymd(ask.valid_date, "valid_date")
        if ask.expect is not None:
            body["expect"] = _flag(ask.expect, "expect")
        return self.call("/v1/archives/person_salesperson", with_key(body, idempotency_key))


def _flag(value: object, label: str) -> bool:
    if type(value) is not bool:
        raise ValueError(f"{label} 必须是布尔值")
    return value


def _dept(value: str) -> str:
    text = _text(value, "dept", _DEPT_MAX)
    if text != text.strip():
        raise ValueError("dept 首尾不能有空白")
    return text
