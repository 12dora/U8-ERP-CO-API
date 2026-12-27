"""发货单参照多张销售订单用例（dispatch_multi_order）的挑单与回读 SQL。

除 cash_sql、changer_sql、shipped_between_sql、unship_sql 改用例自建的订单外只读。都返回一行 ROW:a|b|…，读不到返回空。id 只接受正整数（safe_id）、编码只接受 safe_lot，再拼进 SQL。
挑存货、仓库沿用 dispatch_add_sql.pick_sql，订单行累计发货沿用 fh_sql。
"""

from __future__ import annotations

from co.e2e.casespec.stock_misc_sql import safe_id
from co.e2e.casespec.stock_plus_sql import _sale_inv, safe_lot

# 别的会话持锁的秒数：要长过桥登录和核对来源的时间，短过桥的 SQL 超时（30 秒）。
HOLD_SECONDS = 15


def _one(expr: str, frm: str) -> str:
    return "SET NOCOUNT ON;\nSELECT N'ROW:' + " + expr + " AS v\n" + frm + ";\n"


def _own(col: str, want: str) -> str:
    return f"CASE WHEN {col} = {want} THEN N'same' ELSE N'other' END"


def head_sql(dl: int, order: int) -> str:
    """发货单表头的订单号、业务员、部门是否都是给出的那张订单的：same / other。"""
    same = "h.cSOCode = m.cSOCode AND ISNULL(h.cPersonCode, N'') = ISNULL(m.cPersonCode, N'') AND ISNULL(h.cDepCode, N'') = ISNULL(m.cDepCode, N'')"
    frm = f"FROM dbo.DispatchList AS h JOIN dbo.SO_SOMain AS m ON m.ID = {safe_id(str(order))} WHERE h.DLID = {safe_id(str(dl))}"
    return _one(f"CASE WHEN {same} THEN N'same' ELSE N'other' END", frm)


def row_sql(dl: int, so_line: str) -> str:
    """发货单里参照该订单行的行：数量|订单号|来源单号|订单行号（后三项 same 是自己的订单）；多于一行时有多行。"""
    expr = (
        "CONVERT(varchar(40), CONVERT(decimal(18,4), x.iQuantity)) + N'|' + " + _own("x.cSoCode", "m.cSOCode")
        + " + N'|' + " + _own("x.cordercode", "m.cSOCode") + " + N'|' + " + _own("x.iorderrowno", "d.iRowNo")
    )
    frm = (
        "FROM dbo.DispatchLists AS x JOIN dbo.SO_SODetails AS d ON d.iSOsID = x.iSOsID JOIN dbo.SO_SOMain AS m ON m.ID = d.ID"
        f" WHERE x.DLID = {safe_id(str(dl))} AND x.iSOsID = {safe_id(so_line)}"
    )
    return _one(expr, frm)


def out_row_sql(out: int, so_line: str) -> str:
    """销售出库单里该订单行的行：数量|订单行主键 iorderdid|订单号 iordercode|发货行 iDLsID 指向的订单行（后三项 same / other）。"""
    expr = (
        "CONVERT(varchar(40), CONVERT(decimal(18,4), r.iQuantity)) + N'|' + " + _own("r.iorderdid", "d.iSOsID")
        + " + N'|' + " + _own("r.iordercode", "m.cSOCode") + " + N'|' + " + _own("x.iSOsID", "d.iSOsID")
    )
    frm = (
        "FROM dbo.rdrecords32 AS r JOIN dbo.DispatchLists AS x ON x.iDLsID = r.iDLsID"
        f" JOIN dbo.SO_SODetails AS d ON d.iSOsID = {safe_id(so_line)} JOIN dbo.SO_SOMain AS m ON m.ID = d.ID"
        f" WHERE r.ID = {safe_id(str(out))} AND x.iSOsID = d.iSOsID"
    )
    return _one(expr, frm)


def line_id_sql(dl: int, so_line: str) -> str:
    """发货单里参照该订单行的行主键 iDLsID。"""
    return _one(
        "CONVERT(varchar(20), x.iDLsID)",
        f"FROM dbo.DispatchLists AS x WHERE x.DLID = {safe_id(str(dl))} AND x.iSOsID = {safe_id(so_line)}",
    )


def used_sql(lines: list[str]) -> str:
    """参照这些订单行的发货单行数。"""
    ids = ", ".join(str(safe_id(line)) for line in lines)
    return _one("CONVERT(varchar(20), COUNT(*))", f"FROM dbo.DispatchLists AS x WHERE x.iSOsID IN ({ids})")


def other_order_sql(cus: str, dep: str, person: str) -> str:
    """最近一张已审核本位币订单里，客户、部门、业务员都与给出的不同的一组：客户|部门|业务员。"""
    home = "(SELECT TOP (1) f.cexch_name FROM dbo.foreigncurrency AS f WHERE f.iotherused = -1)"
    expr = "LTRIM(RTRIM(m.cCusCode)) + N'|' + LTRIM(RTRIM(m.cDepCode)) + N'|' + LTRIM(RTRIM(m.cPersonCode))"
    frm = (
        "FROM dbo.SO_SOMain AS m JOIN dbo.Customer AS c ON c.cCusCode = m.cCusCode AND c.dEndDate IS NULL"
        f"\nWHERE m.dverifydate IS NOT NULL AND m.cexch_name = {home}"
        f" AND m.cCusCode <> N'{safe_lot(cus)}' AND m.cDepCode <> N'{safe_lot(dep)}' AND m.cPersonCode <> N'{safe_lot(person)}'"
        " AND m.cCusCode NOT LIKE N'%[^0-9A-Za-z._-]%' AND m.cDepCode NOT LIKE N'%[^0-9A-Za-z._-]%'"
        " AND m.cPersonCode NOT LIKE N'%[^0-9A-Za-z._-]%'\nORDER BY m.ID DESC"
    )
    return _one("x.v", f"FROM (SELECT TOP (1) {expr} AS v {frm}) AS x")


