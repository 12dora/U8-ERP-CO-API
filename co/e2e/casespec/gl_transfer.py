"""期间损益结转、自定义转账（gl/transfer/pnl、gl/transfer/custom，第二级写入）的核对。

期间损益结转由 U8 组件按收入、支出各生成一张（桥只核对、经 U8 应用服务保存），自定义转账由桥按定义计算。
gl-transfer-pnl-parity：挑不晚于今年、本期凭证全部记账的最近一个有 U8 期间损益凭证的期间 →
  以该期间最后一天为登录日期预演 gl/transfer/pnl（exclude_existing：不查结账、已做过，按当前已记账余额生成）→
  余额已结平（409「没有需要结转的金额」）PASS；生成了凭证时：一到两张（pack income / expense 各至多一张）、各自借贷平衡、
  detail.transfer.excluded 正好列出 U8 的那些期间损益凭证。
  桥 403 test_account_only / feature_disabled（账套不在 testAccounts 里或总开关未打开）时改跑不经桥的 SQL 口径（gl_transfer_sql.pnl_oracle_sql），
  一致记 N/A（说明里写明桥未核对），不一致 FAIL。
gl-transfer-custom-parity：同样挑有 U8 自定义转账凭证的期间，预演 gl/transfer/custom（全部定义、exclude_existing），
  按摘要把桥算出的凭证与 U8 的对上，逐行比对；U8 有、桥没算出的 FAIL（说明带桥的跳过原因）；
  桥算出、U8 当期没做的定义只记在说明里。403 记 N/A。用到按年取数（QM(…,年,…)）的定义桥不生成（口径未经实证），
  挑期间和比对都去掉这些定义的凭证；U8 做过的自定义转账全是这类时记 N/A。
gl-transfer-pnl-regen（生成一轮）：今年不晚于登录月份、总账未结账、除期间损益凭证外本期没有未记账凭证、已有的期间损益凭证
  （如有）未记账未审核的最近一个期间 → 已有的期间损益凭证先读出分录、再作废、删除（不补偿，留给快照还原；第一张作废被拒记 N/A）→
  预演：一到两张（pack income / expense）、各自借贷平衡（409 没有需要结转的金额等记 N/A）→ 经桥生成：响应 count 与张数一致、
  pack 与预演相同、各张 out_no 与凭证号互不相同，回读每张每行 coutsign 期间损益、有凭证线索号 cpzchcode、idoc=-1、
  同一个 GL+13 位的 coutno_id（实测如 GL0000000002672）且等于响应的 out_no、coutsysname 为空、未记账，分录与预演一致；
  删过原凭证时全部分录与原凭证逐行一致（diff_lines，同 12f4f11）→ 再生成 409 state_mismatch（新凭证未记账，同 12f4f11 报未记账）→ 作废、删除这些凭证。挑不到、403 记 N/A。
gl-transfer-pnl-complement（只缺一张时补生成另一张）：同 regen 挑期间、已有的期间损益凭证先作废删除 → 预演必须是收入、支出两张 →
  经桥生成两张（标记照 U8）→ 作废删除支出那张 → 审核、记账收入那张（被拒 N/A）→ 再生成：200、count 1、pack expense、
  existing 正好是已记账的收入凭证 {sign, no, pack}；本期恰有两张未作废的期间损益凭证（收入已记账、新生成的未记账且标记照 U8）→
  还原：新凭证作废删除、收入凭证取消记账、弃审、作废、删除（每步先记下、后进先出，失败也清理；有剩余 FAIL）。
  桥 403、没有开着的期间、预演不是两张、U8 无可结转 N/A，补生成不是 200 FAIL。
gl-transfer-test-only：非测试账套上预演本月期间损益结转应 403 test_account_only 或 feature_disabled；本账套是测试账套（不是 403）时 N/A。
步骤 kind 为 "custom"，GL_TRANSFER_OPS 并入 ops_run。
"""

from __future__ import annotations

import calendar
from collections import Counter
from collections.abc import Callable
from decimal import Decimal, InvalidOperation

