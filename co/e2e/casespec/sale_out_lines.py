"""销售出库按行生单（按来源行新增）的实测项：出库仓库、其他行缺货、与 U8 整单生成比对、超发、发货检验。

每条用例自建销售订单、发货单，自建自删（stock_plus._guard），挑不到数据记 N/A。改库存选项的用例独占运行，结束前还原。

sale-out-lines-warehouse：发货单 1 行 2 个在仓库 1。选项 bCanModifySaleoutWh 关闭：换到仓库 2 409，写原仓库照常（预演）；
  打开：仓库不存在 400、仓库 2 冻结时换到它 409、两个仓库指定单号 409、同一发货行分到两个仓库各 1 个 200 → 两张出库单，待出库各 1 →
  审核、弃审仓库 2 的那张（现存量减 1、回来）→ 删除后累计出库、现存量、待出库回到原值。
sale-out-lines-short-other：发货单两行，第 2 行的仓库没有现存量；选项 bSaleOutCheck 关闭（保存时就核对现存量）：整单 409，
  只出第 1 行 200。
sale-out-lines-oracle：同一张发货单先后预演整单（U8 MakeOutVouch）和按行出全部数量（Insert），两份出库单逐列相同，
  只有主键、单号、条码、时间、校验值类的列可以不同。
sale-out-over-dispatch：发货 2 个，出 3 个。选项 bOverDispOut 打开、存货超额上限 0.5：不给 allow_over_dispatch 或给 false 409，
  给 true 200、再出 1 个 409。给 true 但选项关闭，或没有超额上限：409。
sale-out-lines-status：发货单两行在两个仓库，带幂等键按行一次生成两张 → idempotency/status 答 executed，单据是主键最小的那张，
  单号是它自己的。
sale-out-lines-qa：把自建发货行标成需要发货检验，按行生单 409；去掉标记后 200。
"""

from __future__ import annotations

from collections.abc import Callable
from decimal import Decimal
from functools import partial

from co.e2e.casespec import flip_util as fu
from co.e2e.casespec.env import Env
from co.e2e.casespec.idem_routes import new_key
from co.e2e.casespec.idem_status import status_of
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sale_out_lines_sql import (
    doc_code_sql,
    excess_set_sql,
    excess_sql,
    freeze_sql,
    frozen_sql,
    option_sql,
    plain_pick_sql,
    qa_flag_sql,
    short_pick_sql,
    stock_state_sql,
)
from co.e2e.casespec.sale_out_trim import _brief, _dispatch_n, _flag_on, _order_n, _out_qty, _track
from co.e2e.casespec.sale_out_trim_sql import doc_rows_sql, multi_pick_sql
from co.e2e.casespec.stock_free_edit_sql import acc_opt_set_sql
from co.e2e.casespec.stock_plus import _SALE_ROUTES, _SALE_TAGS, _dec, _Fail, _guard, _Run
from co.e2e.casespec.stock_plus_sql import safe_lot

_GEN = "/v1/vouchers/generate"
_VERIFY = "/v1/vouchers/verify"
_OPT_WH, _OPT_OVER, _OPT_CHECK = "bCanModifySaleoutWh", "bOverDispOut", "bSaleOutCheck"
_NO_WH = "E2ENOWH"
_CONFLICT = (409, "state_mismatch")
_BAD = (400, "bad_request")
_OVER = "超过可生单数量"
_ALLOW = {"allow_over_dispatch": True}

Lines = list[dict]
Body = Callable[[_Run], tuple[str, str]]


# ---- 公共 ----


def _gen(run: _Run, dl: int, lines: Lines | None, **more: object) -> tuple[int, dict]:
    body: dict = {"type": "sale_out", "id": dl, **more}
    if lines is not None:
        body["lines"] = lines
    try:
        return run.send(_GEN, body)
    finally:  # 真实请求不论应答如何（含拒绝、504）都可能已经建单：查到的都记下删除。
        if "dry_run" not in more:
            _track(run, dl, {extra["id"] for _route, extra, _what in run.undo if extra["type"] == "sale_out"})


