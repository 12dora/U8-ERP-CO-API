"""scripts/gen-compat-refs.py：仓库里的引用清单必须与重新生成的逐字节相同，对象位置抽取规则的正反例。"""

from __future__ import annotations

import importlib.util
import sys
import tempfile
import unittest
from fnmatch import fnmatchcase
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[1] / "gen-compat-refs.py"
_SPEC = importlib.util.spec_from_file_location("gen_compat_refs", SCRIPT)
assert _SPEC is not None and _SPEC.loader is not None
gen = importlib.util.module_from_spec(_SPEC)
_SPEC.loader.exec_module(gen)
compat_registries = sys.modules["compat_registries"]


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
        self.assertIn("fitemss%", names)
        self.assertIn("%_extradefine", names)
        self.assertEqual(names, sorted(names, key=str.lower))
        self.assertEqual(len({n.lower() for n in names}), len(names))
        self.assertIn("UA_Account", names)
        lowered = {n.lower() for n in names}
        for dropped in ("IA_PerdealInventory", "Ia_PerDealWhDep"):  # 桥自己 DROP 的工作表不收
            self.assertNotIn(dropped.lower(), lowered)
        self.assertIn("ia_restoreaccount", lowered)  # 只建不删的持久表要留
        for wanted in ("GL_accvouch", "Ar_Detail", "rdrecords01", "dispatchlists", "UA_Account_Sub", "IA_sp_MonthAcc"):
            self.assertIn(wanted.lower(), {n.lower() for n in names})
        for column in ("ccode", "iperiod", "ino_id", "cInvCode", "dDate"):
            self.assertNotIn(column.lower(), {n.lower() for n in names})


