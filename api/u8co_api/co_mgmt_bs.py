"""经营管理资产负债表 /v1/co/mgmt/bs：各账套读总账科目余额表（桥 reports/gl_balance，翻页读完），按行定义
（co_mgmt_bs_lines）归到资产负债表行，算合计、平衡检查和期末偿债比率；合并时各行相加，再抵销内部往来（co_mgmt_bs_elim）。

opening 取 period_from 的期初余额，closing 取 period_to 的期末余额，同一次调用（period_from..period_to）给出。
没有超过一级科目长度（行定义的 first_level）的前缀时只取一级科目（grade 1），否则只取末级科目，两种都不会重复计数。
行定义之外、有余额的科目列在 unmapped，并按科目编码首位归入未归类行（co_mgmt_bs_lines.unclassified_for）；
归不了类的只在 unmapped 里，差额见 difference。
金额一律用 Decimal 计算，出参才转成数字。被字段权限遮蔽（null）的金额保持 None；某一列有任何遮蔽时该列各行、合计、
差额都是 None（否则可由合计或差额反推被遮的数）。
"""

from __future__ import annotations

from collections.abc import Callable
from decimal import Decimal
from typing import Any

from u8co_api.co_ic_core import FanResult, call_acc, run_jobs, too_many
from u8co_api.co_mgmt_bs_elim import ic_eliminations
from u8co_api.co_mgmt_bs_lines import DEBIT, TOTALS, UNCLASSIFIED, BsLine, BsLines
from u8co_api.co_mgmt_core import (
    MASKED,
    ZERO,
    MgmtRun,
    account_error,
    madd,
    masked_union,
    mdec,
    money,
    report_failures,
    serve,
)
from u8co_api.co_mgmt_pnl import NOTE_UNREALIZED, _unposted
from u8co_api.co_models_ic import IcLogin
from u8co_api.co_models_mgmt_fin import MgmtBsIn

GL_PATH = "/v1/reports/gl_balance"
_GL_PAGE, _GL_PAGES = 1000, 20
COLUMNS = ("opening", "closing")
_BRIDGE = {"opening": "open", "closing": "close"}
_MONEY_KEYS = ("open_debit", "open_credit", "close_debit", "close_credit")
_CENT = Decimal("0.01")
_X2 = Decimal("0.01")
_X4 = Decimal("0.0001")
NOTE_RETAINED = "未分配利润含本年利润、利润分配和尚未结转的损益科目余额"
NOTE_EQUITY = "未抵销长期股权投资与子公司所有者权益"
BS_RATIOS = ("current_ratio", "quick_ratio", "cash_ratio", "debt_to_asset", "debt_to_equity")
# 原因码：取数被遮蔽、分母 ≤ 0。
MASKED_REASON = "masked"
NOT_POSITIVE = "denominator_not_positive"

Cell = dict[str, Decimal | None]
Amounts = dict[str, Cell]
# 带原因的数：（值, 原因码）；值为 None 时原因码说明为什么。
Val = tuple[Decimal | None, str | None]


def run_bs(request, caller, action: str, _bridge_path: str, body: MgmtBsIn) -> dict[str, Any]:
    return serve(request, caller, action, body, lambda run: compute_bs(run, body))


def gl_params(body: MgmtBsIn, lines: BsLines, acc: str) -> dict[str, Any]:
    params: dict[str, Any] = {
        "fiscal_year": body.fiscal_year,
        "period_from": body.period_from,
        "period_to": body.period_to,
        "include_unposted": body.include_unposted,
        "nonzero": True,
    }
    if lines.needs_leaf(acc):
        params["leaf_only"] = True
    else:
        params.update(grade_from=1, grade_to=1)
    return params


def fetch_gl(run: MgmtRun, body: MgmtBsIn, lines: BsLines) -> dict[str, FanResult]:
    """每个账套一个任务，按页读完科目余额表；只读 meta 读到的账套。"""
    jobs = {
        login.acc: _job(run.request, login, gl_params(body, lines, login.acc))
        for login in body.logins
        if login.acc in run.ok_accs
    }
    return run_jobs(run.request, jobs) if jobs else {}


def _job(request, login: IcLogin, params: dict[str, Any]) -> Callable[[], dict]:
    """按 next 读完全部页；各页的 masked_fields 合在一起。超过 _GL_PAGES 页仍有下一页时 422 ic_too_many_rows。"""

    def job() -> dict:
        items: list[dict] = []
        masked: set[str] = set()
        after: Any = None
        for _ in range(_GL_PAGES):
            request_body = dict(params, limit=_GL_PAGE)
            if after is not None:
                request_body["after"] = after
            reply = call_acc(request, login, GL_PATH, request_body)
            items.extend(item for item in reply.get("items") or [] if isinstance(item, dict))
            masked.update(name for name in reply.get(MASKED) or [] if isinstance(name, str))
            after = reply.get("next")
            if after is None or after == "":
                return {"items": items, MASKED: sorted(masked)}
        raise too_many(login.acc, _GL_PAGE * _GL_PAGES)

    return job