from co.e2e.casespec import gl_transfer_sql as q
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.stock_plus import _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.gl_voucher_sql import GlKey, gl_key
from co.e2e.casespec.tier2 import TEST_ONLY, tier2_refused

PNL = "/v1/gl/transfer/pnl"
CUSTOM = "/v1/gl/transfer/custom"
VOID = "/v1/gl/vouchers/void"
DELETE = "/v1/gl/vouchers/delete"
VERIFY = "/v1/gl/vouchers/verify"
UNVERIFY = "/v1/gl/vouchers/unverify"
POST = "/v1/gl/vouchers/post"
UNPOST = "/v1/gl/vouchers/unpost"
_LINE_KEYS = ("dept", "person", "customer", "supplier", "item")
Line = tuple[str, ...]


def last_day(year: int, period: int) -> str:
    return f"{year:04d}-{period:02d}-{calendar.monthrange(year, period)[1]:02d}"


def _money(value: object) -> str:
    try:
        return str(Decimal(str(value if value is not None else 0)).quantize(Decimal("0.01")))
    except InvalidOperation as exc:
        raise _Fail(f"金额无法识别：{value}") from exc


def bridge_line(raw: dict) -> Line:
    """桥预演的一行分录 → 比较键。"""
    aux = tuple(str(raw.get(key) or "") for key in _LINE_KEYS)
    return (str(raw.get("account") or ""), *aux, _money(raw.get("debit")), _money(raw.get("credit")))


def u8_line(cell: str) -> Line:
    """lines_sql 的一行 → 比较键。"""
    parts = cell.split("|")
    if len(parts) != 8:
        raise _Fail("凭证分录回读不对：" + cell[:60])
    return (*parts[:6], _money(parts[6]), _money(parts[7]))


def _nonzero(lines: list[Line]) -> list[Line]:
    return [line for line in lines if Decimal(line[-2]) != 0 or Decimal(line[-1]) != 0]


def diff_lines(u8: list[Line], bridge: list[Line]) -> str:
    """两边分录的多重集合差；一致返回空串。"""
    left, right = Counter(_nonzero(u8)), Counter(_nonzero(bridge))
    if left == right:
        return ""
    gone = list((left - right).elements())
    extra = list((right - left).elements())
    head = f"U8 {sum(left.values())} 行、桥 {sum(right.values())} 行"
    return f"{head}；U8 有桥没有 {len(gone)} 行 {['|'.join(x) for x in gone[:2]]}；桥多 {len(extra)} 行 {['|'.join(x) for x in extra[:2]]}"


def bridge_vouchers(payload: dict) -> list[dict]:
    detail = payload.get("detail") if isinstance(payload.get("detail"), dict) else {}
    transfer = detail.get("transfer") if isinstance(detail.get("transfer"), dict) else {}
    found = transfer.get("vouchers")
    if not isinstance(found, list):
        raise _Fail("预演响应没有 detail.transfer.vouchers")
    return [item for item in found if isinstance(item, dict)]


def _lines_of(voucher: dict) -> list[Line]:
    raw = voucher.get("lines")
    return [bridge_line(item) for item in raw if isinstance(item, dict)] if isinstance(raw, list) else []


def _skipped(payload: dict) -> str:
    detail = payload.get("detail") if isinstance(payload.get("detail"), dict) else {}
    transfer = detail.get("transfer") if isinstance(detail.get("transfer"), dict) else {}
    items = transfer.get("skipped") if isinstance(transfer.get("skipped"), list) else []
    return "；".join(f"{item.get('tran_id', '')} {item.get('reason', '')}" for item in items[:3] if isinstance(item, dict))


def _dry(run: _Run, route: str, year: int, period: int, login: str) -> tuple[int, dict]:
    body = {"fiscal_year": year, "period": period, "dry_run": True, "exclude_existing": True, "date": login}
    return run.send(route, body)


def _month(run: _Run, kind: str) -> tuple[int, int]:
    row = run.pick(q.month_sql(run.env.today[:4], kind), q.MONTH_COLS)
    if row is None:
        raise _NotApplicable(f"没有本期凭证全部记账、又有 U8「{kind}」结转凭证的期间")
    return int(row[0]), int(row[1])


