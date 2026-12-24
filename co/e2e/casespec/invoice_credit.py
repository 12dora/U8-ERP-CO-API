"""蓝字销售发票参照发货单立账字段与应收审核（sale-invoice-credit）。

发票的立账字段由来源发货单的收付款协议（AA_Agreement.iLZYJ）定，三类来源各跑一遍：
(a) 发货后/款到发货（协议 iLZYJ=0，发货单 bCredit=1 且到期日早于今天）→ 生单 200，发票 bCredit=0，协议与到期日照抄；
(b) 开票后（协议 iLZYJ=1）→ 生单 200，发票 bCredit=1，立账日 = 发票日期 + iPLNum、账期 = dblZQNum、到期日 = 立账日 + 账期；
(c) 无协议 → 生单 200，发票 bCredit=0，立账日、账期、到期日均为空。
(d) 每张生成的发票走复核 → 应收审核 → 核对 Ar_Detail 原始行恰 1 行、到期日；再核「立账次数」：来源发货单 bCredit
    加发票应收明细里 bCredit=1 的行数，有协议必须恰为 1、无协议必须是 0（发货单与发票各立一次会得 2，能查出重复立账）
    → 应收弃审（登记行归 0）→ 弃复 → 删除（蓝字发票复核再弃复后 U8 可能留已复核开票数量残留而 409 state_mismatch，
    同 ar-invoice-audit 接受并交快照还原）。
(e) 多张发货单协议不同合开、(f) 重复立账见 invoice_credit_mixed；开票后的发票还要把发票日期往前改，立账日、到期日必须按新日期重算。
每张发票都核对销售出库单关联、cBCode、出库单删改被拒（含复合修改）与删发票后已开票数量回退（invoice_out_link）。
(a)、(b) 在账套里挑不到单据就 FAIL（不静默通过）；(c)(d)(e)(f) 挑不到在结果里写明「跳过」及原因。
步骤 kind 为 "custom"，sql_name 为 sale_invoice_credit（INVOICE_CREDIT_OPS 并入 ops_run）。
"""

from __future__ import annotations

from collections.abc import Callable

from co.e2e.casespec.credit_check import Expect, blank, brief, check_head, dated, record_branches, ship_day
from co.e2e.casespec.env import Env
from co.e2e.casespec.dispatch_credit_sql import disp_credit_sql, pick_so_credit_sql
from co.e2e.casespec.invoice_credit_mixed import run_mixed
from co.e2e.casespec.invoice_credit_sql import (
    ar_detail_sql,
    disp_credit_flag_sql,
    inv_credit_sql,
    pick_dispatch_credit_sql,
    pick_invoice_credit_sql,
    pick_no_plan_sql,
)
from co.e2e.casespec.invoice_out_link import check_guard, check_link, read_out, settled_after_delete
from co.e2e.casespec.invoice_out_link_sql import inv_link_sql
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _Fail, _Run, _guard, _sale_out
from co.e2e.casespec.stock_plus_sql import disp_line_sql

_GEN = "/v1/vouchers/generate"
_VERIFY = "/v1/vouchers/verify"
_UPDATE = "/v1/vouchers/update"
_DELETE = "/v1/vouchers/delete"
_TAGS = frozenset(("new:sale_invoice", "w:sale_invoice", "chain:sale"))
_ROUTES = (_GEN, _VERIFY, _UPDATE, _DELETE)


def _check_ar(run: _Run, inv: int, dlid: str, want: Expect) -> None:
    parts = run.cell(ar_detail_sql(str(inv))).split("|")
    if len(parts) != 3 or parts[0] != "1":
        raise _Fail(f"{want.label}：发票 {inv} 应收审核后 Ar_Detail 应为 1 行，实际 {parts}")
    if want.due and parts[1] != want.due:
        raise _Fail(f"{want.label}：发票 {inv} Ar_Detail 到期日应为 {want.due}，实际 {parts[1] or '空'}")
    disp_flag = run.cell(disp_credit_flag_sql(dlid))
    if disp_flag not in ("0", "1") or not parts[2].isdigit():
        raise _Fail(f"{want.label}：立账次数回读异常（发货单 {disp_flag or '空'}，发票 {parts[2]}）")
    times = int(disp_flag) + int(parts[2])
    expected = 1 if want.plan else 0
    if times != expected:
        raise _Fail(
            f"{want.label}：立账次数应为 {expected}，实际 {times}"
            f"（发货单 {dlid} bCredit={disp_flag} + 发票 {inv} 应收明细 bCredit=1 行 {parts[2]}）"
        )