# 已知的表名不在字符串常量里的拼接处（文件名: 个数）：「SQL 对象关键字结尾的常量」接 + 非常量或 .Append(非常量)，以及对象位置上的
# {0} 格式串占位符。表名在变量里（kind.HeadTable、spec.Detail 等），变量的值要么在别处的 SQL 里出现过，要么在登记处
# （scripts/compat_registries.py 的规则），要么是拼出来的名字并已由 compat-extra-objects.txt 的模式覆盖。某个文件的个数超过这里的值时 ConcatSitesTest 失败：评审新的拼接处，确认它的表名来源已被覆盖，
# 再更新这张表。个数减少只打印提示，不失败。
KNOWN_CONCAT_SITES = {
    # 账套维护：tempdb 临时表与目标库里桥自己的标记表（AccountSql.MarkerTable），都不是 U8 对象。
    "AccountHoldAuthStage.cs": 10, "AccountSql.cs": 1, "AccountSqlDbOps.cs": 7, "AccountSqlRead.cs": 3,
    # 往来明细表名是 Ar_Detail / Ap_Detail，单据表头是 SaleBillVouch / PurBillVouch，按应收 / 应付二选一的常量。
    "ArapVoucherFill.cs": 3, "ArapVoucherRedoCheck.cs": 6,
    # 一致性与画像：表体表、来源 / 目标对象来自 ListKinds 与画像登记的常量行。
    "SaleParitySql.cs": 1, "SaleParityProfileSql.cs": 3,
    # 设置指纹：表名来自 SettingsFingerprintParts 的 Table(...) 常量登记，经 Q() 加方括号。
    "SettingsFingerprintParts.cs": 1,
    # 保质期批次日期：结存表是 CurrentStock / InvPositionSum 两个常量。
    "StockLotKey.cs": 1,
    # 库存单据读取和新增用的空白 DOM：视图名来自 VoucherKind 常量。
    "StockDomLoad.cs": 3,
    "ArapAuditKm.cs": 2, "ArapAuditSql.cs": 5, "ArapAutoWriteoffSql.cs": 2, "ArapCoArch.cs": 1, "ArapCoSql.cs": 7,
    "ArapEdit.cs": 4, "ArapExGainSql.cs": 1, "ArapProcCancelSql.cs": 1, "ArapProcVoucherBack.cs": 4,
    "ArapTransferSql.cs": 6, "ArapUnwriteoffBill.cs": 1, "ArapUnwriteoffSql.cs": 1, "ArapVoucher.cs": 1,
    "ArapVoucherBack.cs": 7, "ArapVoucherDoc.cs": 1, "ArapVoucherDrop.cs": 2, "ArapVoucherNo.cs": 1,
    "ArapWriteoffSql.cs": 8, "ArcCusAddrRefs.cs": 1, "ArcCusRefs.cs": 1, "ArcExch.cs": 1, "ArcFa.cs": 1,
    "ArcGlRefs.cs": 1, "ArcPairEdit.cs": 3, "ArcPartnerBank.cs": 1, "ArcPartnerBankSql.cs": 6, "ArcPartnerRun.cs": 1,
    "ArcColType.cs": 1, "ArcProject.cs": 2, "ArcProjectCat.cs": 9, "ArcProjectDel.cs": 1, "ArcProjectSql.cs": 6, "ArcProjectWrite.cs": 1, "ArcRead.cs": 5,
    "ArcReadRo.cs": 2, "ArcReadRoPair.cs": 2, "ArcRefs.cs": 2, "ArcResolveSql.cs": 1, "BomStamp.cs": 1, "CoRows.cs": 1,
    "DryRunPreview.cs": 2, "EditMsg.cs": 1, "FaCardEdit.cs": 1, "FaCardSql.cs": 1, "GlUnpostCheck.cs": 1,
    "GlUnpostSql.cs": 5,
    # 关闭 / 打开：表头、表体表名来自 Kinds 登记表（kind.HeadTable / BodyTable），经 CoRows.Ident 校验。
    "VoucherClose.cs": 3,
    # U8 制单引擎：往来明细 / 发票明细表名为常量或应收应付二选一；暂存表名由桥按本实例标签生成或经白名单正则校验（ArapZdNorm.IsValidWbTable / IsValidTmpTable）；LockVouch 前缀为本桥账套库名。
    "ArapZdBack.cs": 11, "ArapZdDocsRoute.cs": 1, "ArapZdEngine.cs": 4, "ArapZdSweep.cs": 1,
    # 幂等台账查单据是否还在（IdemLedgerSql.DocExists）：表名、主键列来自 Kinds 登记表（kind.HeadTable / IdColumn），经 CoRows.Ident 校验。
    "IdemLedgerSql.cs": 1,
    # 跨月检查按主键读表头日期（DocMonthDates.ById）：表名、日期列、主键列来自 ListKinds 的常量行。
    "DocMonthDates.cs": 1,
    # 序列号单据历史：明细表、表头表名来自 ListSnSources.Stock 的常量行。
    "ListSnHistory.cs": 2,
    "ListSql.cs": 3, "ListStock.cs": 1, "MfgGen.cs": 2, "MfgGenDel.cs": 1, "MoUpdateRefs.cs": 1,
    "NotesRead.cs": 1, "NotesUndoSql.cs": 1, "OpeningsArap.cs": 2, "PeriodCloseChecks.cs": 8, "PeriodStockSql.cs": 2,
    "PermClass.cs": 2, "PermHook.cs": 1, "PermSql.cs": 1, "PuMoves.cs": 1, "PuSession.cs": 1, "PurchaseEdit.cs": 1,
    "QmDom.cs": 2, "QmEditLoad.cs": 1, "QmEditSaved.cs": 2, "QmOthDel.cs": 2, "QmRead.cs": 2, "QmRejOps.cs": 1,
    "QmRejSrc.cs": 4, "QmSql.cs": 1, "QmWfEdit.cs": 1, "RejSrc.cs": 2, "ReportsAcctCheckSql.cs": 4,
    "ReportsAcctIaSql.cs": 2, "ReportsArapWriteoffPageSql.cs": 2, "ReportsArapWriteoffSql.cs": 2, "ReportsAux.cs": 1,
    "ReportsCaInputsSql.cs": 1, "ReportsCashFlowSql.cs": 3, "ReportsCashierSql.cs": 1, "ReportsFinCashSql.cs": 1,
    "ReportsOpeningGl.cs": 1, "ReportsReadinessSql.cs": 3, "ReportsStockSql.cs": 2, "Rows.cs": 1,
    "SaleExtraDrop.cs": 6, "SaleExtraRead.cs": 4, "SaleInvoice.cs": 3, "SalePinsSave.cs": 4, "SavedVoucher.cs": 3,
    "SqlRead.cs": 4,
    "StockCall.cs": 1, "StockCallGen.cs": 1, "StockCo.cs": 2, "StockCoDown.cs": 3, "StockDom.cs": 1,
    "StockEditSrc.cs": 1, "StockEditSrcCheck.cs": 2, "StockEditSrcMat.cs": 1, "StockEditSrcSale.cs": 2, "StockGen.cs": 1, "StockGenSale.cs": 2,
    "StockMisc.cs": 4, "StockNewRows.cs": 1, "StockPosClearSql.cs": 3, "StockPosGuard.cs": 1, "StockSnRead.cs": 6,
    "StockSnSave.cs": 3, "UapRun.cs": 1, "UapTable.cs": 12,
    "VoucherAttach.cs": 2, "VoucherHeadFixDown.cs": 1, "VoucherScope.cs": 1, "VoucherSearchSql.cs": 1,
    "VoucherSoDefinesDown.cs": 2, "VoucherSoDefinesLinks.cs": 2, "VoucherViewSql.cs": 2, "WfSql.cs": 1,
    # 表名来自单据类型登记（Kinds、ListKinds、MfgSrcLock / PuSrcLock 的常量）、质检规格的视图常量，或本连接的临时表 #u8co_positions。
    "ListLineFilters.cs": 1, "ListSince.cs": 2, "ListSourceFilter.cs": 2, "QmMergeRead.cs": 1,
    "ReportsTraceMapStock.cs": 2, "SrcLock.cs": 1, "StockPosCheck.cs": 1, "StockPosTemp.cs": 9,
    "StockPurInRed.cs": 3, "ViewRead.cs": 1, "WorkflowGate.cs": 2,
}

