"""人员对应操作员用例 `archive-person-operator` 的 SQL：挑没有对应的在职人员、回读 UserHrPersonContro 的对应数。

只读，且只碰账套库（SQL 守卫不放行 UFSystem）；人员编码、操作员编码只接受字母数字和 _.-（再拼进 SQL）。
每条 SQL 输出 ROW:<值>[|<值>]。
"""

from __future__ import annotations

import re

from co.e2e.casespec.arc_probe_sql import safe_user

_ALNUM = "NOT LIKE N'%[^0-9A-Za-z]%'"
_PERSON = re.compile(r"^[0-9A-Za-z]{1,30}\Z")


def safe_person(text: str) -> str:
    if _PERSON.fullmatch(text or "") is None:
        raise ValueError("人员编码不合法")
    return text


def free_persons_sql(state: str = "10") -> str:
    """两个在职、没有对应操作员、编码全是字母数字的人员（每行一个）。state 是人员类别里「在职」的编码（缺省是 U8 预置值）。"""
    if _PERSON.fullmatch(state) is None:
        raise ValueError("在职状态编码不合法")
    return f"""SET NOCOUNT ON;
SELECT TOP (2) N'ROW:' + LTRIM(RTRIM(h.cPsn_Num)) AS v
FROM dbo.hr_hi_person AS h
WHERE h.rEmployState LIKE N'{state}%' AND LTRIM(RTRIM(h.cPsn_Num)) {_ALNUM}
  AND NOT EXISTS (SELECT 1 FROM dbo.UserHrPersonContro AS u WHERE u.cPsn_Num = h.cPsn_Num)
ORDER BY h.cPsn_Num;
"""


def link_count_sql(person: str, user: str) -> str:
    """`这一对的行数|该人员的行数|该操作员的行数`。"""
    p, u = safe_person(person), safe_user(user)
    return f"""SET NOCOUNT ON;
SELECT N'ROW:'
  + CONVERT(nvarchar(10), (SELECT COUNT(x.cGUID) FROM dbo.UserHrPersonContro AS x WHERE x.cPsn_Num = N'{p}' AND x.cUser_Id = N'{u}')) + N'|'
  + CONVERT(nvarchar(10), (SELECT COUNT(x.cGUID) FROM dbo.UserHrPersonContro AS x WHERE x.cPsn_Num = N'{p}')) + N'|'
  + CONVERT(nvarchar(10), (SELECT COUNT(x.cGUID) FROM dbo.UserHrPersonContro AS x WHERE x.cUser_Id = N'{u}')) AS v;
"""
