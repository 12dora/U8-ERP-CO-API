"""总账期间损益结转、自定义转账、汇兑损益结转：/v1/gl/transfer/pnl、/v1/gl/transfer/custom、/v1/gl/transfer/fx。混入 U8CoClient。

按 U8 的转账定义（GL_bautotran）和已记账余额生成结转凭证，标记照 U8 自动转账（coutsign 期间损益 / 自定义转账）。
期间损益结转由 U8 组件生成（收入、费用各一张）、经本机 U8 应用服务保存；自定义转账由桥计算、经本机 U8 应用服务保存。
fiscal_year 必须是登录日期的年份；voucher_date 缺省取该期间最后一天（期间损益在月末晚于登录日期、且登录日期在该期间内时
取登录日期：U8 拒绝晚于系统日期的凭证）。自定义转账的 tran_id 只生成一个转账序号。
第二级写入：桥 config.json 的 enableReplicatedWrites 缺省关闭（403 feature_disabled）；打开后
只对 testAccounts 里的账套开放，其余账套桥在登录前返回 403 test_account_only。
预演用 client.dry()（桥 validate 模式，停在保存之前，分录在 detail.transfer）；exclude_existing 只能和预演一起用：
自定义转账在余额里去掉本期已生成的同类结转凭证，期间损益按当前余额生成并列出本期已有的结转凭证（excluded）。幂等键用 idempotency_key 或 client.keyed(key)。
汇兑损益结转（gl_transfer_fx）由 U8 组件计算、经本机 U8 应用服务保存；登录日期 call.date 必须在该期间内（U8 以它作凭证日期）。
"""

from __future__ import annotations

import re
from dataclasses import dataclass
from typing import TYPE_CHECKING, Any

from co.client.u8co_idem import with_key
from co.client.u8co_gl_arc import _common, _int, _text, _ymd

if TYPE_CHECKING:
    from co.client.u8co_client import U8Call

GL_TRANSFER_PNL_ROUTE = "/v1/gl/transfer/pnl"
GL_TRANSFER_CUSTOM_ROUTE = "/v1/gl/transfer/custom"
GL_TRANSFER_FX_ROUTE = "/v1/gl/transfer/fx"
_TRAN_ID = re.compile(r"^[0-9A-Za-z]{1,20}\Z")


@dataclass(frozen=True)
class GlTransferAsk:
    """fiscal_year、period 是要结转的期间；tran_id 只对自定义转账有效；exclude_existing 只在预演时给。"""

    fiscal_year: int
    period: int
    voucher_date: str | None = None
    tran_id: str | None = None
    exclude_existing: bool = False
    allow_repeat: bool = False


@dataclass(frozen=True)
class GlFxAsk:
    """汇兑损益结转。accounts 缺省全部可结转的外币末级科目；sign 缺省取 U8 定义上的类别；no 只在手工编号的账套上给。"""

    fiscal_year: int
    period: int
    accounts: tuple[str, ...] = ()
    by_person: bool = False
    sign: str | None = None
    no: int | None = None
    confirm_unposted: bool = False
    allow_repeat: bool = False


class U8CoGlTransferMixin:
    def call(self, route: str, fields: dict[str, Any]) -> dict[str, Any]:
        raise NotImplementedError

    def gl_transfer_pnl(self, call: U8Call, ask: GlTransferAsk, idempotency_key: str | None = None) -> dict[str, Any]:
        if ask.tran_id is not None:
            raise ValueError("期间损益结转不能带 tran_id")
        return self.call(GL_TRANSFER_PNL_ROUTE, with_key(gl_transfer_fields(call, ask), idempotency_key))

    def gl_transfer_custom(self, call: U8Call, ask: GlTransferAsk, idempotency_key: str | None = None) -> dict[str, Any]:
        return self.call(GL_TRANSFER_CUSTOM_ROUTE, with_key(gl_transfer_fields(call, ask), idempotency_key))

    def gl_transfer_fx(self, call: U8Call, ask: GlFxAsk, idempotency_key: str | None = None) -> dict[str, Any]:
        return self.call(GL_TRANSFER_FX_ROUTE, with_key(gl_fx_fields(call, ask), idempotency_key))


def gl_transfer_fields(call: U8Call, ask: GlTransferAsk) -> dict[str, Any]:
    fields = _common(call)
    fields["fiscal_year"] = _int(ask.fiscal_year, "fiscal_year", 1900, 9999)
    fields["period"] = _int(ask.period, "period", 1, 12)
    if ask.voucher_date is not None:
        date = _ymd(ask.voucher_date, "voucher_date")
        if not date.startswith(f"{ask.fiscal_year:04d}-{ask.period:02d}-"):
            raise ValueError("voucher_date 必须在 fiscal_year 年第 period 期内")
        fields["voucher_date"] = date
    if ask.tran_id is not None:
        if type(ask.tran_id) is not str or _TRAN_ID.fullmatch(ask.tran_id) is None:
            raise ValueError("tran_id 必须是 1 到 20 个字母或数字")
        fields["tran_id"] = ask.tran_id
    if ask.exclude_existing:
        fields["exclude_existing"] = True
    if ask.allow_repeat:
        fields["allow_repeat"] = True
    return fields


def gl_fx_fields(call: U8Call, ask: GlFxAsk) -> dict[str, Any]:
    fields = _common(call)
    fields["fiscal_year"] = _int(ask.fiscal_year, "fiscal_year", 1900, 9999)
    fields["period"] = _int(ask.period, "period", 1, 12)
    if ask.accounts:
        if len(ask.accounts) > 200:
            raise ValueError("accounts 最多 200 个科目")
        fields["accounts"] = [_text(code, "accounts", 40) for code in ask.accounts]
    if ask.by_person:
        fields["by_person"] = True
    if ask.sign is not None:
        fields["sign"] = _text(ask.sign, "sign", 2)
    if ask.no is not None:
        fields["no"] = _int(ask.no, "no", 1, 32767)
    if ask.confirm_unposted:
        fields["confirm_unposted"] = True
    if ask.allow_repeat:
        fields["allow_repeat"] = True
    return fields
