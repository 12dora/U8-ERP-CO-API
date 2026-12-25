"""scripts/quality/sql：每条规则的正反例，三种源码的读法，豁免，没有库结构快照时的行为。

全部样例写进一个临时目录，一次交给门禁；需要 pwsh 和 ScriptDom（由门禁自己的脚本下载并核对）。
"""

from __future__ import annotations

import contextlib
import io
import re
import sys
import tempfile
import unittest
from pathlib import Path

GATE = Path(__file__).resolve().parents[1] / "quality/sql"
sys.path[:0] = [str(GATE), str(GATE.parents[1])]

import check_sql  # noqa: E402
import read_cs  # noqa: E402
import read_py  # noqa: E402
import read_sql  # noqa: E402
from parts import Hole, guards_of, looks_sql  # noqa: E402

SCHEMA = """# 测试用
UFDATA\tU\tT_Head\tID,cCode,cMaker
UFDATA\tU\tT_Body\tAutoID,ID,cInvCode,iQty,cCode
UFDATA\tP\tP_Post\t@id,@who
"""

# 名字 → （规则, 出错的行, C# 成员）。类名和文件名就是这里的名字。
BAD_CS = {
    "Comma": ("SQL-SYNTAX", 3, 'const string A = "SELECT ISNULL(cCode N\'\') AS c FROM T_Head WHERE ID=?";'),
    "CommaAfterHole": ("SQL-SYNTAX", 4, 'static string F(string t) { return "SELECT cCode FROM " + t\n'
                       '+ " WHERE cMaker IS NOT NULL AND ISNULL(cCode N\'\')=N\'\' ORDER BY ID"; }'),
    "Table": ("SQL-OBJECT", 3, 'const string A = "SELECT cCode FROM T_Heads WHERE ID=?";'),
    "Column": ("SQL-COLUMN", 4, 'const string A = "SELECT h.cCode,"\n+ " h.cCodes FROM T_Head h WHERE h.ID=?";'),
    "ColumnInPiece": ("SQL-COLUMN", 4, 'const string From = " FROM T_Head h WHERE h.ID=?";\nconst string And = " AND h.iQty>0";'),
    "ColumnBare": ("SQL-COLUMN", 3, 'static string F(string t) { return "SELECT cNoSuch FROM " + t + " WHERE ID=?"; }'),
    "Alias": ("SQL-ALIAS", 3, 'const string A = "SELECT b.cCode FROM T_Head h WHERE h.ID=?";'),
    "Ambiguous": ("SQL-AMBIGUOUS", 3, 'const string A = "SELECT cCode FROM T_Head h JOIN T_Body b ON b.ID=h.ID";'),
    "Param": ("SQL-PARAM", 3, 'const string A = "EXEC P_Post @id=?, @whom=?";'),
    "Procedure": ("SQL-OBJECT", 3, 'const string A = "EXEC P_Posts @id=?";'),
    "Union": ("SQL-UNION", 3, 'const string A = "SELECT ID, cCode FROM T_Head UNION ALL SELECT ID FROM T_Body";'),
    "Count": ("SQL-COUNT", 3, 'const string A = "INSERT INTO T_Head (ID, cCode) VALUES (?, ?, ?)";'),
    "Version": ("SQL-VERSION", 3, 'const string A = "SELECT TRIM(cCode) AS c FROM T_Head";'),
    "Update": ("SQL-WHERE", 3, 'const string A = "UPDATE T_Head SET cMaker=?";'),
    "Delete": ("SQL-WHERE", 3, 'const string A = "DELETE FROM T_Body";'),
    "Merge": ("SQL-WHERE", 3, 'const string A = "MERGE T_Head AS t USING T_Body AS s ON 1=1 WHEN MATCHED THEN UPDATE SET cCode=s.cCode;";'),
    "Star": ("SQL-STAR", 3, 'const string A = "INSERT INTO T_Head SELECT * FROM T_Body WHERE ID=?";'),
    "Dirty": ("SQL-DIRTY", 3, 'const string A = "SELECT cCode FROM T_Head WITH (NOLOCK) WHERE ID=?";\n'
              'const string B = "UPDATE T_Head SET cCode=? WHERE ID=?";'),
    "Concat": ("SQL-CONCAT", 4, 'class NameReq { public string Name; }\n'
               'static string F(NameReq req) { return "SELECT ID FROM T_Head WHERE cCode=N\'" + req.Name + "\'"; }'),
    "Guard": ("SQL-GUARD", 3, 'const string A = "IF EXISTS (SELECT 1 FROM sysobjects WHERE name=N\'T_Work\')'
              ' AND EXISTS (SELECT 1 FROM T_Work WHERE a=1) SELECT 1 AS c";'),
    "Exempt": ("SQL-WHERE", 5, '// SQL 豁免：短\nconst string A = 1;\nconst string B = "DELETE FROM T_Body";'),
}

