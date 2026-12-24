"""销售出库按行生单（蓝字、红字）参与组合写入（transactions）：生单 + 审核、弃审 + 删除各在一个事务里，以及后续步骤失败的整笔回滚。

compose-sale-out-lines：不管货位的仓库，自建订单、发货单（2 行：2、1）→ [按行只出第 1 行 1 个 → 审核] 一个事务 →
  核对出库单只有一行、审核人、发货行累计出库 1 / 0、现存量 −1 → [弃审 → 删除] 一个事务 → 全部回到生成前。
compose-sale-out-lines-bin：同上，货位仓库、发货单 1 行 2 个，出 1 个并指定货位；另核对货位记录 1 条、货位存量 −1。
compose-sale-out-lines-neg：[按行生单 → 审核 → compose/fail] 两轮（compose_chains_proof.prove_neg：触及的表逐表校验和一致），
  另核对出库单、累计出库、现存量、货位存量与生成前相同。优先用货位仓库，挑不到时用不管货位的仓库。
compose-sale-out-lines-red：红字按行。订单、发货单、销售出库单 2 个（审核）→ 未开票退 2 个的退货单（审核）→ [参照退货单按行只出 1 个 →
  审核] 一个事务 → 核对出库行 −1、审核人、退货行累计出库 −1、现存量 +1 → [弃审 → 删除] 一个事务 → 全部回到生成前。
挑不到数据记 N/A；自建单据按建的倒序清理（stock_plus._guard），清理失败记 FAIL。
"""

from __future__ import annotations

from decimal import Decimal
from typing import Any, NamedTuple

from co.e2e.casespec.assertutil import judge_verifier
from co.e2e.casespec.binned_sale_out_sql import pos_sum_sql, stock_sum_sql
from co.e2e.casespec.compose_chains_proof import assert_ok, brief, compose_call, prove_neg, step_id, undo_steps
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sale_out_trim import _dispatch_n, _order_n, _out_qty, _track
from co.e2e.casespec.sale_out_trim_sql import doc_rows_sql, dry_lines_pick_sql, out_docs_sql
from co.e2e.casespec.sql_shape import read_sql
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.casespec.stock_plus import _SALE_ROUTES, _SALE_TAGS, _dec, _dispatch, _Fail, _guard, _Run, _sale_order, _sale_out
from co.e2e.casespec.stock_plus_sql import bin_split_sql, disp_line_sql, safe_lot
from co.e2e.compose_registry import COMPOSE_ROUTE

_GEN = "/v1/vouchers/generate"
_VERIFY = "/v1/vouchers/verify"
_KIND = "sale_out"
_NO_PLAIN = "账套挑不到不管货位仓库里可用量 >= 3 的可销售简单存货"
_NO_BIN = "账套挑不到货位仓库里有结存的可销售存货"


class _Src(NamedTuple):
    """已审核的来源发货单（sign 为 -1 时是退货单），只出第 1 行 1 个；pos 为空表示仓库不管货位。"""

    dl: int
    line: str
    wh: str
    inv: str
    pos: str
    sign: int = 1


class _State(NamedTuple):
    docs: list[str]
    out_qty: list[Decimal]
    stock: Decimal
    pos_stock: Decimal


def _plain_src(run: _Run) -> _Src | None:
    parts = run.pick(dry_lines_pick_sql(), 6)
    if parts is None:
        return None
    wh = safe_lot(parts[5])
    so, ids = _order_n(run, parts, (2, 1))
    dl, lines = _dispatch_n(run, so, ids, (2, 1), (wh, wh))
    return _Src(dl, lines[0], wh, safe_lot(parts[4]), "")


def _bin_src(run: _Run) -> _Src | None:
    parts = run.pick(bin_split_sql(), 9)
    if parts is None:
        return None
    wh = safe_lot(parts[5])
    dl, line = _dispatch(run, _sale_order(run, parts, 2), wh, 2, "")
    return _Src(dl, line, wh, safe_lot(parts[4]), safe_lot(parts[6]))


def _red_src(run: _Run) -> _Src | None:
    """发货单 2 个全部出库并审核，再退 2 个（未开票）的退货单。"""
    parts = run.pick(dry_lines_pick_sql(), 6)
    if parts is None:
        return None
    wh = safe_lot(parts[5])
    dl, line = _dispatch(run, _sale_order(run, parts, 2), wh, 2, "")
    out = _sale_out(run, dl, line, [(2, "", "")])
    run.ok(_VERIFY, {"type": _KIND, "id": out, "action": "verify"}, "审核蓝字销售出库单")
    run.unverify(_KIND, out)
    body = {"type": "sale_return", "id": dl, "lines": [{"source_line_id": int(line), "quantity": 2}]}
    ret = run.made(_GEN, body, "参照发货单生成退货单")
    run.drop("sale_return", ret)
    run.ok(_VERIFY, {"type": "sale_return", "id": ret, "action": "verify"}, "审核退货单")
    run.unverify("sale_return", ret)
    return _Src(ret, run.cell(disp_line_sql(str(ret))), wh, safe_lot(parts[4]), "", -1)


def _state(run: _Run, src: _Src) -> _State:
    pos_stock = _dec(run.cell(pos_sum_sql(src.wh, src.pos, src.inv))) if src.pos else Decimal(0)
    docs = [text.strip() for text in run.cells(out_docs_sql(str(src.dl)))]
    return _State(docs, _out_qty(run, src.dl), _dec(run.cell(stock_sum_sql(src.wh, src.inv))), pos_stock)


