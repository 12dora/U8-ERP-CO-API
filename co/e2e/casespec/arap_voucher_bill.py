"""外币发票 + 外币应收单合并制单 `arap-voucher-invoice-bill`：预览、制单与原路退回。

挑一张外币蓝字发票克隆成当天的未审核发票，应收单照账套里同币种的手工应收单取两个本币对方科目：
1. 预演组合（transactions 的 dry_run）：应收审核 → 新增应收单 → 审核 → 合并制单，取计划分录；之后客户往来、应收单、凭证都不变，
   应收单的编号历史（VoucherHistory）不变、响应没有 number_may_skip。先不改科目预演一次，取发票第一条收入行的默认科目，再给该行
   指定另一个末级收入科目（income_accounts）、应收单第一行对方科目换到借方（opposite_accounts）预演一次：只有发票这一行改写，
   应收单的第一行记借方负数、位置不变；挑不到另一个科目时 N/A；
2. 逐步正式执行同样四步：制单响应、库里的凭证分录与预览逐行相同（来源单据类型、科目、金额、币种、汇率、客户、摘要）；
   应收单往来行是外币（原币 = 两行合计）、对方行只记本币；往来明细按发票、应收单各自回写同一个外部业务号，
   ino_id 指向的分录的来源类型、单号、科目、金额就是这张单据的，客户余额的增加等于凭证的往来借方；改写的科目在响应的
   income_lines 和库里的凭证上与预览相同。制单前把 income_accounts 的键换成应收单的行，预演 400；
   opposite_accounts 给凭证上没有的科目，预演 400；应收单单独制单：U8 制单引擎（use_engine）的对方分录都在贷方正数，
   同桥缺省；换方向制单后重做改摘要，方向沿用，再取消；
3. 取消制单只给发票类型 409，带 ids 预演给出两张来源单据；
4. 退回用一个正式组合：取消制单 → 弃审应收单 → 删除应收单 → 弃审发票，客户往来、应收单、凭证、发票状态回到开始时。
确认发票再没有往来明细、凭证和应收审核之后才删除克隆的发票，否则保留并 FAIL。挑不到外币发票或两行对方科目的外币应收单时 N/A。SQL 见 arap_voucher_bill_sql。
"""

from __future__ import annotations

from decimal import ROUND_HALF_UP, Decimal
from typing import NamedTuple

from co.e2e.casespec import arap_gl_edit_mixed_sql as mq
from co.e2e.casespec import arap_voucher_bill_sql as q
from co.e2e.casespec.arap_voucher_income_sql import account_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.steps import auth_fields
from co.e2e.casespec.stock_plus import _Fail, _guard, _Run
from co.e2e.compose_mode import raw_call
from co.e2e.compose_registry import COMPOSE_ROUTE

_CREATE = "/v1/vouchers/create"
_VERIFY = "/v1/vouchers/verify"
_DELETE = "/v1/vouchers/delete"
_VOUCHER = "/v1/arap/voucher"
_DROP = "/v1/arap/voucher/delete"
_REDO = "/v1/arap/voucher/redo"
_INV = "sale_invoice"
_BILL = "ar_bill"
_MEMO = "CO桥回归发票加应收单"
_AMOUNTS = (Decimal("1000"), Decimal("50"))
# 应收单原币合计（整链用例里是运保费）。
FREIGHT = sum(_AMOUNTS, Decimal(0))
_CENT = Decimal("0.01")
_CLONE = "E2EBILL_"


class Pick(NamedTuple):
    ref: str
    cus: str
    cur: str
    rate: str
    account: str
    contra1: str
    contra2: str
    dept: str
    person: str


def local(amount: Decimal, rate: str) -> Decimal:
    return (amount * Decimal(rate)).quantize(_CENT, rounding=ROUND_HALF_UP)


def bill_body(pick: Pick, day: str) -> dict:
    """应收单正文：表头外币与汇率，两行对方科目只给原币，本币由桥折算。"""
    head = {"cDwCode": pick.cus, "cCode": pick.account, "cexch_name": pick.cur, "iExchRate": pick.rate, "dVouchDate": day, "cDigest": _MEMO}
    aux = {key: value for key, value in (("cDeptCode", pick.dept), ("cPerson", pick.person)) if value}
    head.update(aux)
    pairs = zip((pick.contra1, pick.contra2), _AMOUNTS, strict=True)
    lines = [{"cCode": code, "iAmount_f": int(amount), **aux} for code, amount in pairs]
    return {"type": _BILL, "head": head, "lines": lines}


