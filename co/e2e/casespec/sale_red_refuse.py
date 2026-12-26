"""红字销售出库整张生成时，有剩余而 U8 不参照的行使整张请求失败。

sale-red-out-refuse-row：自建两行发货单 → 整张出库 → 两行各退 1 个并审核退货单 → 按行生成第 1 行的红字出库 →
  把第 2 个退货行标成结算完毕（bSettleAll=1）→ 整张生成预演和正式都 409、出库单和累计出库不变 → 去掉标记后整张生成
  只出第 2 行。单据自建自删（stock_plus._guard），结束前按原值写回标记。
"""

from __future__ import annotations

from decimal import Decimal
from functools import partial

from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sale_out_lines import _CONFLICT, _chain, _made, _refused
from co.e2e.casespec.sale_out_lines_sql import plain_pick_sql
from co.e2e.casespec.sale_out_trim import _flag_on, _out_qty, _track
from co.e2e.casespec.sale_out_trim_sql import disp_lines_sql
from co.e2e.casespec.sale_red_out_sql import ro_settle_sql, ro_settled_sql
from co.e2e.casespec.stock_plus import _SALE_ROUTES, _SALE_TAGS, _Fail, _guard, _NotApplicable, _Run
from co.e2e.casespec.stock_plus_sql import safe_lot

_GEN = "/v1/vouchers/generate"
_VERIFY = "/v1/vouchers/verify"
_SETTLED = "该行已结算完毕"
_FROM_RETURN = {"source_type": "sale_return"}


def _returned(run: _Run) -> tuple[int, list[str]]:
    """两行发货、整张出库、两行各退 1 个并审核；返回（退货单 id, 退货行 id）。"""
    parts = run.pick(plain_pick_sql(), 6)
    if parts is None:
        raise _NotApplicable("账套挑不到不管货位仓库里可用量 >= 4 的可销售简单存货")
    wh = safe_lot(parts[5])
    dl, lines = _chain(run, parts, (1, 1), (wh, wh))
    _made(run, dl, None, 1, "蓝字整张出库")
    back = [{"source_line_id": line, "quantity": 1} for line in lines]
    doc = run.made(_GEN, {"type": "sale_return", "id": dl, "lines": back}, "两行各退 1 个")
    run.drop("sale_return", doc)
    run.ok(_VERIFY, {"type": "sale_return", "id": doc, "action": "verify"}, "审核退货单")
    run.unverify("sale_return", doc)
    rows = [row.split("|")[0].strip() for row in run.cells(disp_lines_sql(str(doc)))]
    if len(rows) != 2:
        raise _Fail(f"退货单应有 2 行，实际 {rows}")
    return doc, rows


def _expect_out(run: _Run, doc: int, docs: int, qty: tuple[int, int], what: str) -> None:
    got = len(_track(run, doc, {extra["id"] for _route, extra, _what in run.undo if extra["type"] == "sale_out"}))
    out = _out_qty(run, doc)
    if got != docs or out != [Decimal(one) for one in qty]:
        raise _Fail(f"{what}：应有 {docs} 张出库单、累计出库 {qty}，实际 {got} 张、{out}"[:240])


def _refuse_body(run: _Run) -> tuple[str, str]:
    doc, rows = _returned(run)
    _made(run, doc, [{"source_line_id": int(rows[0]), "quantity": 1}], 1, "按行出第 1 行的红字", **_FROM_RETURN)
    _expect_out(run, doc, 1, (-1, 0), "按行生成后")
    with _flag_on(run, ro_settled_sql(str(doc), rows[1]), partial(ro_settle_sql, str(doc), rows[1]), "结算完毕标记"):
        _refused(run, doc, None, _CONFLICT, _SETTLED, dry_run=True, **_FROM_RETURN)
        _refused(run, doc, None, _CONFLICT, _SETTLED, **_FROM_RETURN)
        _expect_out(run, doc, 1, (-1, 0), "整张生成被拒绝后")
    _made(run, doc, None, 1, "去掉标记后整张生成", **_FROM_RETURN)
    _expect_out(run, doc, 2, (-1, -1), "整张生成后")
    return "PASS", f"退货单 {doc}：第 2 行结算完毕时整张生成 409 且不写入，去掉标记后只出第 2 行"


def sale_red_out_refuse_row(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _refuse_body)


SALE_RED_REFUSE_OPS = {"sale_red_out_refuse_row": sale_red_out_refuse_row}


def sale_red_refuse_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name="sale_red_out_refuse_row", id_from="none")
    title = "退货单整张生成红字销售出库：有剩余行已结算完毕时整张 409，去掉标记后生成"
    tags = _SALE_TAGS | {"new:sale_return", "w:sale_return"}
    return [CaseSpec("sale-red-out-refuse-row", title, (), (step,), True, tags=tags, routes=_SALE_ROUTES)]
