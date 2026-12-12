"""多行销售发票按行核销（arap/writeoff 的 line_id 及其取消）。挑单、回读 SQL 与 writeoff_multi 共用（writeoff_multi_sql）。

ar-writeoff-line：同 ar-writeoff-multi 挑一张恰好两行有余额（每行 ≥ 2）的本币销售发票和同一客户下够用的收款单行；
  账套的应收核销方式（AccInformation AR iGatherVertStyle）读库，reports/options（sys_id=AR）的 writeoff_by_line 应与之一致
  （没有该报表权限时只记一笔，不判失败）。
  按行核销的账套（选项 3）：
  1) 只核后一行 1.00：后一行少 1、前一行不动，响应 line_id 是后一行、lines 只有后一行；取消后复原；
  2) 两行各 1.00、后一行在前：两行各少 1；取消后复原；
  3) 后一行超过该行余额 0.01（仍不超过整张）：409 state_mismatch，余额不变。
  其他账套：
  1) 只核后一行 1.00：409 state_mismatch「该账套核销方式不支持按行核销」，余额不变；
  2) 前一行全额 + 后一行 1.00（等于按行先后分摊）：200，合并成整张，lines 两行；取消后复原。
挑不到单据记 N/A。核销成功之后任何一步失败，都尽力按核销号取消（writeoff.cancel_one），补偿也失败时留给快照还原。
"""

from __future__ import annotations

from decimal import Decimal, InvalidOperation

from co.e2e.casespec.assertutil import first_cell
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.casespec.writeoff import cancel_one
from co.e2e.casespec.writeoff_multi import CANCEL, ROUTE, _brief, _Ctx, _Fail, _ids, _lines, _one_item
from co.e2e.casespec.writeoff_multi_sql import line_mode_sql, multi_pick_sql
from co.e2e.casespec.writeoff_run import digits_of

OPTIONS = "/v1/reports/options"
NO_LINE_MODE = "该账套核销方式不支持按行核销"
_ONE = Decimal("1")
_CENT = Decimal("0.01")


def _line_mode(c: _Ctx) -> bool:
    return first_cell(run_guarded(c.env, line_mode_sql(), c.spec.name)).strip() == "3"


def _options(c: _Ctx, mode: bool) -> str:
    status, payload = c.send(OPTIONS, {"sys_id": "AR", "names": ["iGatherVertStyle"]})
    if status == 403:
        return "（reports/options 无权限，未核对 writeoff_by_line）"
    if status != 200 or payload.get("writeoff_by_line") is not mode:
        raise _Fail(f"reports/options 的 writeoff_by_line 应为 {mode}，实际 {_brief(status, payload)} "
                    f"{payload.get('writeoff_by_line')!r}")
    return ""


def _write(c: _Ctx, items: list[tuple[int, Decimal]], what: str) -> dict:
    status, payload = c.send(ROUTE, c.ask(items))
    if status != 200:
        raise _Fail(f"{what}应 200，实际 " + _brief(status, payload))
    digits = digits_of(payload.get("cancel_no"), "AR")
    if not digits:
        raise _Fail(f"{what}：cancel_no 不是 HXAR 开头：{payload.get('cancel_no')!r}，留给快照还原")
    c.open_no = digits
    return _one_item(payload, what)


def _cancel(c: _Ctx, what: str) -> None:
    status, payload = c.send(CANCEL, {"flag": "AR", "cancel_no": "HXAR" + c.open_no})
    if status != 200:
        raise _Fail(f"{what}：取消核销应 200，实际 " + _brief(status, payload))
    c.open_no = ""
    now = c.state()
    if now != c.before:
        raise _Fail(f"{what}：取消后应回到 {c.before}，实际 {now}")


def _refused(c: _Ctx, items: list[tuple[int, Decimal]], what: str, text: str = "") -> None:
    status, payload = c.send(ROUTE, c.ask(items))
    if status == 200:
        c.open_no = digits_of(payload.get("cancel_no"), "AR")
    if status != 409 or payload.get("code") != "state_mismatch" or text not in str(payload.get("message")):
        raise _Fail(f"{what}应 409 state_mismatch{text and '「' + text + '」'}，实际 " + _brief(status, payload))
    if c.state() != c.before:
        raise _Fail(f"{what}被拒之后余额变了")