def _u8_vouchers(run: _Run, year: int, period: int, kind: str) -> list[list[str]]:
    rows = [cell.split("|") for cell in run.cells(q.vouchers_sql(year, period, kind))]
    if not rows or any(len(row) != 7 for row in rows):
        raise _Fail(f"{year}年{period}期 U8 结转凭证回读不对")
    return rows


def _u8_lines(run: _Run, year: int, period: int, rows: list[list[str]]) -> list[Line]:
    lines: list[Line] = []
    for row in rows:
        lines += [u8_line(cell) for cell in run.cells(q.lines_sql(year, gl_key(period, row[0], row[1])))]
    return lines


def _refused(status: int, payload: dict, what: str) -> None:
    if tier2_refused(status, payload):
        raise _NotApplicable(f"桥没开第二级写入或账套不在 testAccounts 里（403 {payload.get('code')}），{what}未经桥核对")
    if status != 200 or payload.get("dry_run") is not True:
        raise _Fail(f"预演{what}：{status} {payload.get('code')} {payload.get('message')}"[:240])


def _oracle(run: _Run, year: int, period: int) -> None:
    cell = run.cell(q.pnl_oracle_sql(year, period))
    parts = cell.split("|", 2)
    if len(parts) != 3:
        raise _Fail("SQL 口径回读不对：" + cell[:60])
    total, bad, first = parts
    if bad != "0":
        raise _Fail(f"SQL 口径与 U8 {year}年{period}期期间损益凭证不一致 {bad}/{total} 项，首项 {first}"[:240])
    raise _NotApplicable(
        f"桥没开第二级写入或账套不在 testAccounts 里（403），桥未核对；不经桥的 SQL 口径与 U8 {year}年{period}期期间损益凭证 {total} 项一致"
    )


def pnl_parity_body(run: _Run) -> tuple[str, str]:
    year, period = _month(run, q.PNL_SIGN)
    rows = _u8_vouchers(run, year, period, q.PNL_SIGN)
    status, payload = _dry(run, PNL, year, period, last_day(year, period))
    if tier2_refused(status, payload):
        _oracle(run, year, period)
    if (status, payload.get("code")) == (409, "state_mismatch") and _zero(payload):
        return "PASS", f"{year}年{period}期：U8 按当前已记账余额生成为零，已有的 {len(rows)} 张期间损益凭证已结平"
    _refused(status, payload, "期间损益结转")
    listed = _excluded(payload)
    if listed != sorted(f"{row[0]}-{row[1]}" for row in rows):
        raise _Fail(f"{year}年{period}期核对模式的 excluded {listed[:3]} 与 U8 的期间损益凭证不一致"[:240])
    made = _made_vouchers(payload)
    tail = f"U8 按当前余额另生成 {len(made)} 张 {sum(len(v[1]) for v in made)} 行（有结转后记账的凭证）"
    return "PASS", f"{year}年{period}期：已有 {len(rows)} 张期间损益凭证列在 excluded，{tail}"


def _excluded(payload: dict) -> list[str]:
    """预演 detail.transfer.excluded 的凭证键「类别-凭证号」，排好序。"""
    detail = payload.get("detail") if isinstance(payload.get("detail"), dict) else {}
    transfer = detail.get("transfer") if isinstance(detail.get("transfer"), dict) else {}
    excluded = transfer.get("excluded") if isinstance(transfer.get("excluded"), list) else []
    return sorted(f"{item.get('sign')}-{item.get('no')}" for item in excluded if isinstance(item, dict))


def _zero(payload: dict) -> bool:
    """余额已结平：桥 409「没有需要结转的金额」（U8 两类都没有生成分录）。"""
    return "没有需要结转的金额" in str(payload.get("message") or "")


