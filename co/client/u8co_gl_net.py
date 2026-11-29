"""凭证整理 /v1/gl/vouchers/compact、总账选项修改 /v1/gl/options。混入 U8CoClient。

凭证整理：把一个期间未记账凭证的断号按 order（number 按原凭证号、date 按制单日期、audit 按审核日期）重新连续编号，
已记账凭证不动，没有反向操作。总账选项修改：items 是 {选项名: 值}（1 到 30 项，名字同 reports/options 的 name），
布尔型 True / False，整数型 int，其余字符串；桥按 U8 选项的类型校验，多币种核算和不允许修改的项 409。
两条都是第二级写入：桥 config.json 的 enableReplicatedWrites 缺省关闭（403 feature_disabled）；打开后只对 testAccounts
里的账套开放，其余账套 403 test_account_only。预演用 client.dry()（桥 validate 模式，停在 U8 组件之前），幂等键用
idempotency_key 或 client.keyed(key)。
"""

from __future__ import annotations

import re
from dataclasses import dataclass
from typing import TYPE_CHECKING, Any

from co.client.u8co_gl_arc import _common, _int
from co.client.u8co_idem import with_key

if TYPE_CHECKING:
    from co.client.u8co_client import U8Call

GL_COMPACT_ROUTE = "/v1/gl/vouchers/compact"
GL_OPTIONS_ROUTE = "/v1/gl/options"
COMPACT_ORDERS = ("number", "date", "audit")
OPTIONS_MAX = 30
_NAME = re.compile(r"[A-Za-z][A-Za-z0-9_]{0,63}")


@dataclass(frozen=True)
class GlCompactAsk:
    """period 必填；fiscal_year 缺省取登录日期的年份；order 缺省 number。"""

    period: int
    fiscal_year: int | None = None
    order: str = "number"


class U8CoGlNetMixin:
    def call(self, route: str, fields: dict[str, Any]) -> dict[str, Any]:
        raise NotImplementedError

    def gl_compact(self, call: U8Call, ask: GlCompactAsk, idempotency_key: str | None = None) -> dict[str, Any]:
        return self.call(GL_COMPACT_ROUTE, with_key(gl_compact_fields(call, ask), idempotency_key))

    def gl_options(
        self, call: U8Call, items: dict[str, bool | int | str], idempotency_key: str | None = None
    ) -> dict[str, Any]:
        return self.call(GL_OPTIONS_ROUTE, with_key(gl_options_fields(call, items), idempotency_key))


def gl_compact_fields(call: U8Call, ask: GlCompactAsk) -> dict[str, Any]:
    fields = _common(call)
    if ask.fiscal_year is not None:
        fields["fiscal_year"] = _int(ask.fiscal_year, "fiscal_year", 1900, 9999)
    fields["period"] = _int(ask.period, "period", 1, 12)
    if ask.order not in COMPACT_ORDERS:
        raise ValueError("order 只能是 number、date 或 audit")
    fields["order"] = ask.order
    return fields


def gl_options_fields(call: U8Call, items: dict[str, bool | int | str]) -> dict[str, Any]:
    if not isinstance(items, dict) or not 1 <= len(items) <= OPTIONS_MAX:
        raise ValueError(f"items 必须有 1 到 {OPTIONS_MAX} 项")
    seen: set[str] = set()
    for name, value in items.items():
        if type(name) is not str or _NAME.fullmatch(name) is None:
            raise ValueError(f"选项名 {name!r} 必须是 U8 总账选项的英文名")
        if name.lower() in seen:
            raise ValueError(f"选项 {name} 重复（不区分大小写）")
        seen.add(name.lower())
        if type(value) not in (bool, int, str):
            raise ValueError(f"选项 {name} 的值只能是布尔、整数或字符串")
    fields = _common(call)
    fields["items"] = dict(items)
    return fields
