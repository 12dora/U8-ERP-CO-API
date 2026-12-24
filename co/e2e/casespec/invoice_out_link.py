"""发货单生成的销售发票：关联销售出库行（isaleoutid / cbsaleout / csaleout / fSettleQty）与本单位开户银行 cBCode 的回读核对。

规则取自 U8 界面手工开具的发票：发票行 isaleoutid = 该发货行销售出库行的 AutoID，cbsaleout = 出库单号，
表头 csaleout = 出库单号，出库行 fSettleQty 增加本次开票数量；cBCode 照来源发货单抄，空则取 Bank 表首个未停用银行（bBFlag=0）；
两处都没有时发票 cBCode 应为空，备注写明开户银行核对不适用。
发票存在期间，桥对这张出库单的删除、修改必须被拒（StockCo 的「已开票」检查）。
由 invoice_credit 的每个分支调用；发货行没有出库行时跳过（立账用例的挑单本来就要求有出库行）。
"""

from __future__ import annotations

from dataclasses import dataclass
from decimal import Decimal

from co.e2e.casespec.invoice_out_link_sql import inv_link_sql, out_settled_sql, out_state_sql, out_verified_sql, want_bank_sql
from co.e2e.casespec.stock_plus import _Fail, _Run

_DELETE = "/v1/vouchers/delete"
_UPDATE = "/v1/vouchers/update"
_DOWN = "单据已有下游单据"
_CODE = "state_mismatch"


@dataclass(frozen=True)
class OutBefore:
    dlid: str
    dl_line: str
    line: str
    head: int
    code: str
    settled: Decimal
    qty: Decimal


def read_out(run: _Run, dlid: str, dl_line: str, take: int = 1) -> OutBefore:
    """生单前读发货行的销售出库行（第一条剩余可开票数量 >= take 的，同桥的选法）；挑单要求有，没有就 FAIL（用例不再证明关联）。"""
    parts = run.cell(out_state_sql(dl_line, take)).split("|")
    if len(parts) != 5:
        raise _Fail(f"发货行 {dl_line} 没有剩余可开票数量 >= {take} 的销售出库行，无法核对发票关联：{parts}")
    return OutBefore(dlid, dl_line, parts[0], int(parts[1]), parts[2], Decimal(parts[3]), Decimal(parts[4]))


def check_link(run: _Run, inv: int, out: OutBefore, qty: int, label: str) -> str:
    """核对发票关联、开户银行和出库行已开票数量；返回备注（开户银行核对不适用时写明原因，否则空串）。"""
    got = run.cell(inv_link_sql(str(inv), out.dl_line)).split("|")
    if len(got) != 5:
        raise _Fail(f"{label}：发票 {inv} 关联回读异常 {got}")
    bank = run.cell(want_bank_sql(out.dlid))
    want = [out.line, out.code, out.code, bank, f"{qty:.4f}"]
    if got != want:
        raise _Fail(f"{label}：发票 {inv} 期望 isaleoutid|cbsaleout|csaleout|cBCode|数量 {want}，实际 {got}")
    settled = Decimal(run.cell(out_settled_sql(out.line)))
    if settled != out.settled + qty:
        raise _Fail(f"{label}：出库行 {out.line} 已开票数量应为 {out.settled + qty}，实际 {settled}")
    return "" if bank else "；开户银行核对不适用：来源发货单和 Bank 档案都没有可用银行，发票 cBCode 为空"


# 出库单本身已审核或与登录日期跨月时，桥按先后先给出这些拒绝，走不到「下游单据」那一道；同样是拒绝，记为通过
_EARLIER = ("单据已审核",)
_EARLIER_CODES = ("cross_month",)


def _refused(run: _Run, route: str, body: dict, what: str, label: str) -> None:
    """桥必须拒绝(409):优先应是 state_mismatch「单据已有下游单据」;出库单已审核或跨月时先给出的那道拒绝也算。"""
    status, payload = run.send(route, body)
    code, message = payload.get("code"), str(payload.get("message"))
    if status == 409 and code == _CODE and _DOWN in message:
        return
    if status == 409 and (code in _EARLIER_CODES or (code == _CODE and any(word in message for word in _EARLIER))):
        return
    raise _Fail(f"{label}：{what}应 409 {_CODE}「单据已有下游单据」，实际 {status} {code} {message}")


def check_guard(run: _Run, out: OutBefore, label: str) -> None:
    """发票还在时，桥不能删、改这张出库单（含复合修改：同事务变更发货单日期、先弃审再审核）；
    都是 409 state_mismatch「单据已有下游单据」，复合修改被拒后出库单的审核状态不变。"""
    _refused(run, _DELETE, {"type": "sale_out", "id": out.head}, "删除", label)
    edit = {"type": "sale_out", "id": out.head, "head": {"cmemo": "e2e"}}
    _refused(run, _UPDATE, edit, "修改", label)
    before = run.cell(out_verified_sql(str(out.head)))
    joint = dict(edit, reverify=True, dispatch={"id": int(out.dlid), "ddate": run.env.today})
    _refused(run, _UPDATE, joint, "复合修改（reverify + 变更发货日期）", label)
    if run.cell(out_verified_sql(str(out.head))) != before:
        raise _Fail(f"{label}：复合修改被拒后出库单 {out.code} 的审核状态变了")


def settled_after_delete(run: _Run, out: OutBefore) -> str:
    """发票删除成功后，出库行已开票数量应回到生成前（U8 删除发票回退）。返回备注。"""
    now = Decimal(run.cell(out_settled_sql(out.line)))
    if now != out.settled:
        raise _Fail(f"删除发票后出库行 {out.line} 已开票数量应回到 {out.settled}，实际 {now}")
    return "删发票后已开票数量回到生成前"
