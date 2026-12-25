"""purchase-order-from-requisition-price 的 SQL：采购取价两个选项的读、临时改写，和订单行单价回读。"""

from __future__ import annotations

from co.e2e.casespec.flip_util import nliteral

_OPTIONS = ("bCopyCGQGDToCGDDReGetCost", "cOtherCostEditMode")


def _where(name: str) -> str:
    if name not in _OPTIONS:
        raise ValueError("不是取价选项")
    return f"cSysID = N'PU' AND cName = N'{name}'"


def option_sql(name: str) -> str:
    """选项现值（NULL 时无结果行内容，按不处理）。"""
    return f"SELECT N'ROW:' + cValue FROM dbo.AccInformation WHERE {_where(name)} AND cValue IS NOT NULL"


def option_set_sql(name: str, value: str) -> str:
    """把选项写成 value；一行：<改动行数>。"""
    return (
        "SET NOCOUNT ON;\n"
        f"UPDATE dbo.AccInformation SET cValue = {nliteral(value, 40)} WHERE {_where(name)};\n"
        "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n"
    )


def order_prices_sql(order: int) -> str:
    """订单各行按行号：无税单价|含税单价，行间以 ; 分隔。"""
    return (
        "SELECT N'ROW:' + STUFF((SELECT N';' + CONVERT(nvarchar(30), CONVERT(decimal(18,4), d.iUnitPrice)) + N'|' "
        "+ CONVERT(nvarchar(30), CONVERT(decimal(18,4), d.iTaxPrice)) FROM dbo.PO_Podetails d "
        f"WHERE d.POID={int(order)} ORDER BY d.ivouchrowno FOR XML PATH('')), 1, 1, N'')"
    )


def po_app_price_samples() -> list[tuple[str, str]]:
    return [
        ("pap-option", option_sql(_OPTIONS[0])),
        ("pap-option-set", option_set_sql(_OPTIONS[1], "手工录入")),
        ("pap-order-prices", order_prices_sql(100)),
    ]
