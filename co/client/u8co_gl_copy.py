"""总账复制凭证：/v1/gl/vouchers/copy。混入 U8CoClient。

把一张凭证的分录复制成新的总账手工凭证（可一次复制 1 到 20 份）。源凭证用 period、sign、no 定位（登录年度）；
voucher_date 是新凭证日期（缺省取源凭证日期，源凭证所在月份已结账时必须给），sign_to 是新凭证类别（缺省同源凭证）。
预演用 client.dry()（桥 validate 模式，停在凭证导入之前），幂等键用 idempotency_key 或 client.keyed(key)。
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import TYPE_CHECKING, Any

from co.client.u8co_idem import with_key
from co.client.u8co_gl_arc import GlKey, _gl_keyed, _gl_sign, _int, _ymd

if TYPE_CHECKING:
    from co.client.u8co_client import U8Call

GL_COPY_ROUTE = "/v1/gl/vouchers/copy"


@dataclass(frozen=True)
class GlCopyAsk:
    """key 是源凭证（期间、类别字、凭证号）；voucher_date 是新凭证日期；sign_to 是新凭证类别；copies 是份数。"""

    key: GlKey
    voucher_date: str | None = None
    sign_to: str | None = None
    copies: int = 1


class U8CoGlCopyMixin:
    def call(self, route: str, fields: dict[str, Any]) -> dict[str, Any]:
        raise NotImplementedError

    def gl_copy(self, call: U8Call, ask: GlCopyAsk, idempotency_key: str | None = None) -> dict[str, Any]:
        return self.call(GL_COPY_ROUTE, with_key(gl_copy_fields(call, ask), idempotency_key))


def gl_copy_fields(call: U8Call, ask: GlCopyAsk) -> dict[str, Any]:
    fields = _gl_keyed(call, ask.key)
    if ask.voucher_date is not None:
        fields["voucher_date"] = _ymd(ask.voucher_date, "voucher_date")
    if ask.sign_to is not None:
        fields["sign_to"] = _gl_sign(ask.sign_to)
    if ask.copies != 1:
        fields["copies"] = _int(ask.copies, "copies", 1, 20)
    return fields