def compute_bs(run: MgmtRun, body: MgmtBsIn) -> dict[str, Any]:
    lines: BsLines = run.settings().mgmt_bs_lines
    results = fetch_gl(run, body, lines)
    warnings = report_failures(results)
    by_account: dict[str, dict] = {}
    amounts: dict[str, Amounts] = {}
    for acc, result in results.items():
        if not result.ok:
            by_account[acc] = account_error(result)
            continue
        reply = result.body or {}
        found, unmapped, masked = account_amounts(lines, acc, reply.get("items") or [], reply.get(MASKED) or [])
        amounts[acc] = found
        by_account[acc] = {"ok": True, **render(lines, found), "unmapped": unmapped}
        if masked:
            by_account[acc][MASKED] = masked
        warnings += _account_warnings(run, acc, body, unmapped)
    out: dict[str, Any] = {
        "by_account": by_account,
        "warnings": warnings,
        # 按请求的账套数算：meta 读不到的账套没有调用，也算不完整，不合并。
        "complete": len(amounts) == len(run.accs),
        "notes": [NOTE_RETAINED],
    }
    if run.consolidating and out["complete"] and run.group is not None:
        merged = consolidate_bs(run, body, lines, amounts, by_account)
        out["consolidated"] = merged["consolidated"]
        out["eliminations"] = merged["eliminations"]
        out["warnings"] = warnings + merged["warnings"]
        out["notes"] += merged["notes"]
        out["complete"] = merged["consolidated"] is not None
    return out


def net_value(item: dict, column: str) -> Decimal | None:
    """借减贷的余额；任一方被遮蔽时为 None。"""
    prefix = _BRIDGE[column]
    debit, credit = mdec(item, f"{prefix}_debit"), mdec(item, f"{prefix}_credit")
    if debit is None or credit is None:
        return None
    return debit - credit


def account_amounts(
    lines: BsLines, acc: str, items: list, bridge_masked: list
) -> tuple[Amounts, list[dict], list[str]]:
    """（行 id → 期初、期末金额（含用到的未归类行），行定义之外有余额的科目，被遮蔽的字段名）。
    unmapped 每项：code、name、opening、closing（借减贷）、line（归入的未归类行 id，归不了类为 null）。"""
    amounts: Amounts = {line.id: _zero() for line in lines.lines}
    outside: list[dict[str, Any]] = []
    masked = {name for name in bridge_masked if isinstance(name, str)}
    for item in (found for found in items if isinstance(found, dict)):
        code = str(item.get("code") or "")
        masked.update(key for key in _MONEY_KEYS if key in item and item[key] is None)
        values = {column: net_value(item, column) for column in COLUMNS}
        line = lines.line_for(acc, code)
        if line is None:
            if all(value == ZERO for value in values.values()):
                continue
            line = lines.unclassified_for(code, values["opening"], values["closing"])
            outside.append({"code": code, "name": item.get("name"), **_nums(values), "line": line and line.id})
            if line is None:
                continue
        _post(amounts.setdefault(line.id, _zero()), line, values)
    _blank(amounts, masked)
    return amounts, sorted(outside, key=lambda row: row["code"]), sorted(masked)


def _zero() -> Cell:
    return {column: ZERO for column in COLUMNS}


def _nums(values: Cell) -> dict[str, float | None]:
    return {column: _num(value) for column, value in values.items()}


def _post(cell: Cell, line: BsLine, values: Cell) -> None:
    sign = 1 if line.sign == DEBIT else -1
    for column in COLUMNS:
        cell[column] = madd(cell[column], values[column], sign)


def _blank(amounts: Amounts, masked: set[str]) -> None:
    """某一列（期初 open_*、期末 close_*）有被遮蔽的字段时，该列各行都置 None：不让「有数 / 为 0」和差额泄露被遮的数。"""
    for column in COLUMNS:
        prefix = _BRIDGE[column] + "_"
        if any(name.startswith(prefix) for name in masked):
            for cell in amounts.values():
                cell[column] = None


def _num(value: Decimal | None) -> float | None:
    return None if value is None else money(value)


def layout(lines: BsLines, amounts: Amounts) -> list[BsLine]:
    """出具的行：行定义的行，加上有数（或被遮蔽）的未归类行，各放在本类最后一行之后。"""
    found = list(lines.lines)
    for extra in UNCLASSIFIED:
        cell = amounts.get(extra.id)
        if cell is None or all(value == ZERO for value in cell.values()):
            continue
        same = [index for index, line in enumerate(found) if line.group == extra.group]
        found.insert(same[-1] + 1 if same else len(found), extra)
    return found


def totals_of(rows: list[BsLine], amounts: Amounts) -> Amounts:
    """合计行（TOTALS）：按 group 相加，含 None 的合计为 None。"""
    found: Amounts = {}
    for total_id, _name, groups in TOTALS:
        cell: Cell = {column: ZERO for column in COLUMNS}
        for line in rows:
            if line.group in groups:
                for column in COLUMNS:
                    cell[column] = madd(cell[column], amounts[line.id][column])
        found[total_id] = cell
    return found


