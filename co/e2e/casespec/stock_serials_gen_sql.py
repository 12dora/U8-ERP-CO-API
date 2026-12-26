"""参照生单与红字单据带序列号用例（stock_serials_site / _gen / _more / _update）的挑单、改选项与回读 SQL。

改选项、改备注只在测试账套的快照里做，选项跑完写回原值。编码、序列号只接受 safe_lot 的字符集，备注只接受汉字、字母和数字，id 只接受正整数，再拼进 SQL。
"""

from __future__ import annotations

import re

from co.e2e.casespec.mo_close_sql import safe_id
from co.e2e.casespec.qm_write_sql import _checker
from co.e2e.casespec.stock_plus_sql import safe_lot

_SAFE = "NOT LIKE N'%[^0-9A-Za-z._-]%'"
_FLAG = ("True", "False", "true", "false", "TRUE", "FALSE", "1", "0")
# 短码 → 序列号明细表。
DETAILS = {
    "01": "ST_SNDetail_PUIN", "08": "ST_SNDetail_OtherIN", "09": "ST_SNDetail_OtherOut", "10": "ST_SNDetail_PROIN",
    "11": "ST_SNDetail_MaOut", "12": "ST_SNDetail_Tran", "32": "ST_SNDetail_SaleOut",
}


def sn_option_sql() -> str:
    """库存选项「启用序列号管理」的原值；没有这一行为空。"""
    return ("SET NOCOUNT ON;\nSELECT TOP (1) N'ROW:' + ISNULL(cValue, N'') AS v FROM dbo.AccInformation"
            " WHERE cSysID = N'ST' AND cName = N'bEnableSNManage';\n")


def set_sn_option_sql(value: str) -> str:
    if value not in _FLAG:
        raise ValueError("选项值不能拼进 SQL")
    return (f"SET NOCOUNT ON;\nUPDATE dbo.AccInformation SET cValue = N'{value}' WHERE cSysID = N'ST' AND cName = N'bEnableSNManage';\n"
            "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n")


def wh_flag_sql(wh: str) -> str:
    """仓库「序列号管理」（Warehouse.bControlSerial）：U8 只给打开的仓库记序列号状态。"""
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(2), ISNULL(bControlSerial, 0)) AS v FROM dbo.Warehouse WHERE cWhCode = N'{safe_lot(wh)}';\n"


def set_wh_flag_sql(wh: str, value: str) -> str:
    if value not in ("0", "1"):
        raise ValueError("仓库标志只能是 0 或 1")
    return (f"SET NOCOUNT ON;\nUPDATE dbo.Warehouse SET bControlSerial = {value} WHERE cWhCode = N'{safe_lot(wh)}';\n"
            "SELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n")


def site_sql(wh: str) -> str:
    """另一个不管货位的仓库（调拨转入）| 末级入库类别 | 末级出库类别。没有第二个仓库时第一项为空。"""
    first = safe_lot(wh)
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + ISNULL((SELECT TOP (1) w.cWhCode FROM dbo.Warehouse AS w
    WHERE w.cWhCode <> N'{first}' AND ISNULL(w.bWhPos, 0) = 0 AND ISNULL(w.bFreeze, 0) = 0 AND w.cWhCode {_SAFE}
      AND (w.dWhEndDate IS NULL OR w.dWhEndDate > GETDATE()) ORDER BY w.cWhCode), N'')
  + N'|' + ri.cRdCode + N'|' + ro.cRdCode AS v
FROM dbo.Rd_Style AS ri CROSS JOIN dbo.Rd_Style AS ro
WHERE ri.bRdFlag = 1 AND ri.bRdEnd = 1 AND ri.cRdCode {_SAFE} AND ro.bRdFlag = 0 AND ro.bRdEnd = 1 AND ro.cRdCode {_SAFE}
ORDER BY ri.cRdCode, ro.cRdCode;
"""


def customer_sql() -> str:
    """最近一张本币普通销售订单的客户 | 销售类型 | 部门 | 业务员。"""
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + h.cCusCode + N'|' + h.cSTCode + N'|' + h.cDepCode + N'|' + h.cPersonCode AS v
FROM dbo.SO_SOMain AS h
WHERE h.cBusType = N'普通销售' AND ISNULL(h.iExchRate, 1) = 1 AND ISNULL(h.cVerifier, N'') <> N''
  AND h.cCusCode {_SAFE} AND h.cSTCode {_SAFE} AND h.cDepCode {_SAFE} AND h.cPersonCode {_SAFE}
ORDER BY h.ID DESC;
"""