def other_person_sql(dep: str, person: str) -> str:
    """最近已审核订单里另一个在用的业务员，同部门的优先。"""
    frm = (
        "FROM dbo.SO_SOMain AS m JOIN dbo.Person AS p ON p.cPersonCode = m.cPersonCode"
        f"\nWHERE m.dverifydate IS NOT NULL AND m.cPersonCode <> N'{safe_lot(person)}' AND p.dPInValidDate IS NULL"
        " AND m.cPersonCode NOT LIKE N'%[^0-9A-Za-z._-]%'"
        f"\nORDER BY CASE WHEN m.cDepCode = N'{safe_lot(dep)}' THEN 0 ELSE 1 END, m.ID DESC"
    )
    return _one("x.v", f"FROM (SELECT TOP (1) LTRIM(RTRIM(m.cPersonCode)) AS v {frm}) AS x")


def other_inv_sql(wh: str, inv: str) -> str:
    """另一个可销售简单存货，同一仓库里有结存记录的优先（只建订单、不发货，不要求有货）。"""
    frm = (
        "FROM dbo.Warehouse AS w CROSS JOIN dbo.Inventory AS i"
        f"\nWHERE w.cWhCode = N'{safe_lot(wh)}' AND i.cInvCode <> N'{safe_lot(inv)}' AND i.dEDate IS NULL AND {_sale_inv(0)}"
        "\nORDER BY CASE WHEN EXISTS (SELECT 1 FROM dbo.CurrentStock AS e WHERE e.cWhCode = w.cWhCode AND e.cInvCode = i.cInvCode)"
        " THEN 0 ELSE 1 END, i.cInvCode"
    )
    return _one("x.v", f"FROM (SELECT TOP (1) LTRIM(RTRIM(i.cInvCode)) AS v {frm}) AS x")


def own_marks_sql(dl: int, order: int) -> str:
    """发货单表头的变更人为空|系统条码不是来源订单的（1 / 0）。"""
    expr = (
        "CASE WHEN ISNULL(h.cChanger, N'') = N'' THEN N'1' ELSE N'0' END + N'|'"
        " + CASE WHEN ISNULL(h.cSysBarCode, N'') = N'' OR h.cSysBarCode <> ISNULL(m.cSysBarCode, N'') THEN N'1' ELSE N'0' END"
    )
    frm = f"FROM dbo.DispatchList AS h JOIN dbo.SO_SOMain AS m ON m.ID = {safe_id(str(order))} WHERE h.DLID = {safe_id(str(dl))}"
    return _one(expr, frm)


def _write(update: str) -> str:
    return f"SET NOCOUNT ON;\n{update};\nSELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"


def cash_sql(order: int, value: int) -> str:
    """改用例自建订单的现款结算标志。"""
    if type(value) is not int or value not in (0, 1):
        raise ValueError("标志不能拼进 SQL")
    return _write(f"UPDATE dbo.SO_SOMain SET bcashsale = {value} WHERE ID = {safe_id(str(order))}")


def changer_sql(order: int) -> str:
    """给用例自建订单写上变更人（取制单人），看它是否被带进发货单。"""
    return _write(f"UPDATE dbo.SO_SOMain SET cChanger = cMaker WHERE ID = {safe_id(str(order))}")


def shipped_between_sql(so_line: str) -> str:
    """模拟别的会话在保存之前把这一行发完：先持行更新锁（普通读取不受影响），HOLD_SECONDS 秒后改累计发货并提交。"""
    line = safe_id(so_line)
    return (
        "SET NOCOUNT ON;\nSET XACT_ABORT ON;\nDECLARE @n int;\nBEGIN TRANSACTION;\n"
        f"SELECT @n = COUNT(*) FROM dbo.SO_SODetails WITH (UPDLOCK, HOLDLOCK) WHERE iSOsID = {line};\n"
        f"WAITFOR DELAY '00:00:{HOLD_SECONDS:02d}';\n"
        f"UPDATE dbo.SO_SODetails SET iFHQuantity = iQuantity WHERE iSOsID = {line};\n"
        "SET @n = @@ROWCOUNT;\nCOMMIT TRANSACTION;\nSELECT N'ROW:' + CONVERT(varchar(12), @n) AS v;\n"
    )


def unship_sql(so_line: str) -> str:
    """撤回 shipped_between_sql 的改动。"""
    return _write(f"UPDATE dbo.SO_SODetails SET iFHQuantity = 0 WHERE iSOsID = {safe_id(so_line)}")


def dispatch_multi_samples() -> list[tuple[str, str]]:
    return [
        ("dmo-head", head_sql(100, 200)),
        ("dmo-row", row_sql(100, "201")),
        ("dmo-out-row", out_row_sql(100, "201")),
        ("dmo-line-id", line_id_sql(100, "201")),
        ("dmo-used", used_sql(["201", "202"])),
        ("dmo-other", other_order_sql("C900001", "D901", "P900001")),
        ("dmo-person", other_person_sql("D901", "P900001")),
        ("dmo-inv", other_inv_sql("W01", "I900001")),
        ("dmo-marks", own_marks_sql(100, 200)),
        ("dmo-cash", cash_sql(200, 1)),
        ("dmo-changer", changer_sql(200)),
        ("dmo-between", shipped_between_sql("201")),
        ("dmo-unship", unship_sql("201")),
    ]
