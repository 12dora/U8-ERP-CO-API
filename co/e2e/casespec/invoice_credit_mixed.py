"""多张发货单合开销售发票、协议不同时的立账字段（sale-invoice-credit 的 e、f 分支）。

U8 界面的做法（2026 年手工多来源发票逐张核对过）：协议不同时发票表头的协议号和立账字段取 DLID 最大（最新）的那张发货单，
立账与否按它的协议定，不因另一张没协议而拒绝：
(e1) 没协议的发货单 + 开票后协议的发货单（后者 DLID 更大）→ 生单 200，发票 bcredit=1、协议是开票后协议、立账日 = 发票日期 + iPLNum；
(e2) 同样两张，开票后协议的先生、没协议的后生 → 表头取没协议的：bcredit=0、协议号和三列为空；
(f) 发货后N天协议的发货单（已立账 bCredit=1）+ 开票后协议的发货单（更新）→ 发票也要立账，会重复立账 → 409「重复立账」，不生成。
两张订单必须同一客户、业务类型、币种、汇率、税率（同一方）；账套里挑不到成对的订单，该分支在结果里写明「跳过」。
由 invoice_credit 的分支表调用（run_mixed）。
"""

from __future__ import annotations

from co.e2e.casespec.credit_check import Expect, blank, brief, check_head, dated
from co.e2e.casespec.dispatch_credit_sql import pick_so_credit_sql
from co.e2e.casespec.invoice_credit_sql import inv_credit_sql
from co.e2e.casespec.stock_plus import _Fail, _Run
from co.e2e.casespec.stock_plus_sql import disp_line_sql

_GEN = "/v1/vouchers/generate"
_VERIFY = "/v1/vouchers/verify"
_TWICE = "重复立账"


def _dispatch(run: _Run, parts: list[str], label: str) -> tuple[int, str]:
    """参照订单生成 1 个的发货单并审核（清理时弃审、删除）；返回 (发货单, 发货行)。"""
    so, line, wh = parts[0], parts[1], parts[2]
    body = {"type": "dispatch", "id": int(so), "head": {"cWhCode": wh, "dDate": run.env.today},
            "lines": [{"source_line_id": int(line), "quantity": 1, "cWhCode": wh}]}
    dl = run.made(_GEN, body, f"{label}参照订单生成发货单")
    run.drop("dispatch", dl)
    run.ok(_VERIFY, {"type": "dispatch", "id": dl, "action": "verify"}, f"{label}审核发货单")
    run.unverify("dispatch", dl)
    return dl, run.cell(disp_line_sql(str(dl)))


def _sources(first: tuple[int, str], second: tuple[int, str]) -> dict:
    items = [{"id": dl, "lines": [{"source_line_id": int(line), "quantity": 1}]} for dl, line in (first, second)]
    return {"type": "sale_invoice", "sources": items}


def _merged(run: _Run, older: tuple[list[str], str], newer: tuple[list[str], str], want: Expect) -> str:
    """older 先生发货单、newer 后生（DLID 更大），请求顺序故意是 older 在前；合开一张发票并核对表头。"""
    first = _dispatch(run, older[0], older[1])
    second = _dispatch(run, newer[0], newer[1])
    inv = run.made(_GEN, _sources(first, second), f"{want.label}合开发票")
    run.drop("sale_invoice", inv)
    check_head(run, inv_credit_sql(str(inv)), inv, want, "发票")
    run.settle(5)  # 发票、两张发货单各弃审 + 删除
    return f"{want.label}(发货单 {first[0]}、{second[0]} → 发票 {inv} bcredit={want.bcredit} 协议={want.plan or '空'} 到期日={want.due or '空'})"


_TRIES = 8


def _pair(run: _Run, kind: str, other: str) -> tuple[list[str], list[str]] | None:
    """kind 种类的订单一张，加上与它同一方的 other 种类订单一张（换最多 _TRIES 张 kind 订单找）；挑不到返回 None。"""
    skip: tuple[str, ...] = ()
    for _ in range(_TRIES):
        first = run.pick(pick_so_credit_sql(kind, skip=skip), 6)
        if first is None:
            return None
        second = run.pick(pick_so_credit_sql(other, first[0]), 6)
        if second is not None:
            return first, second
        skip += (first[0],)
    return None


def _run_e(run: _Run) -> str | None:
    pair = _pair(run, "after_bill", "none")
    if pair is None:
        return None
    bill, plain = pair
    plan, offset, days = bill[3], bill[4], bill[5]
    want_bill = dated("e1 没协议 + 开票后（开票后的最新）", "1", plan, run.env.today, (offset, days))
    done = _merged(run, (plain, "没协议"), (bill, "开票后"), want_bill)
    want_none = blank("e2 开票后 + 没协议（没协议的最新）")
    return done + "；" + _merged(run, (bill, "开票后"), (plain, "没协议"), want_none)


def _run_f(run: _Run) -> str | None:
    pair = _pair(run, "after_bill", "after_ship")
    if pair is None:
        return None
    bill, ship = pair
    first = _dispatch(run, ship, "发货后")
    second = _dispatch(run, bill, "开票后")
    status, payload = run.send(_GEN, _sources(first, second))
    if status == 200 and isinstance(payload.get("id"), int):
        run.drop("sale_invoice", payload["id"])  # 不该生成却生成了：先于发货单清理，再 FAIL
    if status != 409 or _TWICE not in str(payload.get("message")):
        raise _Fail(f"发货后N天已立账的发货单 + 开票后发货单合开，应 409「{_TWICE}」，实际 {brief(status, payload)}")
    run.settle(4)  # 两张发货单各弃审 + 删除
    return f"发货单 {first[0]}（已立账）+ {second[0]}（开票后，最新）合开 → {status} {payload.get('code')}「{_TWICE}」"


def run_mixed(run: _Run) -> str | None:
    """e、f 两组都跑；挑不到成对订单的那组写明跳过，两组都跳过返回 None。"""
    notes: list[str] = []
    ran = False
    for name, runner in (("e 没协议与开票后合开", _run_e), ("f 重复立账", _run_f)):
        done = runner(run)
        ran = ran or done is not None
        notes.append(name + "：" + (done if done is not None else "跳过（账套挑不到同一方的成对订单）"))
    return "；".join(notes) if ran else None