def _refused(run: _Run, dl: int, lines: Lines | None, want: tuple[int, str], text: str, **more: object) -> dict:
    status, payload = _gen(run, dl, lines, **more)
    if (status, payload.get("code")) != want or text not in str(payload.get("message") or ""):
        raise _Fail(f"应 {want[0]} {want[1]}「{text}」，实际 {_brief(status, payload)}")
    return payload


def _made(run: _Run, dl: int, lines: Lines | None, count: int, what: str, **more: object) -> tuple[list[int], dict]:
    status, payload = _gen(run, dl, lines, **more)
    if status != 200:
        raise _Fail(f"{what}应 200，实际 {_brief(status, payload)}")
    ids = payload.get("ids") or [payload.get("id")]
    if len(ids) != count:
        raise _Fail(f"{what}应生成 {count} 张出库单，实际 {ids}")
    return ids, payload


def _set(run: _Run, query: str, what: str) -> None:
    if run.cell(query) != "1":
        raise _Fail(what + "应改 1 行")


def _with_option(env: Env, spec: CaseSpec, name: str, body: Body) -> tuple[str, str]:
    """body 里可以改库存选项 name；单据清理完再还原原值。"""
    old = fu.row(env, spec, option_sql(name))
    if len(old) != 2:
        return "N/A", f"账套没有库存选项 {name}"

    def restore() -> str:
        return "" if fu.rowcount(env, spec, acc_opt_set_sql("ST", name, old[1])) == 1 else f"选项 {name} 没有还原"

    return fu.with_restore(lambda: _guard(env, spec, body), ((f"还原 ST.{name}", restore),))


def _flip(run: _Run, name: str, on: bool) -> None:
    _set(run, acc_opt_set_sql("ST", name, "True" if on else "False"), f"选项 {name}")


def _chain(run: _Run, parts: list[str], qtys: tuple[int, ...], whs: tuple[str, ...]) -> tuple[int, list[int]]:
    so, ids = _order_n(run, parts, qtys)
    dl, lines = _dispatch_n(run, so, ids, qtys, whs)
    return dl, [int(line) for line in lines]


# ---- 出库仓库 ----


def _stocks(run: _Run, whs: tuple[str, str], inv: str) -> list[tuple[Decimal, Decimal]]:
    found = []
    for wh in whs:
        now, pending = run.cell(stock_state_sql(wh, inv)).split("|")
        found.append((_dec(now), _dec(pending)))
    return found


def _wh_off(run: _Run, dl: int, line: int, whs: tuple[str, str]) -> None:
    _flip(run, _OPT_WH, False)
    _refused(run, dl, [{"source_line_id": line, "quantity": 1, "cwhcode": whs[1]}], _CONFLICT, _OPT_WH)
    same = [{"source_line_id": line, "quantity": 1, "cwhcode": whs[0].lower()}]
    status, payload = _gen(run, dl, same, dry_run=True)
    if status != 200:
        raise _Fail(f"选项关闭时写发货行自己的仓库应 200，实际 {_brief(status, payload)}")


def _wh_frozen(run: _Run, dl: int, line: int, wh: str) -> None:
    with _flag_on(run, frozen_sql(wh), partial(freeze_sql, wh), "仓库冻结标记"):
        moved = [{"source_line_id": line, "quantity": 1, "cwhcode": wh}]
        _refused(run, dl, moved, _CONFLICT, "目标仓库已冻结", dry_run=True)


def _wh_on(run: _Run, dl: int, line: int, whs: tuple[str, str]) -> list[int]:
    _flip(run, _OPT_WH, True)
    bad = _refused(run, dl, [{"source_line_id": line, "quantity": 1, "cwhcode": _NO_WH}], _BAD, "仓库不存在")
    if bad.get("field") != "lines.0.cwhcode":
        raise _Fail(f"仓库不存在的 field 应为 lines.0.cwhcode，实际 {bad.get('field')}")
    _wh_frozen(run, dl, line, whs[1])
    split = [{"source_line_id": line, "quantity": 1}, {"source_line_id": line, "quantity": 1, "cwhcode": whs[1]}]
    _refused(run, dl, split, _CONFLICT, "不能指定单号", head={"ccode": "E2E0000001"})
    docs = _made(run, dl, split, 2, "同一发货行分到两个仓库")[0]
    rows = sorted(run.cell(doc_rows_sql(str(doc))).lower() for doc in docs)
    want = sorted(f"{line}|1.0000|{wh.lower()}|0" for wh in whs)
    if rows != want:
        raise _Fail(f"两张出库单应为 {want}，实际 {rows}")
    return docs