def _made_vouchers(payload: dict) -> list[tuple[str, list[Line]]]:
    """预演应是一到两张非空、各自借贷平衡的凭证，pack 是 income / expense 且不重复（收入在前）；返回 [(pack, 分录)]。"""
    made = bridge_vouchers(payload)
    packs = [str(voucher.get("pack") or "") for voucher in made]
    out = [(pack, _lines_of(voucher)) for pack, voucher in zip(packs, made, strict=True)]
    ordered = packs in (["income"], ["expense"], ["income", "expense"])
    if not ordered or any(not lines or _sums(lines)[0] != _sums(lines)[1] for _, lines in out):
        raise _Fail(f"预演应是一到两张借贷平衡的期间损益凭证（收入在前）：pack {packs}，行数 {[len(x[1]) for x in out]}")
    return out


def _sums(lines: list[Line]) -> tuple[Decimal, Decimal]:
    debit = sum((Decimal(line[-2]) for line in lines), Decimal(0))
    return debit, sum((Decimal(line[-1]) for line in lines), Decimal(0))


def _custom_month(run: _Run) -> tuple[int, int]:
    """挑有不按年取数的 U8 自定义转账凭证的期间；只有按年取数的记 N/A。"""
    row = run.pick(q.month_sql(run.env.today[:4], q.CUSTOM_SIGN, skip_year=True), q.MONTH_COLS)
    if row is not None:
        return int(row[0]), int(row[1])
    _month(run, q.CUSTOM_SIGN)
    raise _NotApplicable("U8 生成过的自定义转账都用到按年取数（QM(…,年,…)），桥暂不支持（请在 U8 客户端生成），未核对")


def custom_parity_body(run: _Run) -> tuple[str, str]:
    year, period = _custom_month(run)
    yearly = set(run.cells(q.year_digests_sql()))
    rows = [row for row in _u8_vouchers(run, year, period, q.CUSTOM_SIGN) if row[2] not in yearly]
    if not rows:
        raise _NotApplicable(f"{year}年{period}期 U8 自定义转账凭证都属于按年取数的定义，桥暂不支持，未核对")
    status, payload = _dry(run, CUSTOM, year, period, last_day(year, period))
    _refused(status, payload, "自定义转账")
    made = {str(voucher.get("digest") or ""): voucher for voucher in bridge_vouchers(payload)}
    checked = []
    for digest in sorted({row[2] for row in rows}):
        voucher = made.get(digest)
        if voucher is None:
            raise _Fail(f"{year}年{period}期 U8 有自定义转账「{digest}」，桥没算出（跳过：{_skipped(payload)}）"[:240])
        mine = [row for row in rows if row[2] == digest]
        problem = diff_lines(_u8_lines(run, year, period, mine), _lines_of(voucher))
        if problem:
            raise _Fail(f"{year}年{period}期自定义转账「{digest}」分录不一致：{problem}"[:240])
        checked.append(digest)
    extra = sorted(set(made) - set(checked))
    tail = f"；桥另算出 U8 当期没做的 {extra[:3]}" if extra else ""
    tail += f"；按年取数的定义 {len(yearly)} 个未核对" if yearly else ""
    return "PASS", f"{year}年{period}期：{len(checked)} 个自定义转账与 U8 凭证逐行一致{tail}"[:240]


def _drop_u8(run: _Run, period: int, rows: list[list[str]]) -> None:
    for index, row in enumerate(rows):
        ident = {"period": period, "sign": row[0], "no": int(row[1])}
        status, payload = run.send(VOID, ident)
        if status == 409 and index == 0:
            raise _NotApplicable(f"作废 U8 期间损益凭证 {row[0]}-{row[1]} 被拒：{payload.get('message')}"[:240])
        if status != 200:
            raise _Fail(f"作废 {row[0]}-{row[1]}：{status} {payload.get('code')} {payload.get('message')}（留给快照还原）"[:240])
        run.ok(DELETE, ident, f"删除 {row[0]}-{row[1]}")


def _body(year: int, period: int) -> dict:
    """不给 voucher_date：桥缺省月末，登录月份取登录日期（U8 不许凭证日期晚于系统日期）。"""
    return {"fiscal_year": year, "period": period}


def _preview(run: _Run, body: dict, note: str) -> list[tuple[str, list[Line]]]:
    status, payload = run.send(PNL, dict(body, dry_run=True))
    _refused_or_na(status, payload, note)
    return _made_vouchers(payload)


