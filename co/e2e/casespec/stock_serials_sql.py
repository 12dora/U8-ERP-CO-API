"""序列号用例（stock_serials）的挑单与回读 SQL，只读。

编码只接受 safe_lot 的字符集、序列号前缀只接受 [0-9A-Z-]（safe_prefix），id 只接受正整数（safe_id），再拼进 SQL。
挑单返回一行 ROW:a|b|…，挑不到返回空。
"""

from __future__ import annotations

import re

from co.e2e.casespec.mo_close_sql import safe_id
from co.e2e.casespec.stock_plus_sql import _no_free, safe_lot

_PREFIX = re.compile(r"^[0-9A-Z-]{4,30}\Z")
_SAFE = "NOT LIKE N'%[^0-9A-Za-z._-]%'"


def safe_prefix(raw: str) -> str:
    if _PREFIX.fullmatch(raw or "") is None:
        raise ValueError("序列号前缀不合法")
    return raw


def serial_pick_sql() -> str:
    """账套启用序列号管理时：序列号管理的简单存货（无辅计量、自由项、批次、保质期）| 不管货位、启用序列号管理的仓库 | 部门 |
    其他入库、其他出库的末级收发类别。账套没启用或没有这样的存货返回空。"""
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + i.cInvCode + N'|' + w.cWhCode + N'|' + d.cDepCode + N'|' + ri.cRdCode + N'|' + ro.cRdCode AS v
FROM dbo.Inventory AS i
CROSS JOIN dbo.Warehouse AS w
CROSS JOIN dbo.Department AS d
CROSS JOIN dbo.Rd_Style AS ri
CROSS JOIN dbo.Rd_Style AS ro
WHERE EXISTS (SELECT 1 FROM dbo.AccInformation AS a WHERE a.cSysID = N'ST' AND a.cName = N'bEnableSNManage'
              AND LOWER(LTRIM(RTRIM(a.cValue))) IN (N'true', N'1'))
  AND ISNULL(i.bSerial, 0) = 1 AND ISNULL(i.iGroupType, 0) = 0 AND {_no_free("i")}
  AND ISNULL(i.bInvBatch, 0) = 0 AND ISNULL(i.bInvQuality, 0) = 0
  AND (i.dEDate IS NULL OR i.dEDate > GETDATE()) AND i.cInvCode {_SAFE} AND LEN(i.cInvCode) <= 20
  AND ISNULL(w.bWhPos, 0) = 0 AND ISNULL(w.bFreeze, 0) = 0 AND ISNULL(w.bControlSerial, 0) = 1 AND w.cWhCode {_SAFE}
  AND (w.dWhEndDate IS NULL OR w.dWhEndDate > GETDATE())
  AND ISNULL(d.bDepEnd, 1) = 1 AND d.cDepCode {_SAFE}
  AND ri.bRdFlag = 1 AND ri.bRdEnd = 1 AND ri.cRdCode {_SAFE}
  AND ro.bRdFlag = 0 AND ro.bRdEnd = 1 AND ro.cRdCode {_SAFE}
ORDER BY i.cInvCode, w.cWhCode, d.cDepCode, ri.cRdCode, ro.cRdCode;
"""


def plain_inv_sql(wh: str) -> str:
    """同一仓库能用的非序列号简单存货（拒绝路径用）。"""
    return f"""SET NOCOUNT ON;
SELECT TOP (1) N'ROW:' + i.cInvCode AS v
FROM dbo.Inventory AS i
WHERE ISNULL(i.bSerial, 0) = 0 AND ISNULL(i.iGroupType, 0) = 0 AND {_no_free("i")}
  AND ISNULL(i.bInvBatch, 0) = 0 AND ISNULL(i.bInvQuality, 0) = 0
  AND (i.dEDate IS NULL OR i.dEDate > GETDATE()) AND i.cInvCode {_SAFE}
  AND N'{safe_lot(wh)}' <> N''
ORDER BY i.cInvCode;
"""


def sn_states_sql(inv: str, prefix: str) -> str:
    """本用例序列号的状态：sn:state 按序列号排序、逗号连接；没有为空串。"""
    return f"""SET NOCOUNT ON;
SELECT N'ROW:' + ISNULL(STUFF((SELECT N',' + s.cInvSN + N':' + CONVERT(varchar(6), ISNULL(s.iSNState, -1))
  FROM dbo.ST_SNState AS s WHERE s.cInvCode = N'{safe_lot(inv)}' AND s.cInvSN LIKE N'{safe_prefix(prefix)}%'
  ORDER BY s.cInvSN FOR XML PATH(N'')), 1, 1, N''), N'') AS v;
"""


def sn_detail_sql(table: str, doc: str) -> str:
    """单据的序列号明细行数。table 只能是用例登记的两张表。"""
    if table not in ("ST_SNDetail_OtherIN", "ST_SNDetail_OtherOut"):
        raise ValueError("明细表不合法")
    return f"SET NOCOUNT ON;\nSELECT N'ROW:' + CONVERT(varchar(12), COUNT(*)) AS v FROM dbo.{table} WHERE iVouchID = {safe_id(doc)};\n"


def serials_samples() -> list[tuple[str, str]]:
    return [
        ("stock_serials_pick", serial_pick_sql()),
        ("stock_serials_plain", plain_inv_sql("W01")),
        ("stock_serials_states", sn_states_sql("I0001", "E2ESN-0000")),
        ("stock_serials_detail", sn_detail_sql("ST_SNDetail_OtherIN", "1")),
    ]