def _voucher_body(sbv: int, bill: object, day: str, income: dict[str, str] | None = None, opposite: str = "") -> dict:
    ids = [{"type": _INV, "id": sbv}, {"type": _BILL, "id": bill}]
    body = {"flag": "AR", "type": _INV, "ids": ids, "voucher_date": day, "digest": _MEMO}
    given = {"income_accounts": income} if income else {}
    return {**body, **given, **({"opposite_accounts": [opposite]} if opposite else {})}


def _compose(run: _Run, steps: list[dict], dry: bool, what: str) -> tuple[list[dict], list[str]]:
    """各步结果与提醒码。"""
    fields = {**auth_fields(run.env), "steps": steps, "dry_run": dry}
    status, payload = raw_call(run.env.client, COMPOSE_ROUTE, fields)
    if status != 200 or payload.get("ok") is not True:
        raise _Fail(f"{what}：{status} {payload.get('code')} 第 {payload.get('step')} 步 {payload.get('message')}"[:240])
    return [step["result"] for step in payload["steps"]], payload.get("warnings") or []


def preview_steps(sbv: int, bill: dict, day: str, income: dict[str, str] | None = None, opposite: str = "") -> list[dict]:
    ref = {"$ref": "note.id"}
    return [
        {"path": "vouchers/verify", "body": {"type": _INV, "id": sbv, "action": "arap_verify"}},
        {"path": "vouchers/create", "as": "note", "body": bill},
        {"path": "vouchers/verify", "body": {"type": _BILL, "id": ref, "action": "verify"}},
        {"path": "arap/voucher", "body": _voucher_body(sbv, ref, day, income, opposite)},
    ]


def back_steps(sbv: int, note: int, pz: str) -> list[dict]:
    drop = {"flag": "AR", "pz_id": pz, "type": _INV, "ids": _voucher_body(sbv, note, "")["ids"]}
    return [
        {"path": "arap/voucher/delete", "body": drop},
        {"path": "vouchers/verify", "body": {"type": _BILL, "id": note, "action": "unverify"}},
        {"path": "vouchers/delete", "body": {"type": _BILL, "id": note}},
        {"path": "vouchers/verify", "body": {"type": _INV, "id": sbv, "action": "arap_unverify"}},
    ]


def _num(value: object) -> Decimal:
    return Decimal(str(value or 0)).quantize(_CENT)


def _rate(cur: str, value: object) -> str:
    """汇率只在外币行上比较。"""
    return format(Decimal(str(value or 0)).normalize(), "f") if cur else ""


def plan_shape(lines: list[dict], docs: list[dict]) -> list[str]:
    """预览（currency / fc）与制单响应（currency / debit_fc / credit_fc）的分录取同一形状：
    来源类型|科目|借|贷|币种|原币|汇率|客户|摘要。docs 是凭证的来源单据（code、vouch_type），预览里应收单的单号是临时的，只比类型。"""
    types = {doc["code"]: doc["vouch_type"] for doc in docs}
    rows = []
    for line in lines:
        fc = line.get("fc") if "fc" in line else _num(line.get("debit_fc")) + _num(line.get("credit_fc"))
        cur = line.get("currency") or ""
        money = f"{_num(line['debit'])}|{_num(line['credit'])}|{cur}|{_num(fc)}|{_rate(cur, line.get('rate'))}"
        source = types.get(line.get("bill_code"), "")
        rows.append(f"{source}|{line['account']}|{money}|{line.get('customer') or ''}|{line.get('digest') or ''}")
    return rows


def gl_shape(rows: list[str]) -> list[str]:
    """库里的凭证分录（lines_sql）取与 plan_shape 相同的形状。"""
    shaped = []
    for row in rows:
        source, account, debit, credit, cur, debit_fc, credit_fc, rate, cus, digest = row.split("|")
        shaped.append(f"{source}|{account}|{debit}|{credit}|{cur}|{_num(debit_fc) + _num(credit_fc)}|{_rate(cur, rate)}|{cus}|{digest}")
    return shaped