def _refused_or_na(status: int, payload: dict, note: str) -> None:
    if (status, payload.get("code")) == (409, "state_mismatch"):
        raise _NotApplicable(f"{note}本期不能结转期间损益（{payload.get('message')}）"[:240])
    _refused(status, payload, "期间损益结转")


def _drop_existing(run: _Run, year: int, period: int, count: str) -> tuple[list[Line], str]:
    """已有的期间损益凭证先读出分录再作废删除（留给快照还原）；删之前先探第二级写入：403 记 N/A，免得在非测试账套上白删。"""
    status, payload = run.send(PNL, dict(_body(year, period), dry_run=True, exclude_existing=True))
    if tier2_refused(status, payload):
        raise _NotApplicable(f"桥没开第二级写入或账套不在 testAccounts 里（403 {payload.get('code')}），未作废删除已有的凭证，未核对")
    rows = _u8_vouchers(run, year, period, q.PNL_SIGN)
    lines = _u8_lines(run, year, period, rows)  # 删之前读出，重新生成后逐行比对（同 12f4f11）
    _drop_u8(run, period, rows)
    return lines, f"作废删除 U8 的 {count} 张期间损益凭证（留给快照还原）；"


def _check_made(run: _Run, year: int, payload: dict, packs: list[str]) -> list[tuple[GlKey, list[Line]]]:
    raw = payload.get("vouchers")
    if not isinstance(raw, list) or payload.get("count") != len(packs) or len(raw) != len(packs):
        raise _Fail(f"生成的响应应是 {len(packs)} 张凭证：count {payload.get('count')}")
    got = [str(item.get("pack") or "") for item in raw if isinstance(item, dict)]
    if got != packs:
        raise _Fail(f"生成的 pack {got} 与预演 {packs} 不同")
    outs = {str(item.get("out_no") or "") for item in raw}
    nos = {(str(item.get("sign") or ""), str(item.get("no") or "")) for item in raw}
    if len(outs) != len(raw) or len(nos) != len(raw):
        raise _Fail(f"各张凭证的 out_no / 凭证号应互不相同：{sorted(outs)} {sorted(nos)}"[:240])
    return [_check_one(run, year, item) for item in raw]


def _check_one(run: _Run, year: int, item: dict) -> tuple[GlKey, list[Line]]:
    key = gl_key(item.get("period"), item.get("sign"), item.get("no"))
    run.undo.append((DELETE, {"period": key.period, "sign": key.sign, "no": key.no}, f"删除 {key.sign}-{key.no}"))
    run.undo.append((VOID, {"period": key.period, "sign": key.sign, "no": key.no}, f"作废 {key.sign}-{key.no}"))
    marks = run.cell(q.marks_sql(year, key)).split("|")
    counts, out_no = marks[:8], marks[8] if len(marks) == 9 else ""
    n = counts[0] if counts else "0"
    if n == "0" or counts != [n, n, n, n, n, "1", n, n]:
        head = "行数|期间损益|idoc|GL+13 位|制单系统|外部业务号|未记账|线索号"
        raise _Fail(f"{key.sign}-{key.no} 的标记不像 U8 的期间损益凭证（{head}）：{'|'.join(counts)}")
    if str(item.get("out_no") or "") != out_no:
        raise _Fail(f"{key.sign}-{key.no} 响应的 out_no {item.get('out_no')} 与保存的 coutno_id {out_no} 不同"[:240])
    return key, [u8_line(cell) for cell in run.cells(q.lines_sql(year, key))]