def alloc_line_sql(order: int) -> str:
    """单行、单子件生产订单的子件主键。"""
    return ("SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(20), MAX(a.AllocateId)) AS v FROM dbo.mom_moallocate AS a"
            f" JOIN dbo.mom_orderdetail AS d ON d.MoDId = a.MoDId WHERE d.MoId = {safe_id(str(order))};\n")


def qc_flag_sql(order: int) -> str:
    """单行生产订单的「要检验」标志。"""
    return ("SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(2), MAX(CONVERT(int, ISNULL(QcFlag, 0)))) AS v"
            f" FROM dbo.mom_orderdetail WHERE MoId = {safe_id(str(order))};\n")


def checker_sql(dep: str) -> str:
    """部门里编码最小的在职人员（检验员）；没有时不返回行。"""
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + ps.code AS v FROM (SELECT 1 AS n) AS one\n{_checker(_text(dep))};\n"


def _text(code: str) -> str:
    return f"N'{safe_lot(code)}'"


def order_lines_sql(order: int) -> str:
    """销售订单各行的主键，按行号，一行一个。"""
    return ("SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(20), iSOsID) AS v FROM dbo.SO_SODetails"
            f" WHERE ID = {safe_id(str(order))} ORDER BY iRowNo;\n")


def dispatch_line_sql(disp: int, order_line: str) -> str:
    """发货单上来自一个销售订单行的行主键。"""
    return ("SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(20), MAX(iDLsID)) AS v FROM dbo.DispatchLists"
            f" WHERE DLID = {safe_id(str(disp))} AND iSOsID = {safe_id(order_line)};\n")


def dispatch_serial_sql(disp: int, line: str, wh: str, sn: str) -> str:
    """给自建发货单的一行写一个在库的序列号，状态改为 11（销售发货），同 U8 客户端录入后；接口不收发货单序列号。"""
    code = f"N'{safe_lot(sn)}'"
    return ("SET NOCOUNT ON;\nINSERT INTO dbo.SA_SNDetail_Disp (idlsid, dlid, iRowNO, cInvCode, cWhCode, cInvSN, iSNPreState, iSNOperateCount,"
            " cprewhcode, cBatch, cpreBatch, cposition, cprePosition, bused, breturnflag)"
            f" SELECT d.iDLsID, d.DLID, 1, d.cInvCode, N'{safe_lot(wh)}', s.cInvSN, s.iSNState, ISNULL(s.iSNOperateCount, 0) + 1, s.cWhCode, s.cBatch, s.cBatch, s.cPosition, s.cPosition, 0, 0"
            " FROM dbo.DispatchLists AS d JOIN dbo.ST_SNState AS s ON s.cInvCode = d.cInvCode"
            f" WHERE d.DLID = {safe_id(str(disp))} AND d.iDLsID = {safe_id(line)} AND s.cInvSN = {code} AND s.iSNState = 2;\n"
            "UPDATE s SET iSNPreState = s.iSNState, iSNState = 11, iSNOperateCount = d.iSNOperateCount FROM dbo.ST_SNState AS s"
            f" JOIN dbo.SA_SNDetail_Disp AS d ON d.cInvCode = s.cInvCode AND d.cInvSN = s.cInvSN WHERE d.idlsid = {safe_id(line)}"
            f" AND s.cInvSN = {code} AND s.iSNState = 2;\nSELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n")


def dispatch_used_sql(disp: int) -> str:
    """发货单上已出库的序列号，逗号连接。"""
    return ("SET NOCOUNT ON;\nSELECT N'ROW:' + ISNULL(STUFF((SELECT N',' + s.cInvSN FROM dbo.SA_SNDetail_Disp AS s"
            f" WHERE s.dlid = {safe_id(str(disp))} AND s.bused = 1 ORDER BY s.cInvSN FOR XML PATH(N'')), 1, 1, N''), N'') AS v;\n")