class Ask(NamedTuple):
    """一次用例的发票、应收单正文、客户和开始时的现状。"""

    sbv: int
    bill: dict
    cus: str
    before: str


def _preview(run: _Run, ask: Ask, income: dict[str, str] | None = None, opposite: str = "") -> dict:
    numbers = run.cells(q.numbers_sql())
    results, warnings = _compose(run, preview_steps(ask.sbv, ask.bill, run.env.today, income, opposite), True, "预演合并凭证")
    voucher = (results[3].get("detail") or {}).get("voucher") or {}
    if results[3].get("dry_run") is not True or not voucher.get("lines"):
        raise _Fail("预演组合的制单步骤没有计划凭证")
    after = run.cell(q.ledger_sql(ask.cus, str(ask.sbv)))
    if after != ask.before:
        raise _Fail(f"预演后现状变了：{ask.before} → {after}")
    moved = run.cells(q.numbers_sql())
    if not numbers or moved != numbers or "number_may_skip" in warnings:
        raise _Fail(f"预演占用了应收单单号：{numbers} → {moved}，提醒 {warnings}")
    return voucher


def income_rows(voucher: dict, code: str, own: bool = True) -> list[tuple]:
    """income_lines 里发票（own）或应收单的行：行主键、金额、默认科目、实际科目、是否改写、分录号。"""
    keys = ("line_id", "amount", "default_account", "account", "overridden", "entry")
    lines = voucher.get("income_lines") or []
    return [tuple(line.get(key) for key in keys) for line in lines if (line.get("bill_code") == code) is own]


def income_problem(voucher: dict, code: str, income: dict[str, str]) -> str:
    """只有 income_accounts 给的发票行改写成指定科目，并在凭证上有该科目、同金额的贷方分录；应收单的行不改写。"""
    rows = income_rows(voucher, code)
    changed = {str(row[0]): row[3] for row in rows if row[4]}
    if changed != income:
        return f"改写的发票行 {changed}，应为 {income}"
    notes = income_rows(voucher, code, own=False)
    if len(notes) != len(_AMOUNTS) or any(row[4] for row in notes):
        return f"应收单的对方行应有 {len(_AMOUNTS)} 行且都不改写，实际 {notes}"
    credits = {(line["account"], _num(line["credit"])) for line in voucher["lines"] if line.get("bill_code") == code}
    missing = [row for row in rows if row[4] and (row[3], _num(row[1])) not in credits]
    return f"凭证上没有改写后的收入分录：{missing}" if missing else ""


def _choose(run: _Run, voucher: dict, code: str) -> dict[str, str]:
    """发票第一条收入行 → 凭证上没用到的另一个末级收入科目（先找同一个一级科目的）；挑不到为空。"""
    rows = income_rows(voucher, code)
    if not rows or any(row[4] for row in rows):
        raise _Fail(f"不改科目的预演应带发票的收入行且都未改写，实际 {rows}")
    used = tuple(sorted({line["account"] for line in voucher["lines"]}))
    year = run.env.today[:4]
    target = run.cell(account_sql(year, rows[0][3][:4], used)) or run.cell(account_sql(year, "60", used))
    return {str(rows[0][0]): target} if target else {}


def bill_problem(rows: list[str], pick: Pick) -> str:
    """凭证上应收单的三行：往来借方是外币且等于两行合计，对方两行只记本币；第一行换到借方负数，仍排在往来分录之后。"""
    got = [row.split("|")[1:7] for row in rows if row.startswith("R0|")]
    total = FREIGHT
    head = local(total, pick.rate)
    second = local(_AMOUNTS[1], pick.rate)
    want = [
        [pick.account, str(head), "0.00", pick.cur, f"{total:.2f}", "0.00"],
        [pick.contra1, str(second - head), "0.00", "", "0.00", "0.00"],
        [pick.contra2, "0.00", str(second), "", "0.00", "0.00"],
    ]
    return "" if got == want else f"应收单分录 {got}，期望 {want}"


def head_problem(rows: list[str], pick: Pick) -> str:
    """每行摘要是请求的摘要；外币（往来）行的客户与汇率是单据的。"""
    for row in rows:
        cell = row.split("|")
        if cell[9] != _MEMO:
            return f"分录摘要不是请求的摘要：{row}"
        if cell[4] and (cell[8] != pick.cus or Decimal(cell[7]) != Decimal(pick.rate)):
            return f"往来分录的客户或汇率不对：{row}，应为 {pick.cus} / {pick.rate}"
    return ""


