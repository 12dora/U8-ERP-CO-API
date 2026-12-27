using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest：销售单据元数据缺省与单元格联动纯决策部分（不连库、不建 COM，全部使用占位值）。
    internal static class SaleCardDefaultsSelfTest
    {
        public static void Run()
        {
            CheckTokensAndDefaults();
            CheckConditionsAndCalc();
            CheckEvaluatorEdgeCases();
            CheckClassifyAndOrder();
            CheckApplyNormalAndPrecedence();
            CheckApplyCallerOmitVsSend();
            CheckApplyDateCases();
            CheckMemoisation();
            SaleCardDefaultsSqlSelfTest.Run();
        }

        static void CheckTokensAndDefaults()
        {
            CardContext ctx = SampleCtx();
            Func<string, string, string> look = delegate(string s, string c)
            {
                return s == "T" && c == "dpredatebt" ? "2026-09-26" : "";
            };
            CardDefaultPlan lit = SaleCardDefaultsRules.ParseDefault("0:普通销售", ctx, look);
            Expect("lit kind", lit.Kind == "value" && lit.Value == "普通销售");
            CardDefaultPlan rf = SaleCardDefaultsRules.ParseDefault("0:[T,dpredatebt]", ctx, look);
            Expect("ref kind", rf.Kind == "value" && rf.Value == "2026-09-26");
            Expect("curdate", SaleCardDefaultsRules.ParseDefault("1:@curdate", ctx, look).Value == "2026-09-26");
            Expect("username", SaleCardDefaultsRules.ParseDefault("1:@username", ctx, look).Value == "张三");
            Expect("bsaleprice", SaleCardDefaultsRules.ParseDefault("1:@bsaleprice", ctx, look).Value == "1");
            Expect("ciyear", SaleCardDefaultsRules.ParseDefault("1:@ciyear", ctx, look).Value == "2026");
            Expect("unknown token", SaleCardDefaultsRules.ParseDefault("1:@unknown_tok", ctx, look).Kind == "skip");
            CardContext noOpt = new CardContext();
            noOpt.LoginDate = "2026-09-26";
            Expect("missing opt skip", SaleCardDefaultsRules.ParseDefault("1:@bsaleprice", noOpt, look).Kind == "skip");
            CardDefaultPlan sql = SaleCardDefaultsRules.ParseDefault("2:select top 1 cbcode from bank where bbflag=0", ctx, look);
            Expect("safe sql", sql.Kind == "sql" && sql.Sql.IndexOf("bbflag=0", StringComparison.Ordinal) > 0);
            Expect("bad sql delete", SaleCardDefaultsRules.ParseDefault("2:delete from bank", ctx, look).Kind == "skip");
            Expect("bad sql semi", SaleCardDefaultsRules.ParseDefault("2:select 1; drop table t", ctx, look).Kind == "skip");
            Expect("bad prefix", SaleCardDefaultsRules.ParseDefault("3:@breturnflag", ctx, look).Kind == "skip");
            Expect("no colon", SaleCardDefaultsRules.ParseDefault("plain", ctx, look).Kind == "skip");
        }

        static void CheckConditionsAndCalc()
        {
            Dictionary<string, string> vals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            vals["T:ddate"] = "2026-09-28";
            vals["T:dpredatebt"] = "2026-09-26";
            vals["B:cscloser"] = "";
            vals["B:dpredate"] = "2026-09-25";
            Func<string, string, string> look = delegate(string s, string c)
            {
                string v;
                return vals.TryGetValue(s + ":" + c, out v) ? v : "";
            };
            bool matched;
            string reason;
            Expect("raise true", SaleCardDefaultsExpr.EvalCondition(
                "(date(\"[T,ddate]\")>date(\"[T,dpredatebt]\")) | (\"[T,dpredatebt]\"=\"\")", look, out matched, out reason) && matched);
            vals["T:ddate"] = "2026-09-20";
            Expect("backdate false", SaleCardDefaultsExpr.EvalCondition(
                "(date(\"[T,ddate]\")>date(\"[T,dpredatebt]\")) | (\"[T,dpredatebt]\"=\"\")", look, out matched, out reason) && !matched);
            vals["T:dpredatebt"] = "";
            Expect("empty true", SaleCardDefaultsExpr.EvalCondition(
                "(date(\"[T,ddate]\")>date(\"[T,dpredatebt]\")) | (\"[T,dpredatebt]\"=\"\")", look, out matched, out reason) && matched);
            Expect("unknown var", !SaleCardDefaultsExpr.EvalCondition("(@costgettype=2)", look, out matched, out reason));
            string calcVal;
            Expect("date calc", SaleCardDefaultsExpr.EvalCalcExpr("Date(\"[T,ddate]\")", look, out calcVal, out reason) && calcVal == "2026-09-20");
            Expect("format skip", !SaleCardDefaultsExpr.EvalCalcExpr("format([B,imoney]/[T,iexchrate],\"#0.00\")", look, out calcVal, out reason));
        }

        static void CheckEvaluatorEdgeCases()
        {
            // VB Val() 语义与严格日期格式、嵌套深度上限。
            Expect("vb val comma", SaleCardDefaultsExpr.ParseVbVal("1,000") == 1m);
            Expect("vb val suffix", SaleCardDefaultsExpr.ParseVbVal("12abc") == 12m);
            Expect("vb val neg", SaleCardDefaultsExpr.ParseVbVal(" -3.5kg") == -3.5m);
            Expect("vb val alpha", SaleCardDefaultsExpr.ParseVbVal("abc") == 0m);
            DateTime dt;
            Expect("date iso", SaleCardDefaultsExpr.TryParseDate("2026-05-10", out dt) && dt.Month == 5 && dt.Day == 10);
            Expect("date iso time", SaleCardDefaultsExpr.TryParseDate("2026-05-10T08:30:00", out dt) && dt.Month == 5 && dt.Day == 10);
            Expect("date slash ymd", SaleCardDefaultsExpr.TryParseDate("2026/5/10", out dt) && dt.Month == 5 && dt.Day == 10);
            Expect("date ambiguous reject", !SaleCardDefaultsExpr.TryParseDate("05/10/2026", out dt));
            StringBuilder deep = new StringBuilder();
            for (int i = 0; i < 70; i++) { deep.Append('('); }
            deep.Append("\"1\"=\"1\"");
            for (int i = 0; i < 70; i++) { deep.Append(')'); }
            bool matched;
            string reason;
            Expect("cond depth reject", !SaleCardDefaultsExpr.EvalCondition(deep.ToString(), null, out matched, out reason)
                && reason == "条件嵌套层数过多");
        }

        static void CheckClassifyAndOrder()
        {
            string reason;
            CardCellRule r1 = Rule("T:ccuscode", "T:caddcode", "refercellcheck", "", "cusdeliveradd_aa");
            Expect("class refer", SaleCardDefaultsRules.ClassifyCellRule(r1, out reason) == "refer");
            CardCellRule r2 = Rule("T:ddate", "T:dpredatebt", "calc", "", "Date(\"[T,ddate]\")");
            Expect("class calc", SaleCardDefaultsRules.ClassifyCellRule(r2, out reason) == "calc");
            CardCellRule r3 = Rule("B:iquantity", "B:imoney", "calc", "", "0");
            Expect("class price skip", SaleCardDefaultsRules.ClassifyCellRule(r3, out reason) == "skip");
            CardCellRule r4 = Rule("T:ddate", "T:iexchrate", "function", "", "GetExchRate");
            Expect("class fn skip", SaleCardDefaultsRules.ClassifyCellRule(r4, out reason) == "skip");
            HashSet<string> keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            keys.Add("cpersoncode");
            keys.Add("ccuscode");
            keys.Add("ddate");
            keys.Add("cdepcode");
            List<string> ord = SaleCardDefaultsRules.OrderHeadTriggers(keys);
            Expect("order count", ord.Count == 4);
            Expect("order 0", ord[0] == "ddate");
            Expect("order 1", ord[1] == "ccuscode");
            Expect("order 2", ord[2] == "cdepcode");
            Expect("order 3", ord[3] == "cpersoncode");
        }

        static void CheckApplyNormalAndPrecedence()
        {
            CardMeta meta = SampleMeta();
            FakeDb db = SampleDb();
            MemRow head = HeadRow();
            head.Set("ccuscode", "C900001");
            head.Set("ddate", "2026-09-26");
            head.Set("cdepcode", "D902");
            head.Set("cexch_name", "人民币");
            head.Set("iexchrate", "1");
            MemRow line = LineRow();
            line.Set("cinvcode", "INV901");
            line.Set("igrouptype", "0");
            line.Set("dpredate", "2026-09-26");
            line.Set("dpremodate", "2026-09-26");
            CardDocState doc = MakeDoc(head, new string[] { "ccuscode", "ddate", "cdepcode" }, line, new string[] { "cinvcode" });
            CardReport rep = SaleCardDefaultsRules.ApplyPure(meta, SampleCtx(), db, doc);
            Expect("bank code", head.Get("cbcode") == "01");
            Expect("bank name", head.Get("cbname") == "示例银行");
            Expect("cus name", head.Get("ccusname") == "示例客户");
            Expect("dep caller wins", head.Get("cdepcode") == "D902");
            Expect("dep name refined", head.Get("cdepname") == "二部");
            Expect("exch kept", head.Get("cexch_name") == "人民币");
            Expect("head predate", head.Get("dpredatebt") == "2026-09-26");
            Expect("head premo", head.Get("dpremodatebt") == "2026-09-26");
            Expect("line invname", line.Get("cinvname") == "示例存货");
            Expect("line bgift", line.Get("bgift") == "0");
            Expect("line usecusbom", line.Get("busecusbom") == "0");
            Expect("unit0 blocked", line.Get("cunitid") == "");
            Expect("skipped reported", rep.Skipped.Count >= 2);
        }

        static void CheckApplyCallerOmitVsSend()
        {
            CardMeta meta = SampleMeta();
            FakeDb db = SampleDb();
            // 调用方省略部门/业务员/收付款协议 → 由客户档案回填（与 U8 客户端一致）。
            MemRow hOmit = HeadRow();
            hOmit.Set("ccuscode", "C900001");
            hOmit.Set("ddate", "2026-09-26");
            MemRow lOmit = LineRow();
            lOmit.Set("cinvcode", "INV901");
            SaleCardDefaultsRules.ApplyPure(meta, SampleCtx(), db, MakeDoc(hOmit, new string[] { "ccuscode", "ddate" }, lOmit, new string[] { "cinvcode" }));
            Expect("omit dep fill", hOmit.Get("cdepcode") == "D901" && hOmit.Get("cdepname") == "一部");
            Expect("omit psn fill", hOmit.Get("cpersoncode") == "P900001" && hOmit.Get("cpersonname") == "张三");
            Expect("omit plan fill", hOmit.Get("cgatheringplan") == "AG01" && hOmit.Get("cgatheringplanname") == "协议一");

            // 调用方显式传入三键 → 调用方值胜出，且名称列刷新为调用方所选档案。
            MemRow hSend = HeadRow();
            hSend.Set("ccuscode", "C900001");
            hSend.Set("ddate", "2026-09-26");
            hSend.Set("cdepcode", "D902");
            hSend.Set("cpersoncode", "P900002");
            hSend.Set("cgatheringplan", "AG02");
            MemRow lSend = LineRow();
            lSend.Set("cinvcode", "INV901");
            SaleCardDefaultsRules.ApplyPure(meta, SampleCtx(), db,
                MakeDoc(hSend, new string[] { "ccuscode", "ddate", "cdepcode", "cpersoncode", "cgatheringplan" },
                    lSend, new string[] { "cinvcode" }));
            Expect("send dep win", hSend.Get("cdepcode") == "D902" && hSend.Get("cdepname") == "二部");
            Expect("send psn win", hSend.Get("cpersoncode") == "P900002" && hSend.Get("cpersonname") == "李四");
            Expect("send plan win", hSend.Get("cgatheringplan") == "AG02" && hSend.Get("cgatheringplanname") == "协议二");
        }

        static void CheckApplyDateCases()
        {
            CardMeta meta = SampleMeta();
            FakeDb db = SampleDb();
            MemRow h1 = HeadRow();
            h1.Set("ddate", "2026-10-05");
            MemRow l1 = LineRow();
            l1.Set("cinvcode", "INV901");
            l1.Set("dpredate", "2026-10-05");
            l1.Set("dpremodate", "2026-10-05");
            SaleCardDefaultsRules.ApplyPure(meta, SampleCtx(), db, MakeDoc(h1, new string[] { "ddate" }, l1, new string[] { "cinvcode" }));
            Expect("future head pre", h1.Get("dpredatebt") == "2026-10-05");
            Expect("future head mo", h1.Get("dpremodatebt") == "2026-10-05");
            Expect("future line pre", l1.Get("dpredate") == "2026-10-05");
            Expect("future line mo", l1.Get("dpremodate") == "2026-10-05");

            MemRow h2 = HeadRow();
            h2.Set("ddate", "2026-09-20");
            MemRow l2 = LineRow();
            l2.Set("cinvcode", "INV901");
            l2.Set("dpredate", "2026-09-20");
            l2.Set("dpremodate", "2026-09-20");
            SaleCardDefaultsRules.ApplyPure(meta, SampleCtx(), db, MakeDoc(h2, new string[] { "ddate" }, l2, new string[] { "cinvcode" }));
            Expect("back head pre", h2.Get("dpredatebt") == "2026-09-26");
            Expect("back head mo", h2.Get("dpremodatebt") == "2026-09-26");
            Expect("back line pre", l2.Get("dpredate") == "2026-09-26");
            Expect("back line mo", l2.Get("dpremodate") == "2026-09-26");

            MemRow h3 = HeadRow();
            h3.Set("ddate", "2026-09-20");
            MemRow l3 = LineRow();
            l3.Set("cinvcode", "INV901");
            l3.Set("dpredate", "2026-09-22");
            l3.Set("dpremodate", "2026-09-22");
            SaleCardDefaultsRules.ApplyPure(meta, SampleCtx(), db,
                MakeDoc(h3, new string[] { "ddate" }, l3, new string[] { "cinvcode", "dpredate" }));
            Expect("caller line pre", l3.Get("dpredate") == "2026-09-22");
            Expect("caller line mo", l3.Get("dpremodate") == "2026-09-22");
        }

        static void CheckMemoisation()
        {
            CardMeta meta = SampleMeta();
            FakeDb db = SampleDb();
            MemRow head = HeadRow();
            head.Set("ccuscode", "C900001");
            head.Set("ddate", "2026-09-26");
            MemRow l1 = LineRow();
            l1.Set("cinvcode", "INV901");
            MemRow l2 = LineRow();
            l2.Set("cinvcode", "INV901");
            CardDocState doc = MakeDoc(head, new string[] { "ccuscode", "ddate" }, l1, new string[] { "cinvcode" });
            doc.Lines.Add(l2);
            HashSet<string> lk2 = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            lk2.Add("cinvcode");
            doc.CallerLines.Add(lk2);
            SaleCardDefaultsRules.ApplyPure(meta, SampleCtx(), db, doc);
            Expect("memo line2 filled", l2.Get("cinvname") == "示例存货");
            // 2 行同存货：bank×2 + customer×1 + inventory×1 = 4 次查询，bank 表结构只查 1 次（共 3 张表）。
            Expect("memo query count", db.QueryCalls == 4);
            Expect("memo schema count", db.SchemaCalls == 3);
        }

        static CardContext SampleCtx()
        {
            CardContext c = new CardContext();
            c.LoginDate = "2026-09-26";
            c.OperatorName = "张三";
            c.SalePriceTaxed = "1";
            return c;
        }

        static CardMeta SampleMeta()
        {
            CardMeta m = new CardMeta();
            AddDef(m, "T", "cbcode", "2:select top 1 cbcode from bank where bbflag=0");
            AddDef(m, "T", "cbname", "2:select top 1 cbname from bank where bbflag=0");
            AddDef(m, "T", "dpredatebt", "1:@curdate");
            AddDef(m, "T", "dpremodatebt", "1:@curdate");
            AddDef(m, "T", "badcol", "3:@unsupported");
            AddDef(m, "B", "bgift", "0:0");
            AddDef(m, "B", "dpredate", "0:[T,dpredatebt]");
            AddDef(m, "B", "dpremodate", "0:[T,dpremodatebt]");
            AddSampleRefers(m);
            m.Rules.Add(Rule("T:ddate", "T:dpredatebt", "calc",
                "(date(\"[T,ddate]\")>date(\"[T,dpredatebt]\")) | (\"[T,dpredatebt]\"=\"\")", "Date(\"[T,ddate]\")"));
            m.Rules.Add(Rule("T:ddate", "T:dpremodatebt", "calc",
                "(date(\"[T,ddate]\")>date(\"[T,dpremodatebt]\")) | (\"[T,dpremodatebt]\"=\"\")", "Date(\"[T,ddate]\")"));
            m.Rules.Add(Rule("T:ddate", "T:iexchrate", "function", "\"1\"=\"1\"", "GetExchRate"));
            m.Rules.Add(Rule("B:cinvcode", "B:dpremodate", "calc", "\"[T,dpremodatebt]\"<>\"\"", "Date(\"[T,dpremodatebt]\")"));
            m.Rules.Add(Rule("B:cinvcode", "B:dpredate", "calc", "\"[T,dpredatebt]\"<>\"\"", "Date(\"[T,dpredatebt]\")"));
            return m;
        }

        static void AddSampleRefers(CardMeta m)
        {
            m.ReferSqls[CardMeta.Key("T", "ccuscode")] = "select * from SA_CustomerForVoucher where ccuscode='[T,ccuscode]'";
            AddMap(m, "T", "ccuscode", "ccusname", "ccusname");
            AddMap(m, "T", "ccuscode", "ccusdepart", "cdepcode");
            AddMap(m, "T", "ccuscode", "cdepname", "cdepname");
            AddMap(m, "T", "ccuscode", "ccuspperson", "cpersoncode");
            AddMap(m, "T", "ccuscode", "cpersonname", "cpersonname");
            AddMap(m, "T", "ccuscode", "cgatheringplan", "cgatheringplan");
            AddMap(m, "T", "ccuscode", "cgatheringplanname", "cgatheringplanname");
            AddMap(m, "T", "ccuscode", "ccusexch_name", "cexch_name");
            m.ReferSqls[CardMeta.Key("T", "cdepcode")] = "select * from department where cdepcode='[T,cdepcode]'";
            AddMap(m, "T", "cdepcode", "cdepname", "cdepname");
            m.ReferSqls[CardMeta.Key("T", "cpersoncode")] = "select * from person where cpersoncode='[T,cpersoncode]'";
            AddMap(m, "T", "cpersoncode", "cpersonname", "cpersonname");
            m.ReferSqls[CardMeta.Key("T", "cgatheringplan")] = "select * from AA_Agreement where ccode='[T,cgatheringplan]'";
            AddMap(m, "T", "cgatheringplan", "cname", "cgatheringplanname");
            m.ReferSqls[CardMeta.Key("B", "cinvcode")] = "select * from SA_InventoryForVoucher where cinvcode='[B,cinvcode]'";
            AddMap(m, "B", "cinvcode", "cinvname", "cinvname");
            AddMap(m, "B", "cinvcode", "busecusbom", "busecusbom");
            AddMap(m, "B", "cinvcode", "cunitid", "cunitid");
        }

        static FakeDb SampleDb()
        {
            FakeDb db = new FakeDb();
            db.AddSchema("bank", new string[] { "cbcode", "cbname", "cbaccount", "bbflag" });
            db.AddSchema("SA_CustomerForVoucher", new string[] { "ccuscode", "ccusname", "ccusdepart", "cdepname", "ccuspperson", "cpersonname", "cgatheringplan", "cgatheringplanname", "ccusexch_name" });
            db.AddSchema("department", new string[] { "cdepcode", "cdepname" });
            db.AddSchema("person", new string[] { "cpersoncode", "cpersonname" });
            db.AddSchema("AA_Agreement", new string[] { "ccode", "cname" });
            db.AddSchema("SA_InventoryForVoucher", new string[] { "cinvcode", "cinvname", "busecusbom", "cunitid" });
            db.Add("select top 1 cbcode from bank where bbflag=0", Row("cbcode", "01"));
            db.Add("select top 1 cbname from bank where bbflag=0", Row("cbname", "示例银行"));
            Dictionary<string, string> cus = Row("ccusname", "示例客户");
            cus["ccusdepart"] = "D901";
            cus["cdepname"] = "一部";
            cus["ccuspperson"] = "P900001";
            cus["cpersonname"] = "张三";
            cus["cgatheringplan"] = "AG01";
            cus["cgatheringplanname"] = "协议一";
            cus["ccusexch_name"] = "美元";
            db.Add("select top 1 * from SA_CustomerForVoucher where ccuscode=?|C900001", cus);
            db.Add("select top 1 * from department where cdepcode=?|D902", Row("cdepname", "二部"));
            db.Add("select top 1 * from person where cpersoncode=?|P900002", Row("cpersonname", "李四"));
            db.Add("select top 1 * from AA_Agreement where ccode=?|AG02", Row("cname", "协议二"));
            Dictionary<string, string> inv = Row("cinvname", "示例存货");
            inv["busecusbom"] = "0";
            inv["cunitid"] = "U01";
            db.Add("select top 1 * from SA_InventoryForVoucher where cinvcode=?|INV901", inv);
            return db;
        }

        static MemRow HeadRow()
        {
            return new MemRow(new string[]
            {
                "ccuscode", "ccusname", "cbcode", "cbname", "cdepcode", "cdepname",
                "cpersoncode", "cpersonname", "cgatheringplan", "cgatheringplanname",
                "cexch_name", "iexchrate", "ddate", "dpredatebt", "dpremodatebt", "badcol"
            });
        }

        static MemRow LineRow()
        {
            return new MemRow(new string[]
            {
                "cinvcode", "cinvname", "bgift", "busecusbom", "igrouptype", "cunitid",
                "dpredate", "dpremodate", "cscloser"
            });
        }

        static CardDocState MakeDoc(MemRow head, string[] headKeys, MemRow line, string[] lineKeys)
        {
            CardDocState doc = new CardDocState();
            doc.Head = head;
            for (int i = 0; i < headKeys.Length; i++) { doc.CallerHead.Add(headKeys[i]); }
            doc.Lines.Add(line);
            HashSet<string> lk = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < lineKeys.Length; i++) { lk.Add(lineKeys[i]); }
            doc.CallerLines.Add(lk);
            return doc;
        }

        static void AddDef(CardMeta m, string sec, string field, string expr)
        {
            CardDefaultItem d = new CardDefaultItem();
            d.Section = sec;
            d.Field = field;
            d.Expr = expr;
            m.Defaults.Add(d);
        }

        static void AddMap(CardMeta m, string sec, string field, string src, string dst)
        {
            string key = CardMeta.Key(sec, field);
            List<CardReferMap> list;
            if (!m.ReferMaps.TryGetValue(key, out list))
            {
                list = new List<CardReferMap>();
                m.ReferMaps[key] = list;
            }
            CardReferMap rm = new CardReferMap();
            rm.Section = sec;
            rm.Field = field;
            rm.SourceCol = src;
            rm.DestCol = dst;
            list.Add(rm);
        }

        static CardCellRule Rule(string trig, string target, string ct, string cond, string expr)
        {
            string[] a = trig.Split(':');
            string[] b = target.Split(':');
            CardCellRule r = new CardCellRule();
            r.TriggerSection = a[0];
            r.TriggerField = a[1];
            r.TargetSection = b[0];
            r.TargetField = b[1];
            r.CheckType = ct;
            r.Condition = cond;
            r.Expr = expr;
            return r;
        }

        static Dictionary<string, string> Row(string k, string v)
        {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            d[k] = v;
            return d;
        }

        internal static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("SaleCardDefaultsSelfTest " + name);
            }
        }

        sealed class MemRow : ICardRow
        {
            readonly HashSet<string> schema = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<string, string> data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            internal MemRow(string[] fields)
            {
                for (int i = 0; i < fields.Length; i++) { schema.Add(fields[i]); }
            }

            public bool HasField(string name) { return schema.Contains(name); }
            public string Get(string name) { string v; return data.TryGetValue(name, out v) ? v : ""; }
            public void Set(string name, string value) { data[name] = value; }
        }

        internal sealed class FakeDb : ICardDb
        {
            readonly Dictionary<string, Dictionary<string, string>> table =
                new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<string, HashSet<string>> schemas =
                new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            public int QueryCalls;
            public int SchemaCalls;

            internal void Add(string key, Dictionary<string, string> row) { table[key] = row; }

            internal void AddSchema(string obj, string[] cols)
            {
                HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < cols.Length; i++) { set.Add(cols[i]); }
                schemas[obj] = set;
            }

            public Dictionary<string, string> QueryOne(string sql, List<string> args, out string error)
            {
                QueryCalls++;
                error = "";
                string key = sql;
                for (int i = 0; args != null && i < args.Count; i++) { key = key + "|" + args[i]; }
                Dictionary<string, string> hit;
                return table.TryGetValue(key, out hit) ? hit : null;
            }

            public HashSet<string> ResolveColumns(string objectName)
            {
                SchemaCalls++;
                HashSet<string> set;
                return schemas.TryGetValue(objectName, out set) ? set : null;
            }
        }
    }
}