def request_line_sql(doc: int) -> str:
    """单行调拨申请单的行主键。"""
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(20), MAX(autoID)) AS v FROM dbo.ST_AppTransVouchs WHERE ID = {safe_id(str(doc))};\n"


def detail_sql(short: str, doc: int) -> str:
    """单据的序列号明细，按行主键、序列号排序，逗号连接。"""
    return (f"SET NOCOUNT ON;\nSELECT N'ROW:' + ISNULL(STUFF((SELECT N',' + s.cInvSN FROM dbo.{DETAILS[short]} AS s"
            f" WHERE s.iVouchID = {safe_id(str(doc))} ORDER BY s.iVouchsID, s.cInvSN FOR XML PATH(N'')), 1, 1, N''), N'') AS v;\n")


def counts_sql(short: str, doc: int) -> str:
    """单据各行上 U8 记的已录序列号个数（iInvSNCount），按行主键，逗号连接。"""
    table = "TransVouchs" if short == "12" else "rdrecords" + short
    return (f"SET NOCOUNT ON;\nSELECT N'ROW:' + ISNULL(STUFF((SELECT N',' + CONVERT(varchar(12), ISNULL(b.iInvSNCount, 0)) FROM dbo.{table} AS b"
            f" WHERE b.ID = {safe_id(str(doc))} ORDER BY b.AutoID FOR XML PATH(N'')), 1, 1, N''), N'') AS v;\n")


def memo_sql(short: str, doc: int, sn: str) -> str:
    """单据上一个序列号的备注和自定义项 1、2，各放在方括号里（首尾空白、空串与 NULL 的区别也要核对）。"""
    return (f"SET NOCOUNT ON;\nSELECT N'ROW:[' + ISNULL(csnmemo, N'') + N'][' + ISNULL(cSNDefine1, N'NULL')"
            f" + N'][' + ISNULL(cSNDefine2, N'NULL') + N']' AS v FROM dbo.{DETAILS[short]}"
            f" WHERE iVouchID = {safe_id(str(doc))} AND cInvSN = N'{safe_lot(sn)}';\n")


def set_memo_sql(short: str, doc: int, sn: str, memo: str) -> str:
    """给本用例自建单据的一个序列号写备注，自定义项 1 写空串、2 写 NULL（接口不收，U8 客户端可以录）。"""
    if re.fullmatch(r"[\w ]{1,20}", memo) is None:
        raise ValueError("备注不能拼进 SQL")
    return (f"SET NOCOUNT ON;\nUPDATE dbo.{DETAILS[short]} SET csnmemo = N'{memo}', cSNDefine1 = N'', cSNDefine2 = NULL"
            f" WHERE iVouchID = {safe_id(str(doc))} AND cInvSN = N'{safe_lot(sn)}';\nSELECT N'ROW:' + CONVERT(varchar(12), @@ROWCOUNT) AS v;\n")


def serials_gen_samples() -> list[tuple[str, str]]:
    return [
        ("stock_serials_gen_option", sn_option_sql()),
        ("stock_serials_gen_set_option", set_sn_option_sql("True")),
        ("stock_serials_gen_wh", wh_flag_sql("W01")),
        ("stock_serials_gen_set_wh", set_wh_flag_sql("W01", "1")),
        ("stock_serials_gen_site", site_sql("W01")),
        ("stock_serials_gen_customer", customer_sql()),
        ("stock_serials_gen_alloc", alloc_line_sql(1)),
        ("stock_serials_gen_request", request_line_sql(1)),
        ("stock_serials_gen_qc_flag", qc_flag_sql(1)),
        ("stock_serials_gen_checker", checker_sql("D901")),
        ("stock_serials_gen_order_lines", order_lines_sql(1)),
        ("stock_serials_gen_dispatch_line", dispatch_line_sql(1, "1")),
        ("stock_serials_gen_dispatch_serial", dispatch_serial_sql(1, "1", "W01", "SN0001")),
        ("stock_serials_gen_dispatch_used", dispatch_used_sql(1)),
        ("stock_serials_gen_detail", detail_sql("01", 1)),
        ("stock_serials_update_counts", counts_sql("12", 1)),
        ("stock_serials_update_memo", memo_sql("08", 1, "SN0001")),
        ("stock_serials_update_set_memo", set_memo_sql("08", 1, "SN0001", "备注甲")),
    ]