def extras() -> list[tuple[str, str]]:
    return gen.extra_entries(gen.EXTRA_FILE.read_text(encoding="utf-8"))


class ExtraObjectsTest(unittest.TestCase):
    def test_extras_have_reasons_and_are_real(self) -> None:
        """每一项写了原因；名字（模式取 % 以外的部分）还以字符串常量出现在桥的源码里，找不到就是过期了。"""
        literals = set()
        for path in gen.cs_sources(gen.BRIDGE):
            literals.update(lit.lower() for lit in gen.cs_literals(path.read_text(encoding="utf-8-sig")))
        for name, reason in extras():
            self.assertTrue(reason, name + " 没有写原因")
            core = name.replace("%", "").lower()
            self.assertGreaterEqual(len(core), 3, name)
            self.assertTrue(gen._IDENT.match(core), name)
            found = core in literals if "%" in name else any(core in lit for lit in literals)
            self.assertTrue(found, name + " 在桥的源码里已找不到")

    def test_extras_are_listed_once_and_not_automatic(self) -> None:
        lowered = [name.lower() for name in gen.EXTRA_OBJECTS]
        self.assertEqual(len(lowered), len(set(lowered)), "清单有重复项")
        automatic = {name.lower() for name in gen.collect(gen.BRIDGE, ())}
        self.assertEqual([name for name in lowered if name in automatic], [], "能自动取到的名字不写进清单")

    def test_entry_format(self) -> None:
        text = "# 说明\n\nabc%   # 原因\nTbl_A\n"
        self.assertEqual(gen.extra_entries(text), [("abc%", "原因"), ("Tbl_A", "")])

    def test_collect_adds_extras(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            (Path(tmp) / "src").mkdir()
            (Path(tmp) / "sql").mkdir()
            (Path(tmp) / "src" / "A.cs").write_text('s = "SELECT 1 FROM Tbl_A";', encoding="utf-8")
            self.assertEqual(gen.collect(Path(tmp), ["Tbl_Extra", "tbl_a"]), ["Tbl_A", "Tbl_Extra"])

    def test_extras_reach_the_file(self) -> None:
        names = {n.lower() for n in gen.OUT.read_text(encoding="ascii").split("\n")}
        for name in gen.EXTRA_OBJECTS:
            self.assertIn(name.lower(), names)


class RegistryTest(unittest.TestCase):
    """登记处的裸常量按结构规则取。"""

    def test_every_rule_finds_names(self) -> None:
        toks = {path.name: gen.tokens(path.read_text(encoding="utf-8-sig")) for path in gen.cs_sources(gen.BRIDGE)}
        for rule in gen.RULES:
            found = [x for name, items in toks.items() if fnmatchcase(name, rule.files)
                     for x in compat_registries.names(rule, items)]
            self.assertTrue(found, "规则取不到任何名字，登记处的写法变了：" + rule.files + " " + rule.name)

    def test_rule_shapes(self) -> None:
        cases = (
            (("args", "Ro", (1,)), 'x = Ro("unit", "Tbl_A", "cCode"); y = Wrap(Ro("b", "Tbl_B", "c"));', ["Tbl_A", "Tbl_B"]),
            (("args", "Make", (1,)), 'Make("k", new string[] { "Tbl_A", "Tbl_B" }, 3)', ["Tbl_A", "Tbl_B"]),
            (("rows", "Refs", (0,)), 'string[][] Refs = new string[][] { new string[] { "Tbl_A", "Id" } }; int n = Refs.Length;',
             ["Tbl_A"]),
            (("rows", "Map", (1,)), 'Dictionary<string, string> Map = new Dictionary<string, string> { { "01", "Tbl_A" } };',
             ["Tbl_A"]),
            (("rows", "Allowed", ()), 'HashSet<string> Allowed = new HashSet<string>(Comparer) { "Tbl_A", "Tbl_B" };',
             ["Tbl_A", "Tbl_B"]),
            (("rows", r"\w+Rows", (1,)), 'static string[][] PuRows() { return new string[][] { new string[] { "k", "Tbl_A" } }; }'
             ' void F() { AddAll(map, PuRows()); if (x) { y = "no"; } }', ["Tbl_A"]),
            (("assigned", "HeadView|BodyView", ()), 's.HeadView = a ? "Tbl_A" : "Tbl_B"; if (s.BodyView == "no") { }'
             ' s.BodyView = kind == "x" ? "Tbl_C" : null;', ["Tbl_A", "Tbl_B", "Tbl_C"]),
        )
        for (kind, name, take), text, expected in cases:
            rule = compat_registries.Rule("*", kind, name, take)
            self.assertEqual(compat_registries.names(rule, gen.tokens(text)), expected, text)

    def test_flat_rows_take_by_step(self) -> None:
        text = 'string[] Refs = new string[] { "标题", "Tbl_A", "cCode", "标题", "Tbl_B", "cCode" };'
        rule = compat_registries.Rule("*", "rows", "Refs", (1,), 3)
        self.assertEqual(compat_registries.names(rule, gen.tokens(text)), ["Tbl_A", "Tbl_B"])

    def test_registry_and_private_sources_reach_the_list(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            (Path(tmp) / "src").mkdir()
            (Path(tmp) / "private").mkdir()
            (Path(tmp) / "sql").mkdir()
            (Path(tmp) / "src" / "Kinds.cs").write_text('Fill(k, "Tbl_Head", "ID", "cCode", "Tbl_Body", "ID");', encoding="utf-8")
            (Path(tmp) / "private" / "P.cs").write_text('q = "SELECT 1 FROM Tbl_Private";', encoding="utf-8")
            self.assertEqual(gen.collect(Path(tmp), ()), ["Tbl_Body", "Tbl_Head", "Tbl_Private"])


class ConcatSitesTest(unittest.TestCase):
    def test_detects_non_literal_operands(self) -> None:
        text = 's = "SELECT 1 FROM " + kind.HeadTable + " WHERE 1=1"; t = "SELECT 1 FROM " + "Tbl_A"; u = "a" + b; v = "JOIN " + Q(x);'
        self.assertEqual([snip.split()[0] for _, snip in gen.concat_sites(text)], ["kind.HeadTable", "Q(x);"])

    def test_detects_builder_chains(self) -> None:
        text = (
            'sb.Append(" FROM ").Append(k.Table).Append(" h");\n'
            'new StringBuilder("SELECT 1 JOIN ") // c\n  .Append(Q(x));\n'
            'sb.Append(" FROM ").Append("Tbl_A"); sb.Append(" WHERE ").Append(col);'
        )
        self.assertEqual([(line, snip.split(")")[0]) for line, snip in gen.concat_sites(text)], [(1, "k.Table"), (3, "Q(x")])

    def test_detects_format_placeholders(self) -> None:
        text = (
            's = string.Format("select * from {0} where ID=?", t);\n'
            'const string E = "select * from {0}_extradefine where ID=?";\n'
            'const string J = "SELECT 1 FROM [{1}] h " + "JOIN dbo.{2} r ON 1=1";'
        )
        self.assertEqual([line for line, _ in gen.concat_sites(text)], [1, 2, 3, 3])

    def test_database_prefix_placeholder_is_not_a_site(self) -> None:
        text = 's = " FROM {0}UAP_Report r JOIN {0}sys.columns c ON 1=1 JOIN {0}..Tbl_A a ON a.x={1} WHERE y={2}";'
        self.assertEqual(gen.concat_sites(text), [])

    def test_no_new_concatenation_sites(self) -> None:
        """某个文件的变量拼接处（表名不在字符串常量里）比 KNOWN_CONCAT_SITES 多时失败：核对表名来源，再更新那张表。"""
        found, report = {}, []
        for path in gen.cs_sources(gen.BRIDGE):
            sites = gen.concat_sites(path.read_text(encoding="utf-8-sig"))
            found[path.name] = len(sites)
            if len(sites) > KNOWN_CONCAT_SITES.get(path.name, 0):
                report.extend(path.name + ":" + str(line) + " " + snippet for line, snippet in sites)
        for name, known in KNOWN_CONCAT_SITES.items():
            if found.get(name, 0) < known:
                print("info: " + name + " 的拼接处从 " + str(known) + " 减到 " + str(found.get(name, 0)), file=sys.stderr)
        increased = {name: count for name, count in found.items() if count > KNOWN_CONCAT_SITES.get(name, 0)}
        self.assertEqual(increased, {}, "出现新的拼接处，请评审：\n" + "\n".join(report))


def objs(*chunks: str) -> set[str]:
    return gen.identifiers(list(chunks))


class ObjectPositionTest(unittest.TestCase):
    """对象位置里的名字收，列名、别名、CTE、临时表不收。"""

    def test_positions(self) -> None:
        sql = (
            "SELECT a.ccode, b.cInvCode AS ci, c.dDate FROM dbo.Tbl_A a WITH (NOLOCK) "
            "INNER JOIN [Tbl_B] b ON a.id = b.id LEFT OUTER JOIN UFSystem..Tbl_C c ON c.x = 1 "
            "CROSS APPLY dbo.fn_Apply(a.id) f WHERE a.ccode = ISNULL(b.iperiod, 0)"
        )
        self.assertEqual(objs(sql), {"Tbl_A", "Tbl_B", "Tbl_C", "fn_Apply"})

    def test_dml_and_exec(self) -> None:
        self.assertEqual(objs("INSERT INTO dbo.Tbl_I (ccode, dDate) VALUES (1, 2)"), {"Tbl_I"})
        self.assertEqual(objs("UPDATE dbo.Tbl_U SET ccode = 1 WHERE ino_id = 2"), {"Tbl_U"})
        self.assertEqual(objs("DELETE FROM Tbl_D WHERE ccode = 1"), {"Tbl_D"})
        self.assertEqual(objs("DELETE Tbl_E WHERE ccode = 1"), {"Tbl_E"})
        self.assertEqual(objs("MERGE INTO Tbl_M t USING Tbl_S s ON t.id = s.id"), {"Tbl_M", "Tbl_S"})
        self.assertEqual(objs("EXEC dbo.Proc_One @a = 1; EXECUTE Proc_Two; EXEC @r = [Proc_Three]"), {"Proc_One", "Proc_Two", "Proc_Three"})
        self.assertEqual(objs("TRUNCATE TABLE Tbl_T; DROP TABLE Tbl_Dr"), {"Tbl_T", "Tbl_Dr"})

    def test_bracketed_dml_targets(self) -> None:
        self.assertEqual(objs("UPDATE [Tbl_U] SET a = 1"), {"Tbl_U"})
        self.assertEqual(objs("UPDATE [dbo].[Tbl_U] SET a = 1 WHERE b = 2"), {"Tbl_U"})
        self.assertEqual(objs("DELETE [Tbl_E] WHERE a = 1"), {"Tbl_E"})
        self.assertEqual(objs("DELETE [dbo].[Tbl_E] WHERE a = 1"), {"Tbl_E"})
        self.assertEqual(objs("MERGE [Tbl_M] USING Tbl_S s ON s.id = 1"), {"Tbl_M", "Tbl_S"})
        self.assertEqual(objs("MERGE dbo.Tbl_M AS t USING Tbl_S s ON s.id = t.id"), {"Tbl_M", "Tbl_S"})
        self.assertEqual(objs("DELETE FROM [Tbl_D] WHERE a = 1; MERGE INTO [Tbl_I] USING [Tbl_J] j ON 1=1"),
                         {"Tbl_D", "Tbl_I", "Tbl_J"})
        self.assertEqual(objs("UPDATE [trg] SET a = 1 FROM Tbl_Real trg"), {"Tbl_Real"})
        self.assertEqual(objs("UPDATE #tmp SET a = 1; UPDATE @tv SET a = 1"), set())

    def test_object_id_and_function_calls(self) -> None:
        self.assertEqual(objs("IF OBJECT_ID(N'dbo.Tbl_O') IS NULL SELECT dbo.fn_Scalar(1), [dbo].[fn_Br](2)"), {"Tbl_O", "fn_Scalar", "fn_Br"})
        self.assertEqual(objs("IF OBJECT_ID('tempdb..#x') IS NOT NULL DROP TABLE #x"), set())

    def test_comma_list(self) -> None:
        self.assertEqual(objs("SELECT 1 FROM Tbl_A x, Tbl_B AS y WITH (NOLOCK), (SELECT 1 c FROM Tbl_C) d, Tbl_E WHERE 1=1"),
                         {"Tbl_A", "Tbl_B", "Tbl_C", "Tbl_E"})

    def test_not_objects(self) -> None:
        sql = (
            "WITH cte_One AS (SELECT 1 n), cte_Two (a) AS (SELECT 2) SELECT * FROM cte_One JOIN cte_Two ON 1=1 "
            "JOIN #tmp_x t ON 1=1 JOIN @tvar v ON 1=1 JOIN sys.objects o ON 1=1 "
            "JOIN INFORMATION_SCHEMA.COLUMNS c ON 1=1 JOIN (SELECT 1 q) AS derived_d ON 1=1 "
            "CROSS JOIN STRING_SPLIT(@s, ',') sp EXEC sp_executesql @s"
        )
        self.assertEqual(objs(sql), set())

    def test_cte_defined_in_another_chunk(self) -> None:
        self.assertEqual(objs(";WITH opt AS (SELECT 1 sv)", "SELECT 1 FROM Tbl_R a CROSS JOIN opt o"), {"Tbl_R"})

    def test_update_alias_is_not_an_object(self) -> None:
        self.assertEqual(objs("UPDATE trg SET a = 1 FROM Tbl_Real trg JOIN Tbl_Other o ON o.id = trg.id"), {"Tbl_Real", "Tbl_Other"})

    def test_plain_words_are_not_sql(self) -> None:
        self.assertEqual(objs("sale_order create update delete verify close", "purchase_settle create delete generate"), set())
        self.assertEqual(objs("Tbl_Bare", "ccode"), set())

    def test_placeholder_prefix(self) -> None:
        self.assertEqual(objs("select * from {0}UAP_Report where id=? and x in (select 1 from {0}_extradefine)"), {"UAP_Report"})

    def test_sql_comments_dropped(self) -> None:
        self.assertEqual(objs(gen.sql_text("-- FROM Tbl_A\n/* JOIN Tbl_B */ SELECT * FROM Tbl_C")), {"Tbl_C"})

    def test_sql_messages_removed(self) -> None:
        self.assertEqual(objs(gen.sql_text("SET @m = N'no rows from word_inside'; SELECT 1 FROM Tbl_K")), {"Tbl_K"})


def kept(*chunks: str) -> set[str]:
    """一个文件的 chunks 里去掉桥自己 DROP 的表之后剩下的对象名（不区分大小写的比较在 collect 里，这里按小写比）。"""
    drops = gen.dropped(list(chunks))
    return {name for name in objs(*chunks) if name.lower() not in drops}


class DroppedTableTest(unittest.TestCase):
    """桥自己 DROP TABLE 的表（U8 用自己的表结构重建）不收；只建不删的、临时表的 DROP 不影响。"""

    def test_drop_then_create_is_excluded(self) -> None:
        self.assertEqual(kept("DROP TABLE Tbl_W; CREATE TABLE Tbl_W (a int); INSERT INTO Tbl_W (a) VALUES (1)"), set())

    def test_drop_then_select_into_is_excluded(self) -> None:
        self.assertEqual(kept("DROP TABLE Tbl_W; SELECT cinvcode INTO Tbl_W FROM Tbl_Real"), {"Tbl_Real"})

    def test_drop_if_exists(self) -> None:
        self.assertEqual(kept("DROP TABLE IF EXISTS Tbl_W; SELECT 1 FROM Tbl_W"), set())

    def test_drop_comma_list(self) -> None:
        self.assertEqual(kept("DROP TABLE Tbl_A, Tbl_B ; SELECT 1 FROM Tbl_A a JOIN Tbl_B b ON 1=1 JOIN Tbl_C c ON 1=1"), {"Tbl_C"})
        self.assertEqual(kept("DROP TABLE IF EXISTS [Tbl_A],dbo.Tbl_B\nSELECT 1 FROM Tbl_A, Tbl_B, Tbl_C"), {"Tbl_C"})

    def test_drop_bracketed_and_qualified(self) -> None:
        self.assertEqual(kept("DROP TABLE [dbo].[Tbl_W]; SELECT 1 FROM Tbl_W"), set())
        self.assertEqual(kept("DROP TABLE dbo.Tbl_W; SELECT 1 FROM Tbl_W"), set())
        self.assertEqual(kept("IF OBJECT_ID(N'Tbl_W', N'U') IS NOT NULL DROP TABLE Tbl_W;"), set())

    def test_drop_temp_table_does_not_exclude_real_table(self) -> None:
        self.assertEqual(kept("DROP TABLE #t; SELECT 1 FROM t_Real JOIN Tbl_T ON 1=1"), {"t_Real", "Tbl_T"})
        self.assertEqual(gen.dropped(["DROP TABLE #tbl_t; DROP TABLE @tv"]), set())
        self.assertEqual(gen.dropped(["IF OBJECT_ID('tempdb..#x') IS NOT NULL DROP TABLE #x"]), set())

    def test_drop_by_concatenation_is_ignored(self) -> None:
        text = 'a = "DROP TABLE " + name; b = "SELECT 1 FROM Tbl_Real";'
        self.assertEqual(gen.dropped(gen.cs_literals(text)), set())
        self.assertEqual(kept(*gen.cs_literals(text)), {"Tbl_Real"})

    def test_create_only_table_stays(self) -> None:
        self.assertEqual(kept("IF OBJECT_ID(N'Tbl_Keep') IS NULL CREATE TABLE Tbl_Keep (a int); SELECT 1 FROM Tbl_Keep"), {"Tbl_Keep"})

    def test_drop_in_one_file_excludes_everywhere(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            bridge = Path(tmp)
            (bridge / "src").mkdir()
            (bridge / "sql").mkdir()
            (bridge / "src" / "A.cs").write_text('q = "SELECT 1 FROM Tbl_W JOIN Tbl_Keep ON 1=1";', encoding="utf-8")
            (bridge / "sql" / "x.sql").write_text("DROP TABLE Tbl_W;\nCREATE TABLE Tbl_W (a int);", encoding="utf-8")
            self.assertEqual(gen.collect(bridge, ()), ["Tbl_Keep"])

    def test_drop_in_cs_literal_excludes_sql_reference(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            bridge = Path(tmp)
            (bridge / "src").mkdir()
            (bridge / "sql").mkdir()
            (bridge / "src" / "A.cs").write_text('q = "DROP TABLE Tbl_W";', encoding="utf-8")
            (bridge / "sql" / "x.sql").write_text("SELECT 1 FROM Tbl_W JOIN Tbl_Keep ON 1=1", encoding="utf-8")
            self.assertEqual(gen.collect(bridge, ()), ["Tbl_Keep"])

    def test_drop_is_case_insensitive_and_applies_to_extras(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            bridge = Path(tmp)
            (bridge / "src").mkdir()
            (bridge / "sql").mkdir()
            (bridge / "sql" / "a.sql").write_text("drop table ia_tmp_x;", encoding="utf-8")
            (bridge / "sql" / "b.sql").write_text("SELECT 1 FROM IA_TMP_X JOIN Tbl_Keep ON 1=1", encoding="utf-8")
            self.assertEqual(gen.collect(bridge, ()), ["Tbl_Keep"])
            self.assertEqual(gen.collect(bridge, ["IA_Tmp_X", "Tbl_Extra"]), ["Tbl_Extra", "Tbl_Keep"])

    def test_selftest_drops_are_not_scanned(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            bridge = Path(tmp)
            (bridge / "src").mkdir()
            (bridge / "sql").mkdir()
            (bridge / "src" / "ThingSelfTest.cs").write_text('Expect("DROP TABLE Tbl_Real");', encoding="utf-8")
            (bridge / "src" / "Thing.cs").write_text('q = "SELECT 1 FROM Tbl_Real";', encoding="utf-8")
            self.assertEqual(gen.collect(bridge, ()), ["Tbl_Real"])


class CsLiteralTest(unittest.TestCase):
    def test_skip_comments_and_chars(self) -> None:
        text = 'x = "SELECT a FROM dbo.Tbl_One"; // "FROM Tbl_Comment"\n/* "FROM Tbl_Block" */ c = \'"\'; v = @"FROM [Tbl_Two]"""'
        self.assertEqual(objs(*gen.cs_literals(text)), {"Tbl_One", "Tbl_Two"})

    def test_adjacent_literals_are_joined(self) -> None:
        text = 's = "SELECT a FROM " // c\n + "GL_accvouch v " + @"JOIN " + "Ar_Detail d ON 1=1";'
        self.assertEqual(gen.cs_literals(text), ["SELECT a FROM GL_accvouch v JOIN Ar_Detail d ON 1=1"])
        self.assertEqual(objs(*gen.cs_literals(text)), {"GL_accvouch", "Ar_Detail"})

    def test_ternary_table_name(self) -> None:
        text = 's = " INNER JOIN " + (many ? "Tbl_Many" : "Tbl_One") + " s ON 1=1";'
        self.assertEqual(objs(*gen.cs_literals(text)), {"Tbl_Many", "Tbl_One"})

    def test_lone_constants_are_not_objects(self) -> None:
        text = 'AuditEvent.Write("log_pruned_evt", f); head["out_key"] = 1; x = "Aa.Bb.Cc_Prog"; y = "feat-name-key";'
        self.assertEqual(objs(*gen.cs_literals(text)), set())

    def test_collect_dedupes_case(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            bridge = Path(tmp)
            (bridge / "src").mkdir()
            (bridge / "sql" / "m").mkdir(parents=True)
            (bridge / "src" / "A.cs").write_text('s = "FROM tbl_b JOIN Tbl_B JOIN Tbl_a";', encoding="utf-8")
            (bridge / "sql" / "m" / "x.sql").write_text("EXEC Proc_Z", encoding="utf-8")
            self.assertEqual(gen.collect(bridge, ()), ["Proc_Z", "Tbl_a", "Tbl_B"])

    def test_cte_exclusion_is_per_file(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            bridge = Path(tmp)
            (bridge / "src").mkdir()
            (bridge / "sql").mkdir()
            (bridge / "src" / "A.cs").write_text('a = ";WITH Tbl_Same AS (SELECT 1 n)"; b = "SELECT 1 FROM Tbl_Same";', encoding="utf-8")
            (bridge / "src" / "B.cs").write_text('q = "SELECT 1 FROM Tbl_Other";', encoding="utf-8")
            (bridge / "sql" / "x.sql").write_text("WITH Tbl_Other AS (SELECT 1 n) SELECT * FROM Tbl_Other", encoding="utf-8")
            self.assertEqual(gen.collect(bridge, ()), ["Tbl_Other"])
            (bridge / "src" / "C.cs").write_text('q = "SELECT 1 FROM Tbl_Same";', encoding="utf-8")
            self.assertEqual(gen.collect(bridge, ()), ["Tbl_Other", "Tbl_Same"])

    def test_selftest_sources_skipped(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            src = Path(tmp) / "src"
            src.mkdir()
            (Path(tmp) / "sql").mkdir()
            (src / "ThingSelfTest.cs").write_text('Expect("FROM label_in_test");', encoding="utf-8")
            (src / "Thing.cs").write_text('q = "SELECT 1 FROM Tbl_Real";', encoding="utf-8")
            self.assertEqual(gen.collect(Path(tmp), ()), ["Tbl_Real"])


if __name__ == "__main__":
    unittest.main()