def _shift(base: list[tuple[Decimal, Decimal]], moves: tuple[tuple[int, int], ...]) -> list[tuple[Decimal, Decimal]]:
    return [(now + a, pending + b) for (now, pending), (a, b) in zip(base, moves)]


def _expect_stock(run: _Run, whs: tuple[str, str], inv: str, want: list[tuple[Decimal, Decimal]], what: str) -> None:
    got = _stocks(run, whs, inv)
    if got != want:
        raise _Fail(f"{what}：两个仓库的（现存量、待出库）应为 {want}，实际 {got}"[:240])


def _warehouse_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(multi_pick_sql(), 7)
    if parts is None:
        return "N/A", "账套挑不到在两个不管货位的仓库里都有可用量的可销售简单存货"
    inv, whs = safe_lot(parts[4]), (safe_lot(parts[5]), safe_lot(parts[6]))
    dl, lines = _chain(run, parts, (2,), whs[:1])
    base = _stocks(run, whs, inv)
    _wh_off(run, dl, lines[0], whs)
    docs = _wh_on(run, dl, lines[0], whs)
    moved = _shift(base, ((0, -1), (0, 1)))
    _expect_stock(run, whs, inv, moved, "生成后")
    if _out_qty(run, dl) != [Decimal(2)]:
        raise _Fail("发货行累计出库应为 2")
    other = next(doc for doc in docs if f"|{whs[1].lower()}|" in run.cell(doc_rows_sql(str(doc))).lower())
    run.ok(_VERIFY, {"type": "sale_out", "id": other, "action": "verify"}, "审核仓库 2 的出库单")
    run.unverify("sale_out", other)
    _expect_stock(run, whs, inv, _shift(base, ((0, -1), (-1, 0))), "审核后")
    run.settle(1)
    _expect_stock(run, whs, inv, moved, "弃审后")
    run.settle(2)
    _expect_stock(run, whs, inv, base, "删除后")
    if _out_qty(run, dl) != [Decimal(0)]:
        raise _Fail("删除后累计出库应为 0")
    return "PASS", f"发货单 {dl}（{whs[0]} 2 个）：选项关闭 409；打开后分到 {whs[0]}、{whs[1]} 各 1 个，两张出库单，审核、弃审、删除都对上"


# ---- 其他行缺货 ----


def _short_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(short_pick_sql(), 7)
    if parts is None:
        return "N/A", "账套挑不到一个仓库有货、另一个仓库没有货的可销售简单存货"
    dl, lines = _chain(run, parts, (1, 1), (safe_lot(parts[5]), safe_lot(parts[6])))
    _flip(run, _OPT_CHECK, False)
    status, whole = _gen(run, dl, None)
    if status != 409 or whole.get("code") not in ("stock_shortage", "u8_rejected"):
        raise _Fail(f"第 2 行缺货时整单生成应 409，实际 {_brief(status, whole)}")
    docs = _made(run, dl, [{"source_line_id": lines[0], "quantity": 1}], 1, "只出有货的第 1 行")[0]
    if _out_qty(run, dl) != [Decimal(1), Decimal(0)]:
        raise _Fail("累计出库应为 1 / 0")
    return "PASS", f"发货单 {dl}：第 2 行没有现存量，整单 409「{str(whole.get('message'))[:60]}」，只出第 1 行得到出库单 {docs[0]}"


# ---- 与 U8 整单生成逐列比对 ----

# 两次生成必然不同的列：主键、单号、条码、时间戳、制单时间；corufts 是 U8 自己的乐观锁列，可以不写；
# cchecksignflag 是 U8 写的校验值，同一发货单两次整单生成也不同。
_FREE_COLS = frozenset(
    ("id", "autoid", "ccode", "csysbarcode", "cbsysbarcode", "ufts", "corufts", "dnmaketime", "rowufts", "cchecksignflag")
)