def regen_body(run: _Run) -> tuple[str, str]:
    year = int(run.env.today[:4])
    row = run.pick(q.cycle_month_sql(year, int(run.env.today[5:7])), 2)
    if row is None:
        raise _NotApplicable("本年第一个未结账的总账期间（只有这一期能记账）还有未记账凭证，或期间损益凭证已审核记账")
    period, note, u8 = int(row[0]), "", None
    if row[1] != "0":
        u8, note = _drop_existing(run, year, period, row[1])
    body = _body(year, period)
    preview = _preview(run, body, note)
    made = _check_made(run, year, run.ok(PNL, body, "经桥生成期间损益结转"), [pack for pack, _ in preview])
    for (_, want), (key, saved) in zip(preview, made, strict=True):
        problem = diff_lines(want, saved)
        if problem:
            raise _Fail(f"保存的 {key.sign}-{key.no} 与预演不一致：{problem}"[:240])
    problem = diff_lines(u8, [line for _, saved in made for line in saved]) if u8 is not None else ""
    if problem:
        raise _Fail(f"重新生成的凭证与原 U8 凭证不一致（留给快照还原）：{problem}"[:240])
    note += "分录与原凭证一致；" if u8 is not None else ""
    status, again = run.send(PNL, body)
    if (status, again.get("code")) != (409, "state_mismatch"):
        raise _Fail(f"再生成应 409 state_mismatch，实际 {status} {again.get('code')} {again.get('message')}"[:240])
    keys = "、".join(f"{key.sign}-{key.no}" for key, _ in made)
    return "PASS", f"{year}年{period}期：{note}U8 生成 {keys}（{len(made)} 张），标记、线索号与预演一致，再生成 409，已作废删除"[:240]


def _ident(key: GlKey) -> dict:
    return {"period": key.period, "sign": key.sign, "no": key.no}


def _gate(run: _Run, route: str, body: dict, what: str, back: tuple[str, dict, str]) -> None:
    """审核 / 记账收入凭证：409（序时、签字、已结账等）记 N/A，其他非 200 FAIL；成功就记下反向动作。"""
    status, payload = run.send(route, body)
    if status == 409:
        raise _NotApplicable(f"{what}被拒（{payload.get('code')} {payload.get('message')}），收入凭证记不了账，补生成未核对"[:240])
    if status != 200:
        raise _Fail(f"{what}：{status} {payload.get('code')} {payload.get('message')}"[:240])
    run.undo.append(back)


def _post_income(run: _Run, key: GlKey) -> None:
    label = f"{key.sign}-{key.no}"
    _gate(run, VERIFY, _ident(key), f"审核 {label}", (UNVERIFY, _ident(key), f"弃审 {label}"))
    check = {"period": key.period, "vouchers": [{"sign": key.sign, "no": key.no}]}
    _gate(run, POST, check, f"记账 {label}", (UNPOST, check, f"取消记账 {label}"))


def _check_existing(payload: dict, income: GlKey) -> None:
    raw = payload.get("existing")
    got = [(str(x.get("sign")), str(x.get("no")), str(x.get("pack"))) for x in raw if isinstance(x, dict)] if isinstance(raw, list) else []
    want = [(income.sign, str(income.no), "income")]
    if got != want:
        raise _Fail(f"补生成响应的 existing 应是已记账的收入凭证 {want}，实际 {got}"[:240])


def _complement(run: _Run, year: int, body: dict, income: GlKey) -> GlKey:
    """收入凭证已记账后再生成：只补支出一张；本期恰有两张期间损益凭证，收入已记账、新的未记账。"""
    status, payload = run.send(PNL, body)
    if status != 200:
        raise _Fail(f"收入凭证已记账后补生成应 200，实际 {status} {payload.get('code')} {payload.get('message')}"[:240])
    new = _check_made(run, year, payload, ["expense"])[0][0]
    _check_existing(payload, income)
    rows = _u8_vouchers(run, year, income.period, q.PNL_SIGN)
    state = {(row[0], row[1]): row[4] for row in rows}
    want = {(income.sign, str(income.no)): "1", (new.sign, str(new.no)): "0"}
    if state != want:
        raise _Fail(f"补生成后本期应有两张期间损益凭证（收入已记账、新的未记账）{want}，实际 {state}"[:240])
    return new