def _undo_ar(run: _Run, inv: int, problems: list[str]) -> None:
    st, body = run.send(_VERIFY, {"type": "sale_invoice", "id": inv, "action": "arap_unverify"})
    if st != 200:
        problems.append(f"应收弃审 {inv}：{brief(st, body)}")
        return
    after = run.cell(ar_detail_sql(str(inv))).split("|")[0]
    if after != "0":
        problems.append(f"应收弃审后 {inv} 仍剩 {after} 行 Ar_Detail")


def _cleanup_inv(run: _Run, inv: int, flags: list[bool]) -> str:
    problems: list[str] = []
    if flags[1]:
        _undo_ar(run, inv, problems)
    if flags[0]:
        st, body = run.send(_VERIFY, {"type": "sale_invoice", "id": inv, "action": "unverify"})
        if st != 200:
            problems.append(f"弃复 {inv}：{brief(st, body)}")
    st, body = run.send(_DELETE, {"type": "sale_invoice", "id": inv})
    ok_del = st == 200 or (st == 409 and body.get("code") == "state_mismatch")
    if not ok_del:
        problems.append(f"删除 {inv}：{brief(st, body)}")
    return "；".join(problems)


def _edit_date(run: _Run, inv: int, want: Expect, redate: Callable[[str], Expect] | None) -> tuple[Expect, str]:
    """开票后协议的发票把日期往前改（本月内今天之前；改到今天之后应收审核会报「审核日期不能小于单据日期」）：
    立账日、到期日按新发票日期重算（SaleCredit 同一规则）；月初没有「今天之前」就不改，写明跳过。"""
    if redate is None:
        return want, ""
    day = ship_day(run.env.today)
    if day == run.env.today:
        return want, "；今天是月初，未测改发票日期"
    run.ok(_UPDATE, {"type": "sale_invoice", "id": inv, "head": {"ddate": day}}, f"{want.label}改发票日期")
    new = redate(day)
    check_head(run, inv_credit_sql(str(inv)), inv, new, "改发票日期后的发票")
    return new, f"；改发票日期到 {day} 后立账日 {new.start}、到期日 {new.due}"


def _exercise(run: _Run, dlid: str, dl_line: str, want: Expect, redate: Callable[[str], Expect] | None = None) -> str:
    body = {"type": "sale_invoice", "id": int(dlid), "lines": [{"source_line_id": int(dl_line), "quantity": 1}]}
    out = read_out(run, dlid, dl_line)
    inv = run.made(_GEN, body, f"{want.label}生单")
    flags = [False, False]
    failed = False
    note = ""
    try:
        check_head(run, inv_credit_sql(str(inv)), inv, want, "发票")
        bank_note = check_link(run, inv, out, 1, want.label)
        check_guard(run, out, want.label)
        want, edited = _edit_date(run, inv, want, redate)
        note = bank_note + edited
        run.ok(_VERIFY, {"type": "sale_invoice", "id": inv, "action": "verify"}, f"{want.label}复核")
        flags[0] = True
        run.ok(_VERIFY, {"type": "sale_invoice", "id": inv, "action": "arap_verify"}, f"{want.label}应收审核")
        flags[1] = True
        _check_ar(run, inv, dlid, want)
    except Exception:
        failed = True
        raise
    finally:
        left = _cleanup_inv(run, inv, flags)
        if left and not failed:
            raise _Fail(f"{want.label}清理失败：{left}")
        if not failed and not run.cell(inv_link_sql(str(inv), dl_line)):
            note += "；" + settled_after_delete(run, out)
    return f"{want.label}(发货单 {dlid} → 发票 {inv} bcredit={want.bcredit} 到期日={want.due or '空'}，已关联出库单 {out.code}{note})"


def _run_dispatch_case(run: _Run) -> str | None:
    parts = run.pick(pick_dispatch_credit_sql(run.env.today), 6)
    if parts is None:
        return None
    dlid, dl_line, plan, start, days, due = parts
    return _exercise(run, dlid, dl_line, Expect("发货后/款到发货", "0", plan, start, days, due))