def _docs_of(run: _Run, dl: int, lines: Lines | None, what: str) -> list[dict]:
    payload = _made(run, dl, lines, 1, what, dry_run=True)[1]
    docs = [doc for doc in payload.get("docs") or [] if doc.get("type") == "sale_out"]
    if not docs or any(not doc.get("head") or not doc.get("lines") for doc in docs):
        raise _Fail(what + "：预演没有返回销售出库单的表头和表体")
    return sorted(docs, key=lambda doc: str(doc["head"].get("cwhcode")))


def _row_diff(mine: dict, theirs: dict) -> list[str]:
    names = sorted((set(mine) | set(theirs)) - _FREE_COLS)
    return [f"{name}：整单 {theirs.get(name)!r}，按行 {mine.get(name)!r}" for name in names if mine.get(name) != theirs.get(name)]


def doc_diff(mine: list[dict], theirs: list[dict]) -> list[str]:
    """两份预演的出库单（按仓库排好）逐列比较，返回不同的列。"""
    if [len(doc["lines"]) for doc in mine] != [len(doc["lines"]) for doc in theirs]:
        return ["张数或行数不同"]
    found: list[str] = []
    for own, whole in zip(mine, theirs):
        found += _row_diff(own["head"], whole["head"])
        rows = [sorted(doc["lines"], key=lambda row: str(row.get("idlsid"))) for doc in (own, whole)]
        for one, two in zip(*rows):
            found += _row_diff(one, two)
    return found


def _oracle_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(plain_pick_sql(), 6)
    if parts is None:
        return "N/A", "账套挑不到不管货位仓库里可用量 >= 4 的可销售简单存货"
    wh = safe_lot(parts[5])
    dl, lines = _chain(run, parts, (2, 1), (wh, wh))
    whole = _docs_of(run, dl, None, "整单预演")
    asked = [{"source_line_id": line, "quantity": qty} for line, qty in zip(lines, (2, 1))]
    diff = doc_diff(_docs_of(run, dl, asked, "按行预演"), whole)
    if diff:
        raise _Fail(f"按行新增与 U8 整单生成有 {len(diff)} 列不同：" + "；".join(diff))
    count = len(set(whole[0]["head"]) - _FREE_COLS), len(set(whole[0]["lines"][0]) - _FREE_COLS)
    return "PASS", f"发货单 {dl}（2 行）：按行新增与 U8 整单生成的出库单逐列相同（表头 {count[0]} 列、表体 {count[1]} 列）"


# ---- 超发 ----


def _over_steps(run: _Run, inv: str, dl: int, line: int) -> tuple[str, str]:
    three = [{"source_line_id": line, "quantity": 3}]
    _set(run, excess_set_sql(inv, "0.5"), "出库超额上限")
    _flip(run, _OPT_OVER, False)
    _refused(run, dl, three, _CONFLICT, _OVER, **_ALLOW)
    _flip(run, _OPT_OVER, True)
    _refused(run, dl, three, _CONFLICT, _OVER)
    _refused(run, dl, three, _CONFLICT, _OVER, allow_over_dispatch=False)
    docs = _made(run, dl, three, 1, "按超额上限出 3 个", **_ALLOW)[0]
    if _out_qty(run, dl) != [Decimal(3)]:
        raise _Fail("累计出库应为 3")
    _refused(run, dl, [{"source_line_id": line, "quantity": 1}], _CONFLICT, _OVER, **_ALLOW)
    run.settle(1)
    _set(run, excess_set_sql(inv, ""), "出库超额上限")
    _refused(run, dl, three, _CONFLICT, _OVER, **_ALLOW)
    return "PASS", (
        f"发货 2 个出 3 个：缺省 409；allow_over_dispatch 时选项关闭或没有超额上限 409，上限 0.5 时 200（出库单 {docs[0]}），再出 1 个 409"
    )


def _over_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(plain_pick_sql(), 6)
    if parts is None:
        return "N/A", "账套挑不到不管货位仓库里可用量 >= 4 的可销售简单存货"
    inv = safe_lot(parts[4])
    dl, lines = _chain(run, parts, (2,), (safe_lot(parts[5]),))
    old = run.pick(excess_sql(inv), 2)
    if old is None:
        raise _Fail("读不到存货的出库超额上限")
    try:
        return _over_steps(run, inv, dl, lines[0])
    finally:
        _set(run, excess_set_sql(inv, old[1]), "还原出库超额上限")


# ---- 两张出库单的幂等登记 ----


