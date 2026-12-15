"""退货单（红字发货单）参照蓝字发货单生单的立账字段（sale-return-credit）。

红字发货单与蓝字发货单同一规则（SaleCredit），按来源发货单的收付款协议 AA_Agreement.iLZYJ 定，立账日从红字发货单自己的日期起算：
(a) 协议 iLZYJ=0（发货后N天）→ bCredit=1，立账日 = 退货日期 + iPLNum、账期 = dblZQNum、到期日 = 立账日 + 账期，不沿用来源发货单的日期；
(b) 协议 iLZYJ=1（开票后N天）→ bCredit=0，立账日、账期、到期日为空；
(c) 无协议 → bCredit=0，三列为空。
每类取账套里现成的已审核蓝字发货行（发货日期早于今天）退 1 个，退货日期用今天，回读表头后删除退货单。
发货后N天（a）、开票后（b）挑不到就 FAIL，不静默通过；无协议（c）挑不到在结果里写明「跳过」。
步骤 kind 为 "custom"，sql_name 为 sale_return_credit（RETURN_CREDIT_OPS 并入 ops_run）。
"""

from __future__ import annotations

from co.e2e.casespec.credit_check import Expect, blank, check_head, dated, record_branches
from co.e2e.casespec.dispatch_credit_sql import disp_credit_sql
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.return_credit_sql import pick_return_credit_sql
from co.e2e.casespec.stock_plus import _Fail, _Run, _guard

_GEN = "/v1/vouchers/generate"
_DELETE = "/v1/vouchers/delete"
_TAGS = frozenset(("new:sale_return", "new:dispatch", "w:sale_return", "chain:sale"))
_ROUTES = (_GEN, _DELETE)


def _exercise(run: _Run, kind: str, label: str) -> str | None:
    parts = run.pick(pick_return_credit_sql(kind, run.env.today), 5)
    if parts is None:
        return None
    dlid, line, plan, offset, days = parts
    if kind == "after_ship":
        want: Expect = dated(label, "1", plan, run.env.today, (offset, days))
    elif kind == "after_bill":
        want = blank(label, plan)
    else:
        want = blank(label)
    body = {"type": "sale_return", "id": int(dlid), "head": {"ddate": run.env.today, "invoiced": False},
            "lines": [{"source_line_id": int(line), "quantity": 1}]}
    doc = run.made(_GEN, body, f"{label}参照发货单生成退货单")
    run.drop("sale_return", doc)
    check_head(run, disp_credit_sql(str(doc)), doc, want, "退货单")
    return f"{label}(发货单 {dlid} → 退货单 {doc} bcredit={want.bcredit} 到期日={want.due or '空'})"


# (种类, 名称, 挑不到是否 FAIL)
_BRANCHES = (
    ("after_ship", "a 发货后N天", True),
    ("after_bill", "b 开票后", True),
    ("none", "c 无协议", False),
)


def _run_body(run: _Run) -> tuple[str, str]:
    notes: list[str] = []
    missing: list[str] = []
    for kind, name, required in _BRANCHES:
        done = _exercise(run, kind, name)
        if done is not None:
            notes.append(name + "：" + done)
        elif required:
            missing.append(name)
        else:
            notes.append(name + "：跳过（账套挑不到满足条件的发货行）")
    record_branches(run, notes)
    if missing:
        raise _Fail("账套挑不到可用的发货行，未覆盖：" + "、".join(missing) + "；已跑：" + "；".join(notes))
    return "PASS", "；".join(notes)


def sale_return_credit(env: Env, spec: CaseSpec, _step: Step) -> tuple[str, str]:
    return _guard(env, spec, _run_body)


RETURN_CREDIT_OPS = {"sale_return_credit": sale_return_credit}


def return_credit_cases() -> list[CaseSpec]:
    step = Step("custom", sql_name="sale_return_credit", id_from="none")
    title = (
        "退货单参照蓝字发货单生单立账字段：协议 iLZYJ=0（发货后N天）bcredit=1 并从退货日期起算立账日、到期日，"
        "开票后与无协议 bcredit=0 且三列为空"
    )
    return [CaseSpec("sale-return-credit", title, (), (step,), True, tags=_TAGS, routes=_ROUTES)]
