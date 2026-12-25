"""U8 结构变化的自检（compat-drift）：在测试账套里改库结构，看 compat/check 报得对不对，再改回去。

先查一次，再一次做完全部改动、第二次查，最后全部还原、第三次查：
  视图的 WHERE 变了         → <视图>#body changed
  被依赖的视图变了           → <上层视图>#deps changed，before / after 只列出有差异的那个对象
  列类型变了               → <表>.<列> changed
  表上多了触发器            → <表>#trigger.<名字> added
  多了一张项目大类表         → 不算差异
第二次比第一次只多出这些，第三次与第一次相同才 PASS。通道没有可比的基线、或差异已经列不全时记 N/A。

改动只经会话 SQL 通道执行：服务器在每条 SQL 之前核对快照、看门狗都在，否则拒绝，所以只会改快照保护下的测试账套。
视图删掉再按原文重建（ALTER 会把关键字改写成大写，定义就不是原来的了），同一个事务里做。
"""

from __future__ import annotations

import re

from co.e2e.casespec.assertutil import first_cell
from co.e2e.casespec.compat import ROUTE
from co.e2e.casespec.env import Env
from co.e2e.casespec.model import CaseSpec, Step
from co.e2e.casespec.sqlexec import run_guarded
from co.e2e.casespec.steps import auth_fields, invoke

OP = "compat_drift"
VIEW = "Caq_CoBase"
BASE_VIEW = "qmchecktype"
TOP_VIEW = "QM_QOthInspectB"
TABLE = "Reason"
COLUMN = "cReasonMemo"
TRIGGER = "u8co_e2e_compat"
CLASS_TABLE = "fitemss_u8co_e2e"
CLASS_FROM = "fitemss98"

_CHUNK = 1500
_CHUNKS = 8
_WHERE = re.compile(r"\bwhere\b", re.IGNORECASE)
Change = tuple[str, str, str]


def definition_sql(view: str) -> str:
    """视图的引号设置和定义：定义按段转成十六进制，免得换行和制表符被 sqlcmd 改掉。"""
    parts = ", ".join(f"({i})" for i in range(_CHUNKS))
    return (
        "SET NOCOUNT ON; SELECT CAST(m.uses_quoted_identifier AS varchar(1)) + CAST(m.uses_ansi_nulls AS varchar(1)) + ':'"
        f" + CONVERT(varchar(6000), CONVERT(varbinary(3000), SUBSTRING(m.definition, n.i * {_CHUNK} + 1, {_CHUNK})), 2) AS part"
        f" FROM sys.sql_modules m CROSS JOIN (VALUES {parts}) n(i)"
        f" WHERE m.object_id = OBJECT_ID(N'dbo.{view}') AND LEN(m.definition) <= {_CHUNK * _CHUNKS}"
        f" AND n.i * {_CHUNK} < LEN(m.definition) ORDER BY n.i;"
    )


def parse_definition(text: str) -> tuple[str, str]:
    """返回（两位引号设置，定义原文）；读不到时定义为空串。"""
    flags, body = "", ""
    for line in text.splitlines():
        hit = re.fullmatch(r"([01]{2}):([0-9A-F]+)", line.strip())
        if hit:
            flags = hit.group(1)
            body += bytes.fromhex(hit.group(2)).decode("utf-16-le")
    return flags, body


def narrowed(definition: str) -> str:
    """最后一个 WHERE 多加一个恒真条件；没有 WHERE 时原样返回。"""
    hits = list(_WHERE.finditer(definition))
    if not hits:
        return definition
    end = hits[-1].end()
    return definition[:end] + " 1=1 and" + definition[end:]


def rebuild_sql(view: str, flags: str, definition: str) -> str:
    quoted, nulls = ("ON" if flag == "1" else "OFF" for flag in flags)
    return (
        f"SET XACT_ABORT ON; SET LOCK_TIMEOUT 20000; SET QUOTED_IDENTIFIER {quoted}; SET ANSI_NULLS {nulls};\nGO\n"
        f"BEGIN TRAN;\nGO\nDROP VIEW dbo.{view};\nGO\n{definition}\nGO\nCOMMIT;\n"
    )


def column_sql() -> str:
    return (
        "SET NOCOUNT ON; SELECT 'ROW:' + t.name + '|' + CAST(c.max_length / 2 AS varchar(6)) + '|' + CAST(c.is_nullable AS varchar(1))"
        " FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id"
        f" WHERE c.object_id = OBJECT_ID(N'dbo.{TABLE}') AND c.name = N'{COLUMN}';"
    )


def resize_sql(size: int) -> str:
    return f"SET LOCK_TIMEOUT 20000; ALTER TABLE dbo.{TABLE} ALTER COLUMN {COLUMN} nvarchar({size}) NULL;"


TRIGGER_ADD = f"CREATE TRIGGER dbo.{TRIGGER} ON dbo.{TABLE} AFTER UPDATE AS SET NOCOUNT ON;"
TRIGGER_DROP = f"DROP TRIGGER dbo.{TRIGGER};"
CLASS_ADD = f"SELECT * INTO dbo.{CLASS_TABLE} FROM dbo.{CLASS_FROM} WHERE 1 = 0;"
CLASS_DROP = f"DROP TABLE dbo.{CLASS_TABLE};"


