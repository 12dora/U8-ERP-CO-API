"""scripts/gen-compat-refs.py：仓库里的引用清单必须与重新生成的逐字节相同，抽取规则的正反例。"""

from __future__ import annotations

import importlib.util
import tempfile
import unittest
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[1] / "gen-compat-refs.py"
_SPEC = importlib.util.spec_from_file_location("gen_compat_refs", SCRIPT)
assert _SPEC is not None and _SPEC.loader is not None
gen = importlib.util.module_from_spec(_SPEC)
_SPEC.loader.exec_module(gen)


class RepoFileTest(unittest.TestCase):
    def test_committed_file_is_current(self) -> None:
        # 改了桥的 SQL 却没重新生成清单时在这里失败：运行 python3 scripts/gen-compat-refs.py。
        self.assertTrue(gen.OUT.is_file(), "缺少 co/bridge/res/compat-refs.txt")
        self.assertEqual(gen.OUT.read_bytes(), gen.render(gen.BRIDGE))

    def test_check_mode_passes(self) -> None:
        self.assertEqual(gen.main(["--check"]), 0)

    def test_file_shape(self) -> None:
        lines = gen.OUT.read_bytes().decode("ascii").split("\n")
        self.assertEqual(lines[-1], "")
        names = lines[:-1]
        self.assertEqual(names, sorted(names, key=str.lower))
        self.assertEqual(len({n.lower() for n in names}), len(names))
        self.assertIn("UA_Account", names)


class ExtractTest(unittest.TestCase):
    def test_cs_literals_skip_comments_and_chars(self) -> None:
        text = 'x = "SELECT a FROM dbo.Tbl_One"; // "Tbl_Comment"\n/* "Tbl_Block" */ c = \'"\'; v = @"[Tbl_Two]"""'
        chunks = gen.cs_literals(text)
        names = gen.identifiers(chunks)
        self.assertIn("Tbl_One", names)
        self.assertIn("Tbl_Two", names)
        self.assertNotIn("Tbl_Comment", names)
        self.assertNotIn("Tbl_Block", names)
        self.assertNotIn("SELECT", names)

    def test_identifier_rules(self) -> None:
        names = gen.identifiers(["UFSystem..UA_User u JOIN [Tbl_X] ON ab = 9xyz WHERE ISNULL(c_1, 0)=0"])
        self.assertEqual(names, {"UFSystem", "UA_User", "Tbl_X", "c_1"})

    def test_sql_comments_dropped(self) -> None:
        self.assertEqual(gen.identifiers([gen.sql_text("-- Tbl_A\n/* Tbl_B */ SELECT * FROM Tbl_C")]), {"Tbl_C"})

    def test_collect_dedupes_case(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            bridge = Path(tmp)
            (bridge / "src").mkdir()
            (bridge / "sql" / "m").mkdir(parents=True)
            (bridge / "src" / "A.cs").write_text('s = "FROM tbl_b JOIN Tbl_B JOIN Tbl_a";', encoding="utf-8")
            (bridge / "sql" / "m" / "x.sql").write_text("EXEC Proc_Z", encoding="utf-8")
            self.assertEqual(gen.collect(bridge), ["Proc_Z", "Tbl_a", "Tbl_B"])


if __name__ == "__main__":
    unittest.main()


class NotObjectTest(unittest.TestCase):
    """不可能是库对象的常量与别名不收。"""

    def test_skips_event_names_keys_dotted_and_kebab(self) -> None:
        text = (
            'AuditEvent.Write("log_pruned_evt", f); head["out_key"] = 1; x = "Aa.Bb.Cc_Prog";'
            ' y = "feat-name-key"; t = "Tbl_Kept";'
        )
        names = gen.identifiers(gen.cs_literals(text))
        self.assertEqual(names, {"Tbl_Kept"})

    def test_aliases_only_dropped(self) -> None:
        chunks = ["SELECT a.cCode AS out_alias, CONVERT(varchar(10), d, 23) impl_alias FROM Tbl_Main a", "impl_alias"]
        names = gen.identifiers(chunks)
        self.assertIn("Tbl_Main", names)
        self.assertNotIn("out_alias", names)
        self.assertNotIn("impl_alias", names)

    def test_alias_also_used_in_sql_is_kept(self) -> None:
        names = gen.identifiers(["SELECT x AS Tbl_Both FROM Tbl_Both"])
        self.assertIn("Tbl_Both", names)

    def test_sql_messages_removed_but_quoted_names_kept(self) -> None:
        text = gen.sql_text("SET @m = N'no such row word_inside'; IF OBJECT_ID('Tbl_Quoted') IS NULL RETURN;")
        names = gen.identifiers([text])
        self.assertIn("Tbl_Quoted", names)
        self.assertNotIn("word_inside", names)

    def test_selftest_sources_skipped(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            src = Path(tmp) / "src"
            src.mkdir()
            (Path(tmp) / "sql").mkdir()
            (src / "ThingSelfTest.cs").write_text('Expect("label_in_test");', encoding="utf-8")
            (src / "Thing.cs").write_text('q = "Tbl_Real";', encoding="utf-8")
            self.assertEqual(gen.collect(Path(tmp)), ["Tbl_Real"])