def _expect(c: _Ctx, first: Decimal, second: Decimal, rows: int, what: str) -> None:
    # 两行各核掉 first、second 之后（收款单行、发票合计、两行、9P 行数、负数行数）。
    b = c.before
    want = [b[0] - first - second, b[1] - first - second, b[2] - first, b[3] - second, b[4] + rows, Decimal(0)]
    now = c.state()
    if now != want:
        raise _Fail(f"{what}后（收款单行、发票合计、两行、9P 行数、负数行数）应为 {want}，实际 {now}")


def _by_line(c: _Ctx) -> None:
    item = _write(c, [(c.second, _ONE)], "只核后一行")
    if item.get("line_id") != c.second or _lines(item) != [(c.second, _ONE)]:
        raise _Fail(f"只核后一行：响应应落在行 {c.second}，实际 {item!r}"[:200])
    _expect(c, Decimal(0), _ONE, 1, "只核后一行")
    _cancel(c, "只核后一行")
    item = _write(c, [(c.second, _ONE), (c.first, _ONE)], "两行倒序各 1")
    if _lines(item) != [(c.first, _ONE), (c.second, _ONE)]:
        raise _Fail(f"两行倒序各 1：响应 lines 应为两行各 1，实际 {_lines(item)}")
    _expect(c, _ONE, _ONE, 2, "两行倒序各 1")
    _cancel(c, "两行倒序各 1")
    _refused(c, [(c.second, c.before[3] + _CENT)], "后一行超过该行余额")


def _by_order(c: _Ctx) -> None:
    _refused(c, [(c.second, _ONE)], "只核后一行", NO_LINE_MODE)
    b = c.before
    item = _write(c, [(c.first, b[2]), (c.second, _ONE)], "前一行全额 + 后一行 1")
    if _lines(item) != [(c.first, b[2]), (c.second, _ONE)]:
        raise _Fail(f"前一行全额 + 后一行 1：响应 lines 不对：{_lines(item)}")
    _expect(c, b[2], _ONE, 2, "前一行全额 + 后一行 1")
    _cancel(c, "前一行全额 + 后一行 1")


def line_run(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    cell = first_cell(run_guarded(env, multi_pick_sql(), spec.name))
    if not cell:
        return "N/A", "没有恰好两行有余额的本币销售发票和同一客户下余额够整张核销的收款单行"
    c = _Ctx(env, spec, _ids([part.strip() for part in cell.split("|")]))
    try:
        c.before = c.state()
        mode = _line_mode(c)
        note = _options(c, mode)
        (_by_line if mode else _by_order)(c)
    except (_Fail, RuntimeError, ValueError, InvalidOperation, OSError) as exc:
        extra = ""
        if c.open_no:
            _gone, extra = cancel_one(env, "AR", c.open_no)
        return "FAIL", f"发票 {c.invoice}：{exc}{'；' + extra if extra else ''}"[:300]
    if mode:
        done = "按行核销账套：只核后一行、两行倒序各落在所给的行，取消后复原；超过该行余额 409"
    else:
        done = "非按行核销账套：只核后一行 409，前一行核满再核后一行合并成整张，取消后复原"
    return "PASS", f"发票 {c.invoice}（行 {c.first}、{c.second}）：{done}{note}"


WRITEOFF_LINE_OPS = {"hxl_line_ar": line_run}


def writeoff_line_cases() -> list[CaseSpec]:
    # 与 ar-writeoff-multi 同标签：同一侧的核销在桥里串行，调度上也不同时跑。
    title = "多行销售发票按行核销：按行核销的账套落在所给的行（后一行、倒序两行），超过该行余额 409；其他账套只收按行先后的请求"
    return [
        CaseSpec(
            "ar-writeoff-line",
            title,
            (),
            (Step("custom", sql_name="hxl_line_ar", id_from="none"),),
            True,
            optional=True,
            tags=frozenset(("w:ar_receipt", "w:sale_invoice")),
            routes=(ROUTE, CANCEL, OPTIONS),
        )
    ]