def expected(database: str) -> set[Change]:
    scope = "db:" + database
    return {
        (scope, f"{VIEW}#body".lower(), "changed"),
        (scope, f"{TOP_VIEW}#deps".lower(), "changed"),
        (scope, f"{TABLE}.{COLUMN}".lower(), "changed"),
        (scope, f"{TABLE}#trigger.{TRIGGER}".lower(), "added"),
    }


def change_rows(payload: dict) -> dict[Change, dict]:
    return {(row["scope"], str(row["key"]).lower(), row["change"]): row for row in payload["changes"]}


def _names(value: object) -> set[str]:
    return {name.lower() for name in value} if isinstance(value, dict) else set()


def _only_ours(change: Change, row: dict) -> bool:
    """别的被监控对象也可能依赖这两个视图：只差这两个视图的 #deps 是同一处改动。"""
    ours = {"dbo." + VIEW.lower(), "dbo." + BASE_VIEW.lower()}
    names = _names(row.get("before")) | _names(row.get("after"))
    return change[1].endswith("#deps") and change[2] == "changed" and bool(names) and names <= ours


def drift_problem(before: dict[Change, dict], after: dict[Change, dict], want: set[Change]) -> str:
    fresh = {key: row for key, row in after.items() if key not in before}
    missing = sorted(key[1] for key in want - set(fresh))
    if missing:
        return "没报出：" + "，".join(missing)
    extra = sorted(f"{key[1]} {key[2]}" for key, row in fresh.items() if key not in want and not _only_ours(key, row))
    if extra:
        return "多报了：" + "，".join(extra)
    top = next(row for key, row in fresh.items() if key[1] == f"{TOP_VIEW}#deps".lower())
    if not _names(top.get("before")) == _names(top.get("after")) == {"dbo." + BASE_VIEW.lower()}:
        return f"{TOP_VIEW}#deps 没有只列出 {BASE_VIEW}"
    return ""


class _Drill:
    def __init__(self, env: Env, spec: CaseSpec) -> None:
        self.env = env
        self.name = spec.name
        self.undo: list[str] = []

    def sql(self, query: str) -> str:
        return run_guarded(self.env, query, self.name)

    def check(self) -> dict:
        status, payload = invoke(self.env.client, ROUTE, auth_fields(self.env))
        if status != 200:
            raise RuntimeError(f"compat/check 应 200，实际 {status} {payload.get('code')}")
        return payload

    def change(self, query: str, undo: str) -> None:
        self.sql(query)
        self.undo.append(undo)

    def change_view(self, view: str) -> None:
        flags, text = parse_definition(self.sql(definition_sql(view)))
        changed = narrowed(text)
        if changed == text:
            raise RuntimeError(f"视图 {view} 读不到定义或没有 WHERE")
        self.change(rebuild_sql(view, flags, changed), rebuild_sql(view, flags, text))

    def change_column(self) -> None:
        kind, size, nullable = (first_cell(self.sql(column_sql())) + "||").split("|")[:3]
        if (kind, nullable) != ("nvarchar", "1"):
            raise RuntimeError(f"{TABLE}.{COLUMN} 不是可空的 nvarchar")
        self.change(resize_sql(int(size) + 1), resize_sql(int(size)))

    def change_all(self) -> None:
        self.change_view(VIEW)
        self.change_view(BASE_VIEW)
        self.change_column()
        self.change(TRIGGER_ADD, TRIGGER_DROP)
        self.change(CLASS_ADD, CLASS_DROP)

    def restore(self) -> str:
        failed = 0
        while self.undo:
            try:
                self.sql(self.undo.pop())
            except RuntimeError:
                failed += 1
        return f"{failed} 处改动没有还原" if failed else ""


def _not_ready(payload: dict) -> str:
    if payload.get("baseline") is None:
        return "通道没有可比的基线，先在通道的桥上 --compat-accept"
    if payload.get("changes_truncated"):
        return "已有的差异超过 200 条，列不全，先核对并重新接受基线"
    return ""


def _database(payload: dict) -> str:
    return next(row["key"] for row in payload["databases"] if row["key"].upper().startswith("UFDATA_"))


def _drill(run: _Drill) -> tuple[str, str]:
    first = run.check()
    reason = _not_ready(first)
    if reason:
        return "N/A", reason
    problem = ""
    try:
        run.change_all()
        second = run.check()
        problem = drift_problem(change_rows(first), change_rows(second), expected(_database(first)))
        if not problem and second["summary"] != "drift":
            problem = f"summary 应为 drift，实际 {second['summary']}"
    finally:
        left = run.restore()
    problem = problem or left
    if problem:
        return "FAIL", problem[:240]
    third = run.check()
    if set(change_rows(third)) != set(change_rows(first)):
        return "FAIL", "还原后的差异与开始时不同"
    return "PASS", f"还原后 summary {third['summary']}"


def compat_drift(env: Env, spec: CaseSpec, step: Step) -> tuple[str, str]:
    del step
    try:
        return _drill(_Drill(env, spec))
    except RuntimeError as exc:
        return "FAIL", str(exc)[:240]


COMPAT_DRIFT_OPS = {OP: compat_drift}


def compat_drift_cases() -> list[CaseSpec]:
    return [
        CaseSpec(
            "compat-drift",
            "U8 兼容性自检报出结构变化：视图条件、被依赖的视图、列类型、触发器各报一条，新的项目大类表不报，还原后恢复原状",
            (),
            (Step("custom", sql_name=OP, id_from="none"),),
            True,
            optional=True,
            tags=frozenset(("compat",)),
            routes=(ROUTE,),
            exclusive=True,
        )
    ]