def source_problem(marks: list[str], codes: dict[str, str]) -> str:
    """每张来源单据的往来明细，ino_id 指向的分录就是它自己的：来源类型、单号、科目、客户、本币与原币金额都相同。"""
    seen = set()
    for mark in marks:
        kind, code, _entry, account, cus, debit, fc, *line = mark.split("|")
        if line != [kind, code, account, cus, debit, fc]:
            return f"往来明细与它的 ino_id 分录不符：{mark}"
        seen.add((kind, code))
    return "" if seen == set(codes.items()) else f"往来明细的来源单据 {sorted(seen)}，应为 {codes}"


def marks_problem(marks: list[str], rows: list[str], before: str, after: str) -> str:
    """往来明细合计等于凭证上往来（外币）借方；客户余额的增加也等于它。"""
    own = [row.split("|") for row in rows if row.split("|")[4]]
    debit = sum((Decimal(row[2]) for row in own), Decimal(0))
    foreign = sum((Decimal(row[5]) for row in own), Decimal(0))
    found = [row.split("|") for row in marks]
    if (sum(Decimal(row[5]) for row in found), sum(Decimal(row[6]) for row in found)) != (debit, foreign):
        return f"往来明细合计 {marks} 与凭证往来借方 {debit} / {foreign} 不符"
    old, new = before.split("|"), after.split("|")
    moved = (Decimal(new[1]) - Decimal(old[1]), Decimal(new[2]) - Decimal(old[2]))
    return "" if moved == (debit, foreign) else f"客户余额增加 {moved}，应为 {debit} / {foreign}"


class Made(NamedTuple):
    note: int
    pz: str
    shape: list[str]
    # 来源单据：单据类型 → 单号。
    codes: dict[str, str]
    # 制单响应（lines、income_lines）。
    voucher: dict


def _foreign_key(run: _Run, sbv: int, note: int, target: str) -> None:
    """income_accounts 的键换成应收单的行：预演 400，field 指向该键。"""
    plain = run.ok(_VOUCHER, {**_voucher_body(sbv, note, run.env.today), "dry_run": True}, "预演合并制单")
    rows = income_rows((plain.get("detail") or {}).get("voucher") or {}, f"{_CLONE}{sbv}", own=False)
    if not rows:
        raise _Fail("预演的 income_lines 没有应收单的行")
    key = str(rows[0][0])
    status, got = run.send(_VOUCHER, {**_voucher_body(sbv, note, run.env.today, {key: target}), "dry_run": True})
    if status != 400 or got.get("field") != f"income_accounts.{key}":
        raise _Fail(f"应收单的行 {key} 作 income_accounts 的键应 400，实际 {status} {got.get('code')} {got.get('field')}")


def _plan_lines(run: _Run, body: dict, what: str) -> list[tuple[str, Decimal, Decimal]]:
    got = run.ok(_VOUCHER, {**body, "dry_run": True}, what)
    lines = ((got.get("detail") or {}).get("voucher") or {}).get("lines") or []
    return [(line["account"], _num(line["debit"]), _num(line["credit"])) for line in lines]


def note_problem(engine: list[tuple], bridge: list[tuple], opposite: str) -> str:
    """应收单单独制单的预演：引擎与桥缺省相同，对方科目（除往来外）都是贷方正数。"""
    if engine != bridge:
        return f"引擎分录 {engine} 与桥缺省 {bridge} 不同"
    sides = [(debit, credit > 0) for account, debit, credit in engine if account == opposite]
    return "" if sides == [(Decimal("0.00"), True)] else f"引擎的对方分录 {opposite} 应为贷方正数：{engine}"


def turned_problem(rows: list[dict], opposite: str) -> str:
    """重做后（或制单后）的分录：指定科目在借方负数，贷方为 0。"""
    hit = [(_num(row["debit"]), _num(row["credit"])) for row in rows if row["account"] == opposite]
    return "" if len(hit) == 1 and hit[0][0] < 0 and hit[0][1] == 0 else f"科目 {opposite} 应在借方负数，实际 {hit}"