def _steps(src: _Src) -> list[dict[str, Any]]:
    line: dict[str, Any] = {"source_line_id": int(src.line), "quantity": 1}
    if src.pos:
        line["cposition"] = src.pos
    body: dict[str, Any] = {"type": _KIND, "id": src.dl, "lines": [line]}
    if src.sign < 0:
        body["source_type"] = "sale_return"
    return [
        {"path": "vouchers/generate", "as": "rd", "body": body},
        {"path": "vouchers/verify", "body": {"type": _KIND, "action": "verify", "id": {"$ref": "rd.id"}}},
    ]


def _made_problem(run: _Run, src: _Src, out: int, before: _State) -> str:
    verdict, detail = judge_verifier(run.cell(read_sql("rd32", str(out))), "verified", run.env.operator_name)
    if verdict != "PASS":
        return f"出库单 {out} 审核状态不符：{detail}"
    rows = [row.strip().upper() for row in run.cells(doc_rows_sql(str(out)))]
    want_row = f"{src.line}|{src.sign}.0000|{src.wh}|{1 if src.pos else 0}".upper()
    if rows != [want_row]:
        return f"出库单应只有一行 {want_row}，实际 {rows}"
    want = _State(
        [str(out)], [before.out_qty[0] + src.sign, *before.out_qty[1:]], before.stock - src.sign,
        before.pos_stock - (src.sign if src.pos else 0),
    )
    now = _state(run, src)
    return "" if now == want else f"生单并审核后应为 {want}，实际 {now}"


def _generate(run: _Run, src: _Src) -> int:
    status, payload = compose_call(run.env, _steps(src))
    if status != 200:
        left = _track(run, src.dl, set())
        raise _Fail(f"组合生单并审核应 200，实际 {brief(status, payload)}；发货单上现有出库单 {left}")
    assert_ok(status, payload)
    out = step_id(payload, 0)
    run.drop(_KIND, out)
    run.unverify(_KIND, out)
    return out


def _positive(run: _Run, src: _Src | None, missing: str) -> tuple[str, str]:
    if src is None:
        return "N/A", missing
    before = _state(run, src)
    out = _generate(run, src)
    problem = _made_problem(run, src, out, before)
    if problem:
        raise _Fail(problem)
    status, payload = compose_call(run.env, undo_steps(_KIND, out))
    assert_ok(status, payload)
    # 组合里已弃审并删除，去掉对应的两个清理动作。
    del run.undo[-2:]
    after = _state(run, src)
    if after != before:
        raise _Fail(f"组合弃审并删除后应回到 {before}，实际 {after}")
    return "PASS", f"{'退货单' if src.sign < 0 else '发货单'} {src.dl} 按行出 {src.sign}：出库单 {out} 生单并审核、弃审并删除各在一个事务，删除后全部回退"


def _negative(run: _Run) -> tuple[str, str]:
    src = _bin_src(run) or _plain_src(run)
    if src is None:
        return "N/A", _NO_BIN + "；" + _NO_PLAIN
    before = _state(run, src)
    try:
        prove_neg(run.env, lambda query, label: run_guarded(run.env, query, f"{run.spec.name}-{label}"), _KIND, _steps(src))
    finally:
        # 回滚不彻底时把留下的出库单记进清理。
        _track(run, src.dl, set())
    after = _state(run, src)
    if after != before:
        raise _Fail(f"后续步骤失败回滚后应为 {before}，实际 {after}")
    where = f"货位 {src.pos}" if src.pos else "不管货位"
    return "PASS", f"发货单 {src.dl}（{where}）生单、审核后下一步失败：出库单、累计出库、现存量、货位存量与生成前相同"


def compose_sale_out_lines(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, lambda run: _positive(run, _plain_src(run), _NO_PLAIN))


def compose_sale_out_lines_bin(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, lambda run: _positive(run, _bin_src(run), _NO_BIN))


def compose_sale_out_lines_red(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, lambda run: _positive(run, _red_src(run), _NO_PLAIN))


def compose_sale_out_lines_neg(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _negative)


COMPOSE_SALE_OUT_OPS = {
    "compose_sale_out_lines": compose_sale_out_lines,
    "compose_sale_out_lines_bin": compose_sale_out_lines_bin,
    "compose_sale_out_lines_neg": compose_sale_out_lines_neg,
    "compose_sale_out_lines_red": compose_sale_out_lines_red,
}


def _case(name: str, title: str) -> CaseSpec:
    step = Step("custom", sql_name=name.replace("-", "_"), id_from="none")
    return CaseSpec(name, title, (), (step,), True, tags=_SALE_TAGS, routes=(COMPOSE_ROUTE, *_SALE_ROUTES))


def compose_sale_out_cases() -> list[CaseSpec]:
    return [
        _case("compose-sale-out-lines", "组合写入：销售出库按行生单 + 审核、弃审 + 删除各在一个事务"),
        _case("compose-sale-out-lines-bin", "组合写入：货位仓库销售出库按行生单（指定货位）+ 审核、弃审 + 删除各在一个事务"),
        _case("compose-sale-out-lines-neg", "组合写入：销售出库按行生单 + 审核后下一步失败，整笔回滚无残留"),
        _case("compose-sale-out-lines-red", "组合写入：红字销售出库参照退货单按行生单 + 审核、弃审 + 删除各在一个事务"),
    ]