def render(lines: BsLines, amounts: Amounts) -> dict[str, Any]:
    shown = layout(lines, amounts)
    totals = totals_of(shown, amounts)
    rows = [{"id": line.id, "name": line.name, "group": line.group, **_nums(amounts[line.id])} for line in shown]
    difference = {
        column: madd(totals["total_assets"][column], totals["total_liabilities_equity"][column], -1) for column in COLUMNS
    }
    gaps = list(difference.values())
    balanced = None if any(gap is None for gap in gaps) else all(abs(gap) < _CENT for gap in gaps if gap is not None)
    closing = {key: cell["closing"] for key, cell in (*amounts.items(), *totals.items())}
    ratios = solvency(lambda key: _val(closing.get(key)))
    return {
        "lines": rows,
        "totals": {key: {c: _num(cell[c]) for c in COLUMNS} for key, cell in totals.items()},
        "balanced": balanced,
        "difference": {column: _num(value) for column, value in difference.items()},
        "ratios": {key: ratios[key][0] for key in BS_RATIOS},
    }


def _val(value: Decimal | None) -> Val:
    return (value, None) if value is not None else (None, MASKED_REASON)


def diff(left: Val, right: Val) -> Val:
    if left[0] is None or right[0] is None:
        return None, left[1] if left[0] is None else right[1]
    return left[0] - right[0], None


def quotient(num: Val, den: Val, places: Decimal, scale: Decimal = Decimal(1)) -> tuple[float | None, str | None]:
    """num × scale ÷ den，保留 places；取不到时带原因码，分母 ≤ 0 时 NOT_POSITIVE。"""
    for value, reason in (num, den):
        if value is None:
            return None, reason
    if den[0] is None or num[0] is None or den[0] <= ZERO:
        return None, NOT_POSITIVE
    return float((num[0] * scale / den[0]).quantize(places)), None


def solvency(value: Callable[[str], Val]) -> dict[str, tuple[float | None, str | None]]:
    """期末偿债和杠杆比率：value(id) 给资产负债表行或合计行的期末数。"""
    ca, cl = value("current_assets"), value("current_liabilities")
    ta, tl, te = value("total_assets"), value("total_liabilities"), value("total_equity")
    return {
        "current_ratio": quotient(ca, cl, _X2),
        "quick_ratio": quotient(diff(ca, value("inventory")), cl, _X2),
        "cash_ratio": quotient(value("cash"), cl, _X2),
        "debt_to_asset": quotient(tl, ta, _X4),
        "debt_to_equity": quotient(tl, te, _X4),
        "equity_ratio": quotient(te, ta, _X4),
    }


def _account_warnings(run: MgmtRun, acc: str, body: MgmtBsIn, unmapped: list[dict]) -> list[str]:
    found: list[str] = []
    classified = [item["code"] for item in unmapped if item["line"] is not None]
    left = [item["code"] for item in unmapped if item["line"] is None]
    if classified:
        found.append(
            f"账套 {acc} 有 {len(classified)} 个科目不在资产负债表行定义里（{'、'.join(classified[:10])}），"
            "已按科目编码首位归入未归类行，可在行定义文件里明确归类"
        )
    if left:
        found.append(
            f"账套 {acc} 有 {len(left)} 个科目不在资产负债表行定义里、无法按编码首位归类（{'、'.join(left[:10])}），"
            "没有计入各行，差额见 difference"
        )
    if not body.include_unposted:
        count = _unposted(run.meta_body(acc), 1, body.period_to)
        if count:
            found.append(f"账套 {acc} 截至所选期末有 {count} 张未记账凭证，没有计入（include_unposted=false）")
    return found


def consolidate_bs(
    run: MgmtRun, body: MgmtBsIn, lines: BsLines, amounts: dict[str, Amounts], views: dict[str, dict]
) -> dict[str, Any]:
    """各账套各行相加，再从应收账款、应付账款减去内部往来。抵销取数失败时 consolidated 为 None。"""
    notes = [NOTE_EQUITY, NOTE_UNREALIZED]
    elims, warnings = ic_eliminations(run, body)
    if elims is None:
        return {"consolidated": None, "eliminations": [], "notes": notes, "warnings": warnings}
    merged: Amounts = {line.id: _zero() for line in lines.lines}
    for found in amounts.values():
        for line_id, cell in found.items():
            target = merged.setdefault(line_id, _zero())
            for column in COLUMNS:
                target[column] = madd(target[column], cell[column])
    for item in elims:
        target = merged.get(item["line"])
        if target is not None:
            target[item["column"]] = madd(target[item["column"]], mdec(item, "balance"), -1)
    masked = masked_union(views.values())
    # 某账套某列被遮蔽时，合并数的该列整列为 None（含只有别的账套才有的未归类行）。
    _blank(merged, set(masked))
    view: dict[str, Any] = render(lines, merged)
    view["unmapped"] = [{"acc": acc, **row} for acc, found in views.items() for row in found.get("unmapped") or []]
    if masked:
        view[MASKED] = masked
    return {"consolidated": view, "eliminations": elims, "notes": notes, "warnings": warnings}