def _alone(run: _Run, note: int, opposite: str) -> None:
    """应收单单独制单：引擎对照；换方向制单 → 重做改摘要（方向沿用）→ 取消。"""
    body = {"flag": "AR", "type": _BILL, "id": note, "voucher_date": run.env.today, "digest": _MEMO}
    engine = _plan_lines(run, {**body, "use_engine": True}, "引擎预演应收单制单")
    problem = note_problem(engine, _plan_lines(run, body, "预演应收单制单"), opposite)
    if problem:
        raise _Fail(problem)
    made = run.ok(_VOUCHER, {**body, "opposite_accounts": [opposite]}, "应收单换方向制单")
    drop = {"flag": "AR", "pz_id": str(made.get("pz_id") or "")}
    run.undo.append((_DROP, drop, "取消应收单制单"))
    redo = run.ok(_REDO, {**drop, "type": _BILL, "digest": _MEMO + "重做"}, "重做应收单凭证")
    problem = turned_problem(made["lines"], opposite) or turned_problem(redo["after"], opposite)
    if problem:
        raise _Fail(problem)
    run.ok(_DROP, drop, "取消应收单制单")
    run.undo.pop()


def _foreign_account(run: _Run, sbv: int, note: int, income: dict[str, str]) -> None:
    """opposite_accounts 给凭证上没有的科目（income_accounts 的目标科目，本次没有改写）：预演 400，field 指向该项。"""
    body = _voucher_body(sbv, note, run.env.today, None, next(iter(income.values())))
    status, got = run.send(_VOUCHER, {**body, "dry_run": True})
    if status != 400 or got.get("field") != "opposite_accounts.0":
        raise _Fail(f"凭证上没有的科目作 opposite_accounts 应 400，实际 {status} {got.get('code')} {got.get('field')}")


def _forward(run: _Run, sbv: int, bill: dict, income: dict[str, str]) -> Made:
    run.ok(_VERIFY, {"type": _INV, "id": sbv, "action": "arap_verify"}, "应收审核发票")
    run.undo.append((_VERIFY, {"type": _INV, "id": sbv, "action": "arap_unverify"}, "弃审发票"))
    created = run.ok(_CREATE, bill, "新增外币应收单")
    note = created["id"]
    run.drop(_BILL, note)
    run.ok(_VERIFY, {"type": _BILL, "id": note, "action": "verify"}, "审核应收单")
    run.unverify(_BILL, note)
    _foreign_key(run, sbv, note, next(iter(income.values())))
    _foreign_account(run, sbv, note, income)
    opposite = bill["lines"][0]["cCode"]
    _alone(run, note, opposite)
    made = run.ok(_VOUCHER, _voucher_body(sbv, note, run.env.today, income, opposite), "发票与应收单合并制单")
    pz = str(made.get("pz_id") or "")
    run.undo.append((_DROP, {"flag": "AR", "pz_id": pz}, "取消合并制单"))
    docs = made["bills"]
    want = [(_INV, sbv, f"{_CLONE}{sbv}"), (_BILL, note, created["code"])]
    if [(doc["type"], doc["id"], doc["code"]) for doc in docs] != want:
        raise _Fail(f"制单响应的来源单据 {docs}，应为 {want}")
    return Made(note, pz, plan_shape(made["lines"], docs), {doc["vouch_type"]: doc["code"] for doc in docs}, made)


def _refusals(run: _Run, sbv: int, note: int, pz: str) -> None:
    status, got = run.send(_DROP, {"flag": "AR", "pz_id": pz, "type": _INV})
    if status != 409 or got.get("code") != "state_mismatch":
        raise _Fail(f"只给发票类型取消混合凭证应 409，实际 {status} {got.get('code')}")
    drop = back_steps(sbv, note, pz)[0]["body"]
    dry = run.ok(_DROP, {**drop, "dry_run": True}, "预演取消合并制单")
    sources = [(one.get("type"), one.get("id")) for one in (dry.get("detail") or {}).get("sources") or []]
    if sources != [(_INV, sbv), (_BILL, note)]:
        raise _Fail(f"取消制单的来源单据不对：{sources}")


