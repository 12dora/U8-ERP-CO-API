"""桥里用登记表、规格对象保存表名 / 视图名的位置。

这些名字在 C# 里是裸常量，之后才拼进 SQL，按对象位置扫不到；这里按登记处的结构取出来，登记处加一行就自动进引用清单。
新的登记处在这里加一条规则；scripts/tests/test_gen_compat_refs.py 检查每条规则都取得到名字。
"""

from __future__ import annotations

from dataclasses import dataclass
from fnmatch import fnmatchcase

from compat_cs import assigned, call_args, initializer_rows, strings


@dataclass(frozen=True)
class Rule:
    files: str  # 源文件名通配
    kind: str  # args：调用实参；rows：初始化块的行；assigned：赋值
    name: str  # 调用、块或被赋值成员的名字（正则）
    take: tuple[int, ...] = ()  # 取第几项（从 0 起）；rows 不给时取全部
    step: int = 0  # rows：一行是若干组平铺时每组的项数


# 任何文件里赋给这些成员的常量都是表名或视图名。
_MEMBERS = "HeadTable|BodyTable|HeadView|BodyView|CheckView|MergeView|MergeRefView"

RULES = (
    Rule("*", "assigned", _MEMBERS),
    Rule("ArcKind*.cs", "assigned", "Table|Sub"),
    Rule("ArcKind*.cs", "args", "Class|Flat", (3,)),
    Rule("ArcKindRo.cs", "args", "Ro", (1,)),
    Rule("ArcCusCol*.cs", "args", "Ref", (4,)),
    Rule("ArcRefs.cs", "rows", "map", (1,), 3),
    Rule("ArcGlRefs.cs", "rows", "CurrencyRefs|SignRefs", (1,), 3),
    Rule("Kinds*.cs", "args", "Fill", (1, 4)),
    Rule("ListKinds*.cs", "rows", r"\w+Rows", (1, 18)),
    Rule("ListSnSources.cs", "args", "Of", (0, 2)),
    Rule("MoUpdateRefs.cs", "rows", "Refs", (0,)),
    Rule("PermRegistry*.cs", "args", "B", (1,)),
    Rule("Qm*Spec.cs", "args", "Make", (3,)),
    Rule("QmMergeDom.cs", "rows", "ViewOf"),
    Rule("ReportsCaInputsDef.cs", "args", "CaTable", (2,)),
    Rule("ReportsReadinessSql.cs", "rows", "YearlyTables", (0,)),
    Rule("SaleCardDefaultsSql.cs", "rows", "AllowedObjects"),
    Rule("SaleExtraRead.cs", "rows", "Tables", (1, 3, 4)),
    Rule("SettingsFingerprintParts.cs", "args", "Table", (2,)),
    Rule("StockDomFields.cs", "rows", "HeadViews|BodyViews", (1,)),
    Rule("StockSn.cs", "args", "Spec", (1, 2, 3, 4)),
    Rule("ViewRead.cs", "rows", "Purchase", (1, 2)),
)


def _picked(rule: Rule, row: list) -> list[str]:
    if not rule.take:
        chosen = row
    elif rule.step:
        chosen = [item for i, item in enumerate(row) if i % rule.step in rule.take]
    else:
        chosen = [row[i] for i in rule.take if i < len(row)]
    return [text for item in chosen for text in strings(item)]


def names(rule: Rule, toks: list) -> list[str]:
    """一个文件的记号按一条规则取出的常量。"""
    if rule.kind == "assigned":
        return assigned(toks, rule.name)
    rows = call_args(toks, rule.name) if rule.kind == "args" else initializer_rows(toks, rule.name)
    return [text for row in rows for text in _picked(rule, row)]


def registry_names(file_name: str, toks: list) -> list[str]:
    return [text for rule in RULES if fnmatchcase(file_name, rule.files) for text in names(rule, toks)]
