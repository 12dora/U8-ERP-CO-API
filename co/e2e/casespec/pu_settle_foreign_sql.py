"""采购手工结算外币用例（pu_settle_foreign）的 SQL：结算前后相关行的逐列快照，外币币种挑选，入库行记账标记。

快照每列一行 ROW:表|序号|列|值（空值列不出行）；id 只接受正整数（safe_id）。记账标记只在测试账套上写，用例里写回空。
"""

from __future__ import annotations

from co.e2e.casespec.stock_misc_sql import safe_id

# 表标记、表名、排序列。
_TABLES = (
    ("sv", "dbo.PurSettleVouch", "s.PSVID"),
    ("svs", "dbo.PurSettleVouchs", "ISNULL(s.iRdsID, 0), ISNULL(s.iBsID, 0), s.iSVQuantity, s.ID"),
    ("rd", "dbo.rdrecords01", "s.AutoID"),
    ("rdh", "dbo.RdRecord01", "s.ID"),
    ("bs", "dbo.PurBillVouchs", "s.ID"),
    ("bh", "dbo.PurBillVouch", "s.PBVID"),
    ("inv", "dbo.Inventory", "s.cInvCode"),
    ("bak", "dbo.ST_RdRecords_bak", "s.autoid"),
)


def _where(tag: str, ids: dict, psvids: list[int]) -> str:
    pin, rd, pbv, bs = (safe_id(str(ids[key])) for key in ("pin", "rd", "pbv", "bs"))
    settles = ", ".join(safe_id(str(one)) for one in psvids)
    settled = f"PSVID IN ({settles})" if psvids else "1 = 0"
    return {
        "sv": settled, "svs": settled, "rd": f"AutoID = {rd}", "rdh": f"ID = {pin}", "bs": f"ID = {bs}",
        "bh": f"PBVID = {pbv}", "bak": f"autoid = {rd}",
        "inv": f"cInvCode = (SELECT r.cInvCode FROM dbo.rdrecords01 AS r WHERE r.AutoID = {rd})",
    }[tag]


def snapshot_sql(ids: dict, psvids: list[int]) -> str:
    """ids：pin（入库单）、rd（入库行）、pbv（发票）、bs（发票行）。"""
    parts = [
        f"SELECT N'ROW:{tag}|' + CONVERT(nvarchar(10), rn) + N'|' + n.value('local-name(.)', 'nvarchar(128)') + N'|'"
        " + LEFT(REPLACE(REPLACE(n.value('.', 'nvarchar(max)'), CHAR(13), N' '), CHAR(10), N' '), 100) AS v\n"
        f"FROM (SELECT ROW_NUMBER() OVER (ORDER BY {order}) AS rn, (SELECT s.* FOR XML PATH(''), TYPE) AS x\n"
        f"      FROM (SELECT * FROM {table} WHERE {_where(tag, ids, psvids)}) AS s) AS t\n"
        "CROSS APPLY x.nodes('*') AS c(n)"
        for tag, table, order in _TABLES
    ]
    return "SET NOCOUNT ON; SET QUOTED_IDENTIFIER ON;\n" + "\nUNION ALL\n".join(parts) + ";\n"


def booked_sql(line: int, booked: bool) -> str:
    """把入库行标成已记账（cbAccounter）或清掉；只用于造测试数据。"""
    value = "N'e2e'" if booked else "NULL"
    return (
        f"SET NOCOUNT ON;\nUPDATE dbo.rdrecords01 SET cbAccounter = {value} WHERE AutoID = {safe_id(str(line))};\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )


def price_digits_sql() -> str:
    """账套的存货单价小数位（AA iStrsPriDecDgt，cValue 空时取 cDefault），没有时为空。"""
    return (
        "SET NOCOUNT ON;\nSELECT N'ROW:' + ISNULL((SELECT TOP 1 LTRIM(RTRIM(ISNULL(NULLIF(LTRIM(RTRIM(cValue)), N''),"
        " ISNULL(cDefault, N'')))) FROM dbo.AccInformation WHERE cSysID = N'AA' AND cName = N'iStrsPriDecDgt'), N'') AS v;\n"
    )


def divide_sql(ids: dict, currency: str, rates: tuple[float, float], multiply: bool) -> str:
    """币种改成乘法 / 除法折算，入库单、发票的汇率写成 rates（入库、发票）；只用于造测试数据。"""
    if not currency.isalnum():
        raise ValueError("币种名称不合法")
    pin, pbv = safe_id(str(ids["pin"])), safe_id(str(ids["pbv"]))
    rd_rate, bill_rate = (float(one) for one in rates)
    return (
        f"SET NOCOUNT ON;\nUPDATE dbo.foreigncurrency SET bcal = {int(multiply)} WHERE cexch_name = N'{currency}';\n"
        f"UPDATE dbo.RdRecord01 SET iExchRate = {rd_rate!r} WHERE ID = {pin};\n"
        f"UPDATE dbo.PurBillVouch SET cExchRate = {bill_rate!r} WHERE PBVID = {pbv};\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )


def pu_settle_foreign_samples() -> list[tuple[str, str]]:
    ids = {"pin": 100, "rd": 101, "pbv": 102, "bs": 103}
    return [
        ("pu-settle-foreign-snapshot", snapshot_sql(ids, [104])),
        ("pu-settle-foreign-booked", booked_sql(101, True)),
        ("pu-settle-foreign-price-digits", price_digits_sql()),
        ("pu-settle-foreign-divide", divide_sql(ids, "USD", (0.125, 0.16), False)),
    ]
