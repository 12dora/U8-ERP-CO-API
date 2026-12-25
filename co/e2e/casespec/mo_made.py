"""产成品入库用例的来源造数：挑不到两条能用的生产订单行时，照一条现有的订单行新建并审核两张。

made_orders：照 mod_id 那条订单行的存货、部门、类别、仓库新建两张各 10 个的生产订单并审核；每一步记清理动作（_Run.undo），
由用例的 _guard 倒序撤回。需不需要检验由 U8 按存货带出，与样板行相同。
"""

from __future__ import annotations

from datetime import date, timedelta

from co.e2e.casespec.srcless_sql import two_mo_lines_sql
from co.e2e.casespec.stock_misc_sql import safe_id
from co.e2e.casespec.stock_plus import _Run
from co.e2e.casespec.stock_plus_sql import safe_lot

_KIND = "production_order"


def order_like_sql(mod_id: str) -> str:
    """订单行的存货|部门|生产订单类别|仓库。"""
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + LTRIM(RTRIM(d.InvCode)) + N'|' + LTRIM(RTRIM(ISNULL(d.MDeptCode, N''))) + N'|'
  + ISNULL(LTRIM(RTRIM(t.MotypeCode)), N'') + N'|' + LTRIM(RTRIM(ISNULL(d.WhCode, N''))) AS v
FROM dbo.mom_orderdetail AS d LEFT JOIN dbo.mom_motype AS t ON t.MoTypeId = d.MoTypeId WHERE d.MoDId = {safe_id(mod_id)};
"""


def made_orders(run: _Run, mod_id: str) -> None:
    parts = run.pick(order_like_sql(mod_id), 4)
    if parts is None:
        return
    due = (date.fromisoformat(run.env.today) + timedelta(days=2)).isoformat()
    line: dict = {"qty": 10, "start_date": run.env.today, "due_date": due}
    line.update({name: safe_lot(value) for name, value in zip(("inv_code", "dept_code", "mo_type", "wh_code"), parts, strict=True) if value})
    for _ in range(2):
        body = {"type": _KIND, "head": {"remark": "CO桥回归"}, "lines": [dict(line)]}
        order = run.made("/v1/vouchers/create", body, "新建生产订单")
        run.drop(_KIND, order)
        run.ok("/v1/vouchers/verify", {"type": _KIND, "id": order, "action": "verify"}, "审核生产订单")
        run.unverify(_KIND, order)


def mo_made_samples() -> list[tuple[str, str]]:
    return [("mo-made-like", order_like_sql("100")), ("mo-two-lines", two_mo_lines_sql())]