def _run_invoice_case(run: _Run) -> str | None:
    parts = run.pick(pick_invoice_credit_sql(), 5)
    if parts is None:
        return None
    dlid, dl_line, plan, offset, days = parts
    want = dated("开票后", "1", plan, run.env.today, (offset, days))
    return _exercise(run, dlid, dl_line, want, lambda day: dated("开票后", "1", plan, day, (offset, days)))


def _run_no_plan_case(run: _Run) -> str | None:
    parts = run.pick(pick_no_plan_sql(), 2)
    if parts is None:
        return None
    dlid, dl_line = parts
    return _exercise(run, dlid, dl_line, blank("无协议"))


def _run_prepaid_case(run: _Run) -> str | None:
    """款到发货（协议 iLZYJ=0、立账日偏移与账期都是 0）：订单 → 早几天发货的发货单（bCredit=1、到期日 = 发货日期）→ 审核 → 出库
    → 发票（日期晚于到期日）。发货单 bCredit=1、立账日 = 到期日 = 发货日期；发票必须 200、bCredit=0、协议和到期日照抄，不报「到期日不能小于单据日期」。账套里没有订单用该协议时跳过。"""
    parts = run.pick(pick_so_credit_sql("prepaid"), 6)
    if parts is None:
        return None
    so, so_line, wh, plan = parts[0], parts[1], parts[2], parts[3]
    ship = ship_day(run.env.today)
    line = {"source_line_id": int(so_line), "quantity": 1, "cWhCode": wh}
    body = {"type": "dispatch", "id": int(so), "head": {"cWhCode": wh, "dDate": ship}, "lines": [line]}
    dl = run.made(_GEN, body, "款到发货参照订单生成发货单")
    run.drop("dispatch", dl)
    check_head(run, disp_credit_sql(str(dl)), dl, Expect("款到发货发货单", "1", plan, ship, "0", ship), "发货单")
    run.ok(_VERIFY, {"type": "dispatch", "id": dl, "action": "verify"}, "审核发货单")
    run.unverify("dispatch", dl)
    dl_line = run.cell(disp_line_sql(str(dl)))
    _sale_out(run, dl, dl_line, [(1, "", "")])
    done = _exercise(run, str(dl), dl_line, Expect("款到发货先发货后开票", "0", plan, ship, "0", ship))
    later = "发票日期晚于到期日" if ship < run.env.today else "发货日期就是今天（月初），未测发票日期晚于到期日"
    return f"{done}，{later}"


# (名称, 执行, 挑不到是否 FAIL)：(a)(b) 是本用例要证明的两类，挑不到不能静默通过；(c) 挑不到写明跳过。
_BRANCHES = (
    ("a 发货后/款到发货", _run_dispatch_case, True),
    ("b 开票后", _run_invoice_case, True),
    ("c 无协议", _run_no_plan_case, False),
    ("d 款到发货", _run_prepaid_case, False),
    ("e/f 多来源协议不同", run_mixed, False),
)


def _run_body(run: _Run) -> tuple[str, str]:
    notes: list[str] = []
    missing: list[str] = []
    for name, runner, required in _BRANCHES:
        done = runner(run)
        if done is not None:
            notes.append(name + "：" + done)
        elif required:
            missing.append(name)
        else:
            notes.append(name + "：跳过（账套挑不到满足条件的发货单行）")
    record_branches(run, notes)
    if missing:
        raise _Fail("账套挑不到可用的发货单行，未覆盖：" + "、".join(missing) + "；已跑：" + "；".join(notes))
    return "PASS", "；".join(notes)


def sale_invoice_credit(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _run_body)


INVOICE_CREDIT_OPS = {"sale_invoice_credit": sale_invoice_credit}


def invoice_credit_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name="sale_invoice_credit", id_from="none")
    title = (
        "蓝字销售发票参照发货单立账字段与应收审核：发货后/款到发货到期日早于今天生单 200 且 bcredit=0 保留到期日，"
        "开票后 bcredit=1 按协议算日期，无协议 bcredit=0 清空三列，应收审核后立账次数恰为 1（能查出重复立账）"
    )
    return [CaseSpec("sale-invoice-credit", title, (), (step,), True, tags=_TAGS, routes=_ROUTES)]