def _status_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(multi_pick_sql(), 7)
    if parts is None:
        return "N/A", "账套挑不到在两个不管货位的仓库里都有可用量的可销售简单存货"
    dl, lines = _chain(run, parts, (1, 1), (safe_lot(parts[5]), safe_lot(parts[6])))
    key, asked = new_key(), [{"source_line_id": line, "quantity": 1} for line in lines]
    docs = _made(run, dl, asked, 2, "两个仓库各出一行", idempotency_key=key)[0]
    first = min(docs)
    want = {"state": "executed", "doc_id": str(first), "doc_code": run.cell(doc_code_sql(str(first))).strip()}
    problem, found = status_of(run.env, key, _GEN)
    got = {name: str(found.get(name)) for name in want}
    if problem or got != want:
        raise _Fail(problem or f"idempotency/status 应为 {want}，实际 {got}")
    return "PASS", f"发货单 {dl}：两张出库单 {docs}，按键查到 {got['doc_id']} / {got['doc_code']}"


# ---- 需要发货检验 ----


def _qa_body(run: _Run) -> tuple[str, str]:
    parts = run.pick(plain_pick_sql(), 6)
    if parts is None:
        return "N/A", "账套挑不到不管货位仓库里可用量 >= 4 的可销售简单存货"
    dl, lines = _chain(run, parts, (1,), (safe_lot(parts[5]),))
    asked = [{"source_line_id": lines[0], "quantity": 1}]
    _set(run, qa_flag_sql(str(dl), str(lines[0]), True), "发货检验标记")
    try:
        _refused(run, dl, asked, _CONFLICT, "需要发货检验")
    finally:
        _set(run, qa_flag_sql(str(dl), str(lines[0]), False), "还原发货检验标记")
    docs = _made(run, dl, asked, 1, "去掉标记后按行生单")[0]
    return "PASS", f"发货单 {dl}：需要发货检验的行 409，去掉标记后得到出库单 {docs[0]}"


# ---- 接线 ----


def sale_out_lines_warehouse(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _with_option(env, spec, _OPT_WH, _warehouse_body)


def sale_out_lines_short_other(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _with_option(env, spec, _OPT_CHECK, _short_body)


def sale_out_lines_oracle(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _oracle_body)


def sale_out_over_dispatch(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _with_option(env, spec, _OPT_OVER, _over_body)


def sale_out_lines_status(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _status_body)


def sale_out_lines_qa(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _qa_body)


SALE_OUT_LINES_OPS = {
    "sale_out_lines_warehouse": sale_out_lines_warehouse,
    "sale_out_lines_short_other": sale_out_lines_short_other,
    "sale_out_lines_oracle": sale_out_lines_oracle,
    "sale_out_over_dispatch": sale_out_over_dispatch,
    "sale_out_lines_status": sale_out_lines_status,
    "sale_out_lines_qa": sale_out_lines_qa,
}


def _case(name: str, title: str, exclusive: bool) -> CaseSpec:
    step = Step("custom", sql_name=name.replace("-", "_"), id_from="none")
    return CaseSpec(name, title, (), (step,), True, exclusive=exclusive, tags=_SALE_TAGS, routes=_SALE_ROUTES)


def sale_out_lines_cases() -> list[CaseSpec]:
    return [
        _case("sale-out-lines-warehouse",
              "销售出库按行指定仓库：选项 bCanModifySaleoutWh 关闭 409；打开后冻结仓库 409，同一发货行分到两个仓库，审核、弃审、删除后回到原值", True),
        _case("sale-out-lines-short-other",
              "销售出库按行生单不受其他行缺货影响：整单 409，只出有货的行 200", True),
        _case("sale-out-lines-oracle",
              "销售出库按行新增与 U8 整单生成的出库单逐列相同（两次预演比对）", False),
        _case("sale-out-over-dispatch",
              "销售出库超发：缺省 409；allow_over_dispatch 时跟随选项 bOverDispOut 和存货的出库超额上限", True),
        _case("sale-out-lines-status",
              "销售出库按行一次生成两张：按幂等键查到主键最小的一张和它自己的单号", False),
        _case("sale-out-lines-qa",
              "销售出库按行生单：需要发货检验的发货行 409", False),
    ]