GOOD_CS = {
    "Joins": 'const string A = "SELECT h.cCode, b.iQty FROM T_Head h JOIN T_Body b ON b.ID=h.ID WHERE h.ID=?";',
    "Consts": 'const string Cols = "h.cCode, h.cMaker";\nconst string A = "SELECT " + Cols + " FROM T_Head h" + Tail.Where;',
    "Tail": 'internal const string Where = " WHERE h.ID=? AND h.cMaker IS NOT NULL";',
    "Temp": 'const string A = "SELECT ID, cCode AS code INTO #t FROM T_Head";\nconst string B = "SELECT t.code FROM #t t WHERE t.ID=?";',
    "Cte": 'const string A = "WITH q AS (SELECT ID, SUM(iQty) AS n FROM T_Body GROUP BY ID) SELECT q.n FROM q WHERE q.ID=?";',
    "Derived": 'const string A = "SELECT x.n FROM (SELECT COUNT(*) AS n FROM T_Head) x";',
    "Guarded": 'const string A = "IF OBJECT_ID(N\'T_Old\') IS NOT NULL DELETE FROM T_Old WHERE ID=?";',
    "Custom": 'const string A = "SELECT chdefine12 FROM T_Head WHERE ID=?";',
    "Builder": 'static string F(int n) { StringBuilder sb = new StringBuilder("SELECT cCode FROM T_Head h WHERE h.ID IN (?");\n'
               'for (int i = 1; i < n; i++) { sb.Append(",?"); }\nreturn sb.Append(") ORDER BY h.cCode").ToString(); }',
    "Format": 'static string F(string t) { return string.Format("SELECT {0} FROM T_Head WHERE cCode LIKE N\'{{0}}%\'", t); }',
    "Choice": 'static string F(bool a) { return "SELECT cCode FROM " + (a ? "T_Head" : "T_Body") + " WHERE ID=?"; }',
    "DirtyRead": 'const string A = "SELECT cCode FROM T_Head WITH (NOLOCK) WHERE ID=?";',
    "Marked": '// SQL 豁免：测试用的整表清空，表里只有本次的行\nconst string A = "DELETE FROM T_Body";',
    "Message": 'const string A = "select 语句 from 不对";\nconst string B = "please update the list and set it";',
}

PYTHON = '''"""SELECT nothing FROM T_Docstring WHERE x = 1"""
TABLE = "T_Head"
GOOD = f"SELECT cCode FROM {TABLE} WHERE ID = {{doc}}"


def bad(doc):
    where = "WHERE h.ID = %d" % doc
    return ("SELECT h.cCode "
            "FROM dbo.T_Head AS h JOIN T_Bodies AS b ON b.ID = h.ID " + where)
'''
SCRIPT = """:setvar Db UFDATA_801_2024
USE [$(Db)];
GO
SELECT cCode FROM [$(Db)].dbo.T_Head;
GO
DELETE FROM [$(Db)].dbo.T_Body;
"""


def source(name: str, body: str) -> str:
    return "class " + name + "\n{\n" + body + "\n}\n"


def write(root: Path, schema: bool) -> None:
    files = {"co/bridge/src/" + n + ".cs": source(n, b) for n, b in GOOD_CS.items()}
    files.update({"co/bridge/src/Bad" + n + ".cs": source("Bad" + n, b) for n, (_, _, b) in BAD_CS.items()})
    files.update({"co/e2e/sample.py": PYTHON, "scripts/sample.sql": SCRIPT})
    if schema:
        files[check_sql.SNAPSHOT] = SCHEMA
    for path, text in files.items():
        (root / path).parent.mkdir(parents=True, exist_ok=True)
        (root / path).write_text(text, encoding="utf-8")


def run(schema: bool) -> tuple[int, str, set]:
    with tempfile.TemporaryDirectory() as tmp:
        write(Path(tmp), schema)
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            code = check_sql.main(["--root", tmp])
    rows = {(m[1], int(m[2]), m[3]) for m in re.finditer(r"^(\S+):(\d+) (SQL-\w+) ", out.getvalue(), re.M)}
    return code, out.getvalue(), rows


class RulesTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.code, cls.text, cls.rows = run(True)

    def test_bad_samples_are_reported_once_at_their_line(self) -> None:
        for name, (rule, line, _) in BAD_CS.items():
            with self.subTest(name):
                path = "co/bridge/src/Bad" + name + ".cs"
                self.assertEqual({(at, found) for where, at, found in self.rows if where == path}, {(line, rule)}, self.text)

    def test_good_samples_are_silent(self) -> None:
        good = {"co/bridge/src/" + name + ".cs" for name in GOOD_CS}
        self.assertEqual({row for row in self.rows if row[0] in good}, set(), self.text)

    def test_python_and_script(self) -> None:
        self.assertEqual({row for row in self.rows if row[0] == "co/e2e/sample.py"}, {("co/e2e/sample.py", 8, "SQL-OBJECT")})
        self.assertEqual({row for row in self.rows if row[0] == "scripts/sample.sql"}, {("scripts/sample.sql", 6, "SQL-WHERE")})

    def test_exit_code_and_summary(self) -> None:
        self.assertEqual(self.code, 1)
        self.assertIn("豁免 1，", self.text)
        self.assertRegex(self.text, r"(?m)^sql FAIL \d+$")


class WithoutSnapshotTest(unittest.TestCase):
    def test_names_are_skipped_and_the_rest_is_checked(self) -> None:
        _, text, rows = run(False)
        self.assertIn("对象和列 SKIP", text)
        rules = {rule for _, _, rule in rows}
        self.assertTrue({"SQL-SYNTAX", "SQL-WHERE", "SQL-DIRTY", "SQL-CONCAT", "SQL-COUNT"} <= rules, text)
        self.assertFalse({"SQL-OBJECT", "SQL-PARAM", "SQL-GUARD"} & rules, text)


def texts(program) -> list[str]:
    return ["".join("<" + p.label + ">" if isinstance(p, Hole) else p.text for p in sql.parts) for sql in program.found]


class ReadersTest(unittest.TestCase):
    def cs(self, body: str) -> list[str]:
        return texts(read_cs.read({"a.cs": source("A", body)}))

    def test_cs_concatenation_and_calls(self) -> None:
        found = self.cs('static string F(string t) { string w = " WHERE ID=?"; return "SELECT x FROM " + Q(t, "y") + w; }')
        self.assertIn("SELECT x FROM <Q(t,y)> WHERE ID=?", found)

    def test_cs_reassigned_local_is_a_hole(self) -> None:
        found = self.cs('static string F(bool b) { string w = " AND a=1"; w = b ? w : ""; return "SELECT x FROM t" + w; }')
        self.assertIn("SELECT x FROM t<w>", found)

    def test_cs_each_branch_is_read(self) -> None:
        found = self.cs('static string F(int n) { return "SELECT x FROM " + (n > 1 ? "a" : n > 0 ? "b" : "c"); }')
        self.assertEqual(found, ["SELECT x FROM a", "SELECT x FROM b", "SELECT x FROM c"])

    def test_cs_appends_to_the_same_builder_are_joined(self) -> None:
        found = self.cs('static void F(StringBuilder sb) { sb.Append("SELECT x"); sb.Append(" FROM ").Append(T()); Go(); }')
        self.assertEqual(found, ["SELECT x FROM <T()>"])

    def test_python_formats(self) -> None:
        text = 'Q = "SELECT x FROM %s WHERE a = %(n)d" % v\nR = "SELECT x FROM {t}".format(t=1)\nS = "SELECT " + ("a" if Q else "b") + " FROM t WHERE c = 1"\n'
        self.assertEqual(texts(read_py.read({"a.py": text})),
                         ["SELECT x FROM <%0> WHERE a = <n>", "SELECT x FROM {t}", "SELECT a FROM t WHERE c = 1", "SELECT b FROM t WHERE c = 1"])

    def test_python_imported_constant_and_sqlite(self) -> None:
        files = {"p/a.py": 'BASE = "SELECT x FROM t"\n', "p/b.py": 'from p.a import BASE\nQ = f"{BASE} WHERE a = 1"\n',
                 "p/c.py": 'import sqlite3\nQ = "SELECT x FROM t LIMIT 1"\n'}
        self.assertEqual(texts(read_py.read(files)), ["SELECT x FROM t", "SELECT x FROM t WHERE a = 1"])

    def test_script_batches_and_variables(self) -> None:
        program = read_sql.read({"a.sql": SCRIPT})
        self.assertEqual([sql.line for sql in program.found], [1, 3, 5])
        self.assertIn("SELECT cCode FROM [<Db>].dbo.T_Head;", texts(program)[1])

    def test_words(self) -> None:
        self.assertTrue(looks_sql(" WHERE a.b = 1"))
        self.assertFalse(looks_sql("请先 select 一行 from 表"))
        self.assertEqual(guards_of("IF COL_LENGTH('T_A', 'cNew') IS NULL AND OBJECT_ID(N'dbo.T_B') > 0"), {"T_A", "cNew", "T_B"})


if __name__ == "__main__":
    unittest.main()