def _cycle(run: _Run, pick: Pick, sbv: int) -> tuple[str, str]:
    ledger = q.ledger_sql(pick.cus, str(sbv))
    before = run.cell(ledger)
    ask = Ask(sbv, bill_body(pick, run.env.today), pick.cus, before)
    own = f"{_CLONE}{sbv}"
    income = _choose(run, _preview(run, ask), own)
    if not income:
        return "N/A", "科目表里没有另一个末级、单据补得出辅助项的收入科目"
    plan = _preview(run, ask, income, pick.contra1)
    planned = plan_shape(plan["lines"], plan.get("sources") or [])
    note, pz, made, codes, voucher = _forward(run, sbv, ask.bill, income)
    rows = run.cells(q.lines_sql(pz))
    for got, what in ((made, "制单响应"), (gl_shape(rows), "库里的凭证")):
        if got != planned:
            raise _Fail(f"{what}与预览不同：{got} != {planned}")
    marks = run.cells(q.marks_sql(pz))
    problem = bill_problem(rows, pick) or head_problem(rows, pick) or source_problem(marks, codes)
    problem = problem or marks_problem(marks, rows, before, run.cell(ledger))
    problem = problem or income_problem(plan, own, income) or income_problem(voucher, own, income)
    if not problem and income_rows(voucher, own) != income_rows(plan, own):
        problem = f"制单响应的收入行与预览不同：{income_rows(voucher, own)} != {income_rows(plan, own)}"
    if problem:
        raise _Fail(problem)
    _refusals(run, sbv, note, pz)
    _compose(run, back_steps(sbv, note, pz), False, "退回组合")
    run.undo.clear()
    after = run.cell(ledger)
    if after != before or run.cells(q.lines_sql(pz)):
        raise _Fail(f"退回后没有复原：{before} → {after}")
    line, target = next(iter(income.items()))
    done = f"发票 {sbv} + 应收单 {note}（{pick.cur}）合并制单 {pz}：{len(rows)} 行与预览一致，发票行 {line} 改到科目 {target}，应收单科目 {pick.contra1} 记借方负数，一次退回后复原"
    return "PASS", done


def _body(run: _Run) -> tuple[str, str]:
    parts = run.pick(q.pick_sql(int(run.env.today[:4])), q.PICK_WIDTH)
    if parts is None:
        return "N/A", "账套挑不到外币销售发票，或没有同币种、两行本币对方科目的手工应收单"
    pick = Pick(*parts)
    raw = run.cell(mq.clone_sale_invoice_sql(int(pick.ref), run.env.today, _CLONE, 0))
    if not raw.isdigit():
        raise _Fail(f"克隆外币销售发票失败：{raw}")
    notes, done = [], ("", "")
    try:
        done = _cycle(run, pick, int(raw))
    except (_Fail, KeyError, RuntimeError, ValueError, ArithmeticError) as exc:
        notes.append(str(exc))
    left = run.cleanup()
    if left:
        notes.append("清理失败：" + left)
    kept = _drop_clone(run, int(raw), left)
    if kept:
        notes.append(kept)
    if notes:
        raise _Fail("；".join(notes))
    return done


def _drop_clone(run: _Run, sbv: int, left: str) -> str:
    """退回成功、且发票再没有往来明细、凭证、线索号和应收审核，才删克隆的发票；否则保留并返回原因。"""
    refs = "" if left else run.cell(q.refs_sql(str(sbv)))
    if refs != "0":
        return f"克隆的发票 {sbv} 仍有账务引用（{refs or '退回未完成'}），没有删除"
    run.cell(mq.delete_cloned_sale_sql(sbv))
    return ""


def voucher_bill(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _body)


VOUCHER_BILL_OPS = {"arap_voucher_invoice_bill": voucher_bill}


def voucher_bill_cases() -> list[CaseSpec]:
    tags = frozenset(("w:sale_invoice", "w:ar_bill", "new:ar_bill", "gl", "new:gl:转"))
    step = Step("custom", sql_name="arap_voucher_invoice_bill", id_from="none")
    title = "外币发票 + 外币应收单：未审核时预演合并凭证并改写发票一行的收入科目，应收单一行换到借方，合并制单与预览一致，一个组合退回后复原"
    routes = (_VERIFY, _CREATE, _DELETE, _VOUCHER, _DROP, _REDO, COMPOSE_ROUTE)
    return [CaseSpec("arap-voucher-invoice-bill", title, (), (step,), True, tags=tags, routes=routes)]
