using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的发货单修改表头扩展自定义项 chdefineN（DispatchList_extradefine）：修改名单（SaleEditMore.MetaAllowed）、
    // 从表头拆出（不进 DOM，变更不收）、只有空值时 400、收集（空串、null 同生单等于没给）、补写 SQL 形状与按列宽校验。不连库。
    internal static class SaleDispEditPinsSelfTest
    {
        public static void Run()
        {
            CheckAllowed();
            CheckRefused();
            CheckSplit();
            CheckSplitChange();
            CheckEmptyOnly();
            CheckCollect();
            CheckSql();
            CheckWidth();
            CheckLineUnit();
        }

        static void CheckAllowed()
        {
            VoucherKind dl = Kinds.Find("dispatch");
            string[] ok = new string[] { "chdefine1", "chdefine4", "chdefine12", "chdefine99", "cdefine16", "cshipaddress" };
            for (int i = 0; i < ok.Length; i++)
            {
                Expect("allowed " + ok[i], SaleEditMore.MetaAllowed(dl, true, ok[i]));
            }
            Expect("allowed upper", SaleEditMore.MetaAllowed(dl, true, "CHDEFINE2"));
        }

        // 编号 0、前导零、超过 99、表体、退货单与销售发票的表头都不收。
        static void CheckRefused()
        {
            VoucherKind dl = Kinds.Find("dispatch");
            string[] bad = new string[] { "chdefine0", "chdefine07", "chdefine100", "chdefinen", "chdefine" };
            for (int i = 0; i < bad.Length; i++)
            {
                Expect("refused " + bad[i], !SaleEditMore.MetaAllowed(dl, true, bad[i]));
            }
            Expect("refused line", !SaleEditMore.MetaAllowed(dl, false, "chdefine1"));
            Expect("refused return", !SaleEditMore.MetaAllowed(Kinds.Find("sale_return"), true, "chdefine1"));
            Expect("refused invoice", !SaleEditMore.MetaAllowed(Kinds.Find("sale_invoice"), true, "chdefine1"));
        }

        static void CheckSplit()
        {
            Dictionary<string, object> clean = Map("cmemo", "文本A", "chdefine1", "DEMO-001", "chdefine4", 2m);
            Dictionary<string, object> extra = SaleEditMore.SplitExtra(Kinds.Find("dispatch"), clean, null);
            Expect("split extra", extra.Count == 2 && (string)extra["chdefine1"] == "DEMO-001" && (decimal)extra["chdefine4"] == 2m);
            Expect("split head", clean.Count == 1 && clean.ContainsKey("cmemo"));
            Dictionary<string, object> plain = Map("cmemo", "文本B", "cdefine3", "文本A", "ddate", "2026-01-15");
            Expect("split none", SaleEditMore.SplitExtra(Kinds.Find("dispatch"), plain, null).Count == 0 && plain.Count == 3);
            Dictionary<string, object> ret = Map("chdefine1", "文本A");
            Expect("split return", SaleEditMore.SplitExtra(Kinds.Find("sale_return"), ret, null).Count == 0 && ret.Count == 1);
        }

        // 变更（已审核发货单）同样收表头扩展自定义项 chdefineN（同修改）。
        static void CheckSplitChange()
        {
            Dictionary<string, object> clean = Map("cmemo", "文本B", "chdefine2", "文本A", "chdefine3", "");
            Dictionary<string, object> extra = SaleEditMore.SplitExtra(Kinds.Find("dispatch"), clean, new ChangeAsk());
            Expect("change split extra", extra.Count == 2 && (string)extra["chdefine2"] == "文本A" && (string)extra["chdefine3"] == "");
            Expect("change split head", clean.Count == 1 && clean.ContainsKey("cmemo"));
        }

        // 只给空值的扩展自定义项、没有别的修改：400「没有要修改的内容」；另有表头字段或表体行时不收集、不报错。
        // 全是空值时 SalePins.Check 不查列目录，不连库。
        static void CheckEmptyOnly()
        {
            SaleEditPlan plan = Plan();
            BridgeException got = null;
            try
            {
                SaleEditMore.PinsOf(null, plan, Map("chdefine1", "", "chdefine2", "  "), 0);
            }
            catch (BridgeException ex)
            {
                got = ex;
            }
            Expect("empty only refused", got != null && got.Status == 400 && got.Message == "没有要修改的内容");
            Expect("empty with lines", SaleEditMore.PinsOf(null, plan, Map("chdefine1", ""), 1) == null);
            plan.Head["cmemo"] = "文本A";
            Expect("empty with head", SaleEditMore.PinsOf(null, plan, Map("chdefine1", ""), 0) == null);
        }

        static SaleEditPlan Plan()
        {
            SaleEditPlan plan = new SaleEditPlan();
            plan.Kind = Kinds.Find("dispatch");
            plan.Id = 31;
            plan.Head = new Dictionary<string, string>();
            return plan;
        }

        // 空串、只有空白、null 同生单：不收集（不写、不清空）；数值按不变文化转文本。
        static void CheckCollect()
        {
            Dictionary<string, object> head = Map("chdefine1", " 文本A ", "chdefine2", "", "chdefine3", null);
            head["chdefine4"] = 1.5m;
            head["chdefine5"] = "  ";
            SalePins pins = SalePins.Collect(SalePins.Dispatch, head, null, false);
            Expect("collect count", pins.Items.Count == 2);
            SalePin one = Pin(pins, "head.chdefine1");
            Expect("collect text", one != null && one.Value == "文本A");
            Expect("collect target", one.Table == "DispatchList_extradefine" && one.Column == "chdefine1"
                && one.KeyColumn == "DLID");
            Expect("collect head pin", one.Line == -1 && one.Extra && one.Explicit);
            SalePin four = Pin(pins, "head.chdefine4");
            Expect("collect number", four != null && four.Value == "1.5");
            Expect("collect skip", Pin(pins, "head.chdefine2") == null && Pin(pins, "head.chdefine3") == null
                && Pin(pins, "head.chdefine5") == null);
        }

        static void CheckSql()
        {
            SalePin pin = Pin(SalePins.Collect(SalePins.Dispatch, Map("chdefine2", "文本B"), null, false), "head.chdefine2");
            pin.Key = 31;
            pin.Col = Col("text", 120, "nvarchar");
            Expect("write sql", SalePins.WriteSql(pin) == "IF EXISTS (SELECT 1 FROM [DispatchList_extradefine] WHERE [DLID]=?) "
                + "UPDATE [DispatchList_extradefine] SET [chdefine2]=? WHERE [DLID]=? "
                + "ELSE INSERT INTO [DispatchList_extradefine] ([DLID], [chdefine2]) VALUES (?, ?)");
            object[] args = SalePins.WriteArgs(pin);
            Expect("write args", args.Length == 5 && (int)args[0] == 31 && (string)args[1] == "文本B" && (int)args[2] == 31
                && (int)args[3] == 31 && (string)args[4] == "文本B");
            Expect("read sql", SalePins.ReadSql(pin) == "SELECT [chdefine2] AS v FROM [DispatchList_extradefine] WHERE [DLID]=?");
        }

        // 列宽按账套列目录：超长 400，field 指向该键。
        static void CheckWidth()
        {
            SalePin pin = Pin(SalePins.Collect(SalePins.Dispatch, Map("chdefine1", "DEMO-001"), null, false), "head.chdefine1");
            pin.Col = Col("text", 4, "varchar");
            BridgeException got = null;
            try
            {
                SalePins.CheckValue(pin);
            }
            catch (BridgeException ex)
            {
                got = ex;
            }
            Expect("width refused", got != null && got.Status == 400 && got.Field == "head.chdefine1");
            pin.Col = Col("text", 8, "varchar");
            SalePins.CheckValue(pin);
        }

        // 发货单修改表体 cunitid：白名单、收集（op=update 带 LineId，op=add 绑定 SavedLineId，空串与删行跳过）。
        static void CheckLineUnit()
        {
            VoucherKind dl = Kinds.Find("dispatch");
            Expect("unit allowed disp", SaleEditMore.MetaAllowed(dl, false, "cunitid") && SaleEditMore.MetaAllowed(dl, false, "CUNITID"));
            Expect("unit refused ret", !SaleEditMore.MetaAllowed(Kinds.Find("sale_return"), false, "cunitid"));
            Expect("unit refused inv", !SaleEditMore.MetaAllowed(Kinds.Find("sale_invoice"), false, "cunitid"));
            List<SaleEditRow> rows = new List<SaleEditRow>();
            SaleEditRow upd = new SaleEditRow();
            upd.At = 0;
            upd.LineId = 501;
            upd.Inv = "A01";
            upd.Fields = new Dictionary<string, string>();
            upd.Fields["cunitid"] = "U02";
            SaleEditRow add = new SaleEditRow();
            add.At = 1;
            add.Added = true;
            add.Inv = "A02";
            add.Fields = new Dictionary<string, string>();
            add.Fields["cunitid"] = "U03";
            SaleEditRow empty = new SaleEditRow();
            empty.At = 2;
            empty.LineId = 502;
            empty.Fields = new Dictionary<string, string>();
            empty.Fields["cunitid"] = " ";
            SaleEditRow del = new SaleEditRow();
            del.At = 3;
            del.Deleted = true;
            del.Fields = new Dictionary<string, string>();
            del.Fields["cunitid"] = "U04";
            rows.Add(upd);
            rows.Add(add);
            rows.Add(empty);
            rows.Add(del);
            SalePins pins = SalePins.CollectDispatchEditLines(31, rows);
            Expect("edit unit count", pins.Items.Count == 2);
            Expect("edit unit upd", pins.Items[0].Path == "lines.0.cunitid" && pins.Items[0].Key == 501
                && pins.Items[0].Inv == "A01" && pins.Items[0].Calc && !pins.Items[0].Explicit);
            Expect("edit unit add before bind", pins.Items[1].Path == "lines.1.cunitid" && pins.Items[1].Key == 0
                && pins.Items[1].Inv == "A02");
            Dictionary<string, int> bind = new Dictionary<string, int>();
            bind["lines.1.cunitid"] = 601;
            pins.BindKeysByPath(bind);
            Expect("edit unit add bound", pins.Items[1].Key == 601);
            CheckBlankUnitUpdate();
        }

        // 空白 cunitid 等同未传：只有 op、line_id 和空白 cunitid 的修改行按空修改拒绝；带其他字段时剥离空白 cunitid。
        static void CheckBlankUnitUpdate()
        {
            VoucherKind dl = Kinds.Find("dispatch");
            string[] blanks = new string[] { "", "  " };
            for (int i = 0; i < blanks.Length; i++)
            {
                BridgeException got = null;
                try
                {
                    Json.UpdateLines(Map("lines", new object[] { Map("op", "update", "line_id", 5, "cunitid", blanks[i]) }), dl);
                }
                catch (BridgeException ex)
                {
                    got = ex;
                }
                Expect("blank unit only refused " + i, got != null && got.Status == 400 && got.Field == "lines.0");
            }
            object[] ok = Json.UpdateLines(Map("lines", new object[] { Map("op", "update", "line_id", 5, "cunitid", "", "cmemo", "文本A") }), dl);
            Expect("blank unit with memo ok", ok != null && ok.Length == 1);
            Dictionary<string, object> fields = Map("cunitid", "  ", "cmemo", "文本A");
            SaleEditMore.DropBlankUnit(dl, fields);
            Expect("drop blank unit", !fields.ContainsKey("cunitid") && fields.ContainsKey("cmemo"));
            Dictionary<string, object> kept = Map("cunitid", "U02");
            SaleEditMore.DropBlankUnit(dl, kept);
            Expect("keep non-blank unit", kept.ContainsKey("cunitid"));
            CheckSameUnitNoOp();
        }

        // 同单位覆盖在计划阶段剥离：仅含同单位时不标 Touched、整单无实际改动时 HasEffectiveChange 为 false（跳过保存）。
        static void CheckSameUnitNoOp()
        {
            VoucherKind dl = Kinds.Find("dispatch");
            Dictionary<string, object> same = Map("cunitid", " u01 ");
            SaleEditMore.DropSameUnit(dl, "U01", same);
            Expect("drop same unit", same.Count == 0);
            Dictionary<string, object> sameWithMemo = Map("cunitid", "U01", "cmemo", "文本A");
            SaleEditMore.DropSameUnit(dl, "U01", sameWithMemo);
            Expect("drop same unit keep memo", !sameWithMemo.ContainsKey("cunitid") && sameWithMemo.ContainsKey("cmemo"));
            Dictionary<string, object> diff = Map("cunitid", "U02");
            SaleEditMore.DropSameUnit(dl, "U01", diff);
            Expect("keep diff unit", diff.ContainsKey("cunitid"));
            Dictionary<string, object> fromEmpty = Map("cunitid", "U02");
            SaleEditMore.DropSameUnit(dl, "", fromEmpty);
            Expect("keep unit when stored empty", fromEmpty.ContainsKey("cunitid"));
            SaleEditPlan plan = Plan();
            plan.Rows = new List<SaleEditRow>();
            SaleEditRow untouched = new SaleEditRow();
            untouched.LineId = 501;
            untouched.Unit = "U01";
            plan.Rows.Add(untouched);
            Expect("no effective change", !SaleEditMore.HasEffectiveChange(plan));
            untouched.Touched = true;
            Expect("touched effective", SaleEditMore.HasEffectiveChange(plan));
            untouched.Touched = false;
            plan.Head["cmemo"] = "文本A";
            Expect("head effective", SaleEditMore.HasEffectiveChange(plan));
        }

        static SaleCol Col(string kind, int len, string type)
        {
            SaleCol col = new SaleCol();
            col.Kind = kind;
            col.Len = len;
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
                throw new InvalidOperationException("sale_disp_edit_pins " + name);
            }
        }
    }
}