def complement_body(run: _Run) -> tuple[str, str]:
    year = int(run.env.today[:4])
    row = run.pick(q.cycle_month_sql(year, int(run.env.today[5:7]), first_open=True), 2)
    if row is None:
        raise _NotApplicable("本年第一个未结账的总账期间（只有这一期能记账）还有未记账凭证，或期间损益凭证已审核记账")
    period, note = int(row[0]), ""
    if row[1] != "0":
        note = _drop_existing(run, year, period, row[1])[1]
    body = _body(year, period)
    packs = [pack for pack, _ in _preview(run, body, note)]
    if packs != ["income", "expense"]:
        raise _NotApplicable(f"{note}{year}年{period}期预演是 {packs}，不是收入、支出两张，补生成无从核对")
    made = _check_made(run, year, run.ok(PNL, body, "经桥生成期间损益结转"), packs)
    run.settle(2)  # 作废、删除刚生成的支出凭证（后记下的两步）
    income = made[0][0]
    _post_income(run, income)
    new = _complement(run, year, body, income)
    run.settle(len(run.undo))  # 还原：新凭证作废删除 → 取消记账 → 弃审 → 收入凭证作废删除（后进先出）
    if run.cells(q.vouchers_sql(year, period, q.PNL_SIGN)):
        raise _Fail(f"还原后{year}年{period}期仍有期间损益凭证（留给快照还原）")
    return "PASS", (
        f"{year}年{period}期：{note}生成收入 {income.sign}-{income.no}、支出两张，作废删除支出、审核记账收入，"
        f"补生成支出 {new.sign}-{new.no}（existing 列出已记账的收入凭证），已取消记账、弃审、作废删除"
    )[:240]


def test_only_body(run: _Run) -> tuple[str, str]:
    year, period = int(run.env.today[:4]), int(run.env.today[5:7])
    status, payload = run.send(PNL, {"fiscal_year": year, "period": period, "dry_run": True})
    if tier2_refused(status, payload):
        return "PASS", f"预演期间损益结转 403 {payload.get('code')}（第二级写入只对测试账套开放）"
    raise _NotApplicable(f"本账套是测试账套（预演 {status} {payload.get('code')}），不核对第二级闸门")


def _op(body: Callable[[_Run], tuple[str, str]]) -> Callable[[Env, CaseSpec, Step], tuple[str, str]]:
    def run(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
        return _guard(env, spec, body)

    return run


GL_TRANSFER_OPS = {
    "gl_transfer_pnl_parity": _op(pnl_parity_body),
    "gl_transfer_custom_parity": _op(custom_parity_body),
    "gl_transfer_pnl_regen": _op(regen_body),
    "gl_transfer_pnl_complement": _op(complement_body),
    "gl_transfer_test_only": _op(test_only_body),
}


def gl_transfer_cases() -> list[CaseSpec]:
    # 预演读科目总账、辅助总账：与总账写入互斥（gl）。重新生成另作废删除凭证、取新凭证号、读结账状态（new:gl:转、period:close）。
    read = frozenset(("gl",))
    write = frozenset(("gl", "new:gl:转", "period:close"))
    specs = (
        ("gl-transfer-pnl-parity", "gl_transfer_pnl_parity", "期间损益结转核对模式预演：已结平为零，或收入、支出至多各一张且列出已有的凭证",
         read, (PNL,)),
        ("gl-transfer-custom-parity", "gl_transfer_custom_parity", "自定义转账预演（去掉已生成的）与 U8 的凭证按摘要逐行一致", read,
         (CUSTOM,)),
        ("gl-transfer-pnl-regen", "gl_transfer_pnl_regen", "期间损益结转一轮：U8 按收入、支出生成、标记与线索号照 U8、再生成 409、作废删除",
         write, (PNL, VOID, DELETE)),
        ("gl-transfer-pnl-complement", "gl_transfer_pnl_complement",
         "期间损益结转补生成：收入凭证已记账、支出凭证没有时只补支出一张并列出已有凭证、取消记账作废删除",
         write, (PNL, VOID, DELETE, VERIFY, UNVERIFY, POST, UNPOST)),
        ("gl-transfer-test-only", "gl_transfer_test_only", "非测试账套上期间损益结转预演 403 test_account_only / feature_disabled", read, (PNL,)),
    )
    return [
        CaseSpec(name, title, (), (Step("custom", sql_name=op, id_from="none"),), True, optional=True,
                 tags=tags, routes=routes)
        for name, op, title, tags, routes in specs
    ]
