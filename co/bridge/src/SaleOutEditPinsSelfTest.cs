using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的销售出库单修改表头扩展自定义项 chdefineN（rdrecord32_extradefine）：
    // 编号族与修改名单（SalePins.HeadEditExtra、StockEditSrc.MetaAllowed）、从表头拆出（键名不分大小写）、只收来源发货单、
    // 只有空值时 400、补写 SQL 形状（主键 ID）、数值回读按数值比、已审核 / 已记账 409、load 合并的扩展表。不连库。
    internal static class SaleOutEditPinsSelfTest
    {
        public static void Run()
        {
            CheckCatalog();
            CheckSplit();
            CheckSplitRefused();
            CheckSource();
            CheckEmptyOnly();
            CheckSettleSql();
            CheckCompare();
            CheckFloatValues();
            CheckDone();
            CheckLoadTable();
            CheckOutHeadDefines();
            CheckTryFitExtra();
            CheckHeadCustomOnly();
        }

        static void CheckCatalog()
        {
            CheckHeadCatalog();
            CheckBodyCatalog();
            CheckMetaCatalog();
        }

        static void CheckHeadCatalog()
        {
            string[] row = SalePins.Find(SalePins.SaleOut, true, "chdefine5");
            Expect("family", row != null && row[3] == "rdrecord32_extradefine" && row[4] == "chdefine5" && row[5] == "A");
            Expect("key", SalePins.KeyOf("rdrecord32_extradefine") == "ID");
            Expect("head edit", SalePins.HeadEditExtra(SalePins.SaleOut, "CHDEFINE8")
                && SalePins.HeadEditExtra(SalePins.Dispatch, "chdefine1"));
            Expect("head edit refused", !SalePins.HeadEditExtra(SalePins.SaleOut, "chdefine05")
                && !SalePins.HeadEditExtra(SalePins.SaleOut, "chdefine100") && !SalePins.HeadEditExtra(SalePins.Invoice, "chdefine1"));
            Expect("base defines", SalePins.BaseColumns(SalePins.SaleOut, true).Count == 16);
        }

        static void CheckBodyCatalog()
        {
            string[] bodyRow = SalePins.Find(SalePins.SaleOut, false, "cbdefine5");
            Expect("line family", bodyRow != null && bodyRow[3] == "rdrecords32_extradefine" && bodyRow[4] == "cbdefine5" && bodyRow[5] == "A");
            Expect("line key", SalePins.KeyOf("rdrecords32_extradefine") == "AutoID");
            Expect("line edit", SalePins.LineEditExtra(SalePins.SaleOut, "CBDEFINE5"));
            Expect("line edit refused", !SalePins.LineEditExtra(SalePins.SaleOut, "cbdefine05")
                && !SalePins.LineEditExtra(SalePins.Dispatch, "cbdefine1"));
        }

        static void CheckMetaCatalog()
        {
            VoucherKind so = Kinds.Find("sale_out");
            Expect("meta head", StockEditSrc.MetaAllowed(so, true, "chdefine5") && StockEditSrc.MetaAllowed(so, true, "chdefine99"));
            Expect("meta body", StockEditSrc.MetaAllowed(so, false, "cbdefine5") && StockEditSrc.MetaAllowed(so, false, "cbdefine99"));
            Expect("meta refused", !StockEditSrc.MetaAllowed(so, false, "chdefine5")
                && !StockEditSrc.MetaAllowed(Kinds.Find("product_in"), true, "chdefine5")
                && !StockEditSrc.MetaAllowed(Kinds.Find("product_in"), false, "cbdefine5"));
        }

        static void CheckSplit()
        {
            Dictionary<string, object> head = Map("cmemo", "文本A", "CHDEFINE5", 1234.5m, "chdefine8", "1220");
            Dictionary<string, object> extra = SaleEditMore.SplitExtra(Kinds.Find("sale_out"), head, null);
            Expect("split extra", extra.Count == 2 && extra.ContainsKey("chdefine5") && extra.ContainsKey("chdefine8"));
            Expect("split head", head.Count == 1 && head.ContainsKey("cmemo"));
            SalePins pins = SalePins.Collect(SalePins.SaleOut, extra, null, false);
            SalePin five = Pin(pins, "head.chdefine5");
            Expect("collect", pins.Items.Count == 2 && five != null && five.Value == "1234.5");
            Expect("collect target", five.Table == "rdrecord32_extradefine" && five.KeyColumn == "ID" && five.Explicit);
            Dictionary<string, object> other = Map("chdefine5", 1m);
            Expect("split other kind", SaleEditMore.SplitExtra(Kinds.Find("purchase_in"), other, null).Count == 0 && other.Count == 1);
        }

        // 不分大小写重复的键（含一个为空）400「字段重复」；布尔值 400（同 API）。
        static void CheckSplitRefused()
        {
            VoucherKind so = Kinds.Find("sale_out");
            BridgeException dup = Catch(delegate { SaleEditMore.SplitExtra(so, Map("CHDEFINE5", "", "chdefine5", 100m), null); });
            Expect("dup refused", dup != null && dup.Status == 400 && dup.Field == "head.chdefine5"
                && dup.Message.StartsWith("字段重复", StringComparison.Ordinal));
            BridgeException flag = Catch(delegate { SaleEditMore.SplitExtra(so, Map("chdefine6", true), null); });
            Expect("bool refused", flag != null && flag.Status == 400 && flag.Field == "head.chdefine6");
        }

        static void CheckSource()
        {
            StockEditSrc.RefuseStockExtra("发货单", Map("chdefine5", 1m));
            StockEditSrc.RefuseStockExtra("库存", new Dictionary<string, object>());
            BridgeException got = Catch(delegate { StockEditSrc.RefuseStockExtra("库存", Map("CHDEFINE6", 1m)); });
            Expect("stock source refused", got != null && got.Status == 400 && got.Field == "head.chdefine6");
        }

        // 只有空值、没有别的修改：400「没有要修改的内容」；另有表头字段或表体行时不收集、不报错。全是空值时不连库。
        static void CheckEmptyOnly()
        {
            Dictionary<string, object> empty = Map("chdefine5", "", "chdefine6", "  ");
            BridgeException got = Catch(delegate { SalePins.ForHeadEdit(null, SalePins.SaleOut, 31, empty, false); });
            Expect("empty only refused", got != null && got.Status == 400 && got.Message == "没有要修改的内容");
            Expect("empty with other", SalePins.ForHeadEdit(null, SalePins.SaleOut, 31, empty, true) == null);
            Expect("none with other", SalePins.ForHeadEdit(null, SalePins.SaleOut, 31, new Dictionary<string, object>(), true) == null);
        }

        static void CheckSettleSql()
        {
            SalePin pin = Pin(SalePins.Collect(SalePins.SaleOut, Map("chdefine7", 2468.5m), null, false), "head.chdefine7");
            pin.Key = 31;
            pin.Col = Col("number", "decimal");
            Expect("write sql", SalePins.WriteSql(pin) == "IF EXISTS (SELECT 1 FROM [rdrecord32_extradefine] WHERE [ID]=?) "
                + "UPDATE [rdrecord32_extradefine] SET [chdefine7]=? WHERE [ID]=? "
                + "ELSE INSERT INTO [rdrecord32_extradefine] ([ID], [chdefine7]) VALUES (?, ?)");
            object[] args = SalePins.WriteArgs(pin);
            Expect("write args", args.Length == 5 && (int)args[0] == 31 && (string)args[1] == "2468.5" && (int)args[2] == 31
                && (int)args[3] == 31 && (string)args[4] == "2468.5");
            Expect("read sql", SalePins.ReadSql(pin) == "SELECT [chdefine7] AS v FROM [rdrecord32_extradefine] WHERE [ID]=?");
        }

        // 数值列按数值比（1234.50 与 1234.5 相同）；文本列去空白后比。
        static void CheckCompare()
        {
            Expect("number same", SalePins.Same("number", "1234.50", "1234.5") && SalePins.Same("number", "10", "10.000000"));
            Expect("number differs", !SalePins.Same("number", "1234.5", "1234.4"));
            Expect("negative", SalePins.Same("number", "-10.5", "-10.50") && !SalePins.Same("number", "-10.5", "10.5"));
            Expect("float clean", SaleExtraRead.Clean("1224.3499999999999", "float") == "1224.35"
                && SaleExtraRead.Clean("-10.5", "float") == "-10.5");
            Expect("float same", SalePins.Same("number", SaleExtraRead.Clean("1224.35", "float"),
                SaleExtraRead.Clean("1224.3499999999999", "float")));
            Expect("text same", SalePins.Same("text", " 1220 ", "1220") && !SalePins.Same("text", "1220.0", "1220"));
        }

        // float 列：负数照收；NaN、Infinity 文本保存前 400（JSON 里的 NaN / inf 由 API 和 JSON 解析拒绝）。
        static void CheckFloatValues()
        {
            SalePin neg = Pin(SalePins.Collect(SalePins.SaleOut, Map("chdefine6", -10.5m), null, false), "head.chdefine6");
            neg.Col = Col("number", "float");
            SalePins.CheckValue(neg);
            string[] bad = new string[] { "NaN", "Infinity", "-Infinity" };
            for (int i = 0; i < bad.Length; i++)
            {
                SalePin pin = Pin(SalePins.Collect(SalePins.SaleOut, Map("chdefine6", bad[i]), null, false), "head.chdefine6");
                pin.Col = Col("number", "float");
                BridgeException got = Catch(delegate { SalePins.CheckValue(pin); });
                Expect("refused " + bad[i], got != null && got.Status == 400 && got.Field == "head.chdefine6");
            }
        }

        static void CheckDone()
        {
            VoucherKind so = Kinds.Find("sale_out");
            StockEditSrc.RefuseDone(so, Map("cHandler", "", "cbaccounter", null));
            BridgeException audited = Catch(delegate { StockEditSrc.RefuseDone(so, Map("chandler", "demo")); });
            Expect("audited refused", audited != null && audited.Status == 409 && audited.Code == "state_mismatch");
            BridgeException booked = Catch(delegate { StockEditSrc.RefuseDone(so, Map("cbaccounter", "demo")); });
            Expect("booked refused", booked != null && booked.Status == 409);
        }

        static void CheckLoadTable()
        {
            string[] t = SaleExtraRead.FindName("sale_out");
            Expect("load table", t != null && t[1] == "rdrecord32_extradefine" && t[2] == "ID" && t[4] == "rdrecords32_extradefine"
                && t[5] == "AutoID" && t[6] == "ID");
            Dictionary<string, object> head = Map("ccode", "DEMO-001");
            SaleExtraRead.MergeRow(head, Map("ID", 31, "chdefine5", "1234.5", "chdefine6", null), "ID", true);
            Expect("load merge", head.Count == 3 && (string)head["chdefine5"] == "1234.5" && !head.ContainsKey("ID")
                && head.ContainsKey("chdefine6"));
        }

        // V-2：rdrecord32.cDefine1–16 走 SalePins 按列类型（日期 / 数值 / 文本）校验与回读。
        static void CheckOutHeadDefines()
        {
            string[] def6 = SalePins.Find(SalePins.SaleOut, true, "cdefine6");
            Expect("def6 family", def6 != null && def6[3] == "rdrecord32" && def6[4] == "cDefine6" && def6[5] == "A");
            Expect("def6 not extra", !SalePins.HeadEditExtra(SalePins.SaleOut, "cdefine6"));
            SalePin pDate = Pin(SalePins.Collect(SalePins.SaleOut, Map("cDefine6", "2026-12-16"), null, false), "head.cdefine6");
            pDate.Col = Col("date", "datetime");
            SalePins.CheckValue(pDate);
            Expect("def6 date same", SalePins.Same("date", pDate.Value, "2026-12-16 00:00:00"));
            SalePin pNum = Pin(SalePins.Collect(SalePins.SaleOut, Map("cDefine7", "7.50"), null, false), "head.cdefine7");
            pNum.Col = Col("number", "float");
            SalePins.CheckValue(pNum);
            Expect("def7 canonical", pNum.Value == "7.5" && SalePins.Same("number", pNum.Value, "7.50"));
            SalePin badDate = Pin(SalePins.Collect(SalePins.SaleOut, Map("cDefine6", "not-a-date"), null, false), "head.cdefine6");
            badDate.Col = Col("date", "datetime");
            BridgeException err = Catch(delegate { SalePins.CheckValue(badDate); });
            Expect("def6 bad date", err != null && err.Status == 400 && err.Field == "head.cdefine6");
        }

        // V-3：销售出库生单复制来源发货行 cbdefineN 前按类型、长度与范围核对，不兼容时跳过不报错。
        static void CheckTryFitExtra()
        {
            string fitted;
            string reason;
            SaleCol srcText = ColLen("text", "nvarchar", 120);
            SaleCol dstShort = ColLen("text", "nvarchar", 5);
            Expect("text fits", StockGen.TryFitExtra("cbdefine5", srcText, dstShort, "ABCDE", out fitted, out reason) && fitted == "ABCDE");
            Expect("text too long", !StockGen.TryFitExtra("cbdefine5", srcText, dstShort, "ABCDEF", out fitted, out reason) && reason.Length > 0);
            SaleCol dstInt = Col("number", "int");
            Expect("kind mismatch", !StockGen.TryFitExtra("cbdefine5", srcText, dstInt, "123", out fitted, out reason) && reason.Length > 0);
            SaleCol srcFloat = Col("number", "float");
            Expect("float frac to int", !StockGen.TryFitExtra("cbdefine6", srcFloat, dstInt, "7.5", out fitted, out reason) && reason.Length > 0);
            Expect("float whole to int", StockGen.TryFitExtra("cbdefine6", srcFloat, dstInt, "7.0", out fitted, out reason) && fitted == "7");
            SaleCol srcDate = Col("date", "datetime2");
            SaleCol dstDate = Col("date", "datetime");
            Expect("date out of range", !StockGen.TryFitExtra("cbdefine8", srcDate, dstDate, "1700-01-01", out fitted, out reason) && reason.Length > 0);
            Expect("date fits", StockGen.TryFitExtra("cbdefine8", srcDate, dstDate, "2026-12-16 00:00:00", out fitted, out reason) && fitted == "2026-12-16");
        }

        // 仅表头自定义项（cdefine1–16 / chdefineN）修改判定：已有下游销售发票时只对这类放行，其他任何字段、行或复合操作一律 false。
        static void CheckHeadCustomOnly()
        {
            VoucherKind so = Kinds.Find("sale_out");
            Dictionary<string, object> empty = new Dictionary<string, object>();
            object[] noLines = new object[0];
            object[] oneLine = new object[] { Map("op", "update", "line_id", 1, "iquantity", 1) };
            Expect("hco chdefine only", StockEditSrc.HeadCustomOnly(so, empty, noLines, Map("chdefine9", "A"), false));
            Expect("hco cdefine only", StockEditSrc.HeadCustomOnly(so, Map("CDEFINE1", "A", "cdefine16", "2"), noLines, empty, false));
            Expect("hco mixed custom", StockEditSrc.HeadCustomOnly(so, Map("cdefine1", "A"), noLines, Map("chdefine9", "B"), false));
            Expect("hco cmemo refused", !StockEditSrc.HeadCustomOnly(so, Map("cmemo", "M"), noLines, Map("chdefine9", "B"), false));
            Expect("hco ddate refused", !StockEditSrc.HeadCustomOnly(so, Map("ddate", "2026-12-16"), noLines, empty, false));
            Expect("hco cwhcode refused", !StockEditSrc.HeadCustomOnly(so, Map("cwhcode", "W01"), noLines, empty, false));
            Expect("hco bad cdefine", !StockEditSrc.HeadCustomOnly(so, Map("cdefine01", "A"), noLines, empty, false));
            Expect("hco cdefine17", !StockEditSrc.HeadCustomOnly(so, Map("cdefine17", "A"), noLines, empty, false));
            Expect("hco lines refused", !StockEditSrc.HeadCustomOnly(so, empty, oneLine, Map("chdefine9", "B"), false));
            Expect("hco blocked ops", !StockEditSrc.HeadCustomOnly(so, empty, noLines, Map("chdefine9", "B"), true));
            Expect("hco empty refused", !StockEditSrc.HeadCustomOnly(so, empty, noLines, empty, false));
            Expect("hco other kind", !StockEditSrc.HeadCustomOnly(Kinds.Find("purchase_in"), Map("cdefine1", "A"), noLines, empty, false));
        }

        static SaleCol ColLen(string kind, string type, int len)
        {
            SaleCol col = Col(kind, type);
            col.Len = len;
            return col;
        }

        delegate void Act();

        static BridgeException Catch(Act act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                return ex;
            }
            return null;
        }

        static SaleCol Col(string kind, string type)
        {
            SaleCol col = new SaleCol();
            col.Kind = kind;
            col.Type = type;
            return col;
        }

        static Dictionary<string, object> Map(params object[] pairs)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                map[(string)pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        static SalePin Pin(SalePins pins, string path)
        {
            for (int i = 0; i < pins.Items.Count; i++)
            {
                if (pins.Items[i].Path == path)
                {
                    return pins.Items[i];
                }
            }
            return null;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("sale_out_edit_pins " + name);
            }
        }
    }
}
