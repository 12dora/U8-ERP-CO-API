using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的修改时改单号（CodeKeep：销售出库单 ccode、发货单 cdlcode、销售发票 csbvcode）：只认这三类、从表头拆出（键名不分大小写、
    // 原表头不动）、单号的形状、编号规则的判断、条码换段、修改名单（meta）、请求表头放行（只限修改）、SQL 形状、
    // 销售发票的编号规则卡片与红字 / 现结拒绝、没有改单号时核对原样返回。不连库。
    internal static class CodeKeepSelfTest
    {
        delegate void Act();

        public static void Run()
        {
            CheckKinds();
            CheckTake();
            CheckTakeOthers();
            CheckTakeRefused();
            CheckManual();
            CheckSerial();
            CheckIssued();
            CheckSwap();
            CheckMeta();
            CheckJson();
            CheckSql();
            CheckInvoice();
            CheckInvoiceSql();
            CheckChecks();
        }

        static void CheckKinds()
        {
            Expect("sale_out", CodeKeep.FieldOf(Kinds.Find("sale_out")) == "ccode");
            Expect("dispatch", CodeKeep.FieldOf(Kinds.Find("dispatch")) == "cdlcode");
            Expect("sale_invoice", CodeKeep.FieldOf(Kinds.Find("sale_invoice")) == "csbvcode");
            Expect("others", CodeKeep.FieldOf(Kinds.Find("sale_return")) == null
                && CodeKeep.FieldOf(Kinds.Find("product_in")) == null && CodeKeep.FieldOf(null) == null);
            Expect("is", CodeKeep.Is(Kinds.Find("sale_out"), "cCode") && CodeKeep.Is(Kinds.Find("dispatch"), "CDLCODE")
                && !CodeKeep.Is(Kinds.Find("sale_out"), "cdlcode") && !CodeKeep.Is(Kinds.Find("other_out"), "ccode"));
            string[] names = CodeKeep.MetaNames();
            Expect("meta names", names.Length == 3 && Array.IndexOf(names, "ccode") >= 0 && Array.IndexOf(names, "cdlcode") >= 0
                && Array.IndexOf(names, "csbvcode") >= 0);
        }

        static void CheckTake()
        {
            Dictionary<string, object> head = Map("cMemo", "文本A", "cCode", "  DEMO-001 ");
            Dictionary<string, object> rest;
            CodeKeepAsk ask = CodeKeep.Take(Kinds.Find("sale_out"), 7, head, out rest);
            Expect("take", ask != null && ask.Code == "DEMO-001" && ask.Id == 7);
            Expect("take spec", ask.Spec[2] == "0303" && ask.Spec[3] == "AutoID");
            Expect("take rest", rest.Count == 1 && rest.ContainsKey("cMemo"));
            Expect("take head kept", head.Count == 2);
            Expect("take active", CodeKeep.Active(ask) && !ask.Same);
        }

        static void CheckTakeOthers()
        {
            Dictionary<string, object> rest;
            Dictionary<string, object> none = Map("cmemo", "文本A");
            Expect("take none", CodeKeep.Take(Kinds.Find("dispatch"), 7, none, out rest) == null);
            Expect("take none rest", object.ReferenceEquals(rest, none));
            CodeKeepAsk dl = CodeKeep.Take(Kinds.Find("dispatch"), 8, Map("CDLCODE", "DEMO-002"), out rest);
            Expect("take dispatch", dl != null && dl.Code == "DEMO-002" && rest.Count == 0);
            Expect("take dispatch spec", dl.Spec[2] == "01" && dl.Spec[3] == "iDLsID");
            Dictionary<string, object> other = Map("ccode", "DEMO-001");
            Expect("take other kind", CodeKeep.Take(Kinds.Find("other_out"), 7, other, out rest) == null && rest.Count == 1);
        }

        static void CheckTakeRefused()
        {
            VoucherKind so = Kinds.Find("sale_out");
            Refused("dup", delegate { Take(so, Map("ccode", "DEMO-001", "CCODE", "DEMO-002")); }, "字段重复");
            Refused("number", delegate { Take(so, Map("ccode", 1001)); }, "字符串");
            Refused("null", delegate { Take(so, Map("ccode", null)); }, "字符串");
            Refused("blank", delegate { Take(so, Map("ccode", "  ")); }, "1 到 30");
            Refused("long", delegate { Take(so, Map("ccode", new string('A', CodeKeep.MaxLength + 1))); }, "1 到 30");
            Refused("space", delegate { Take(so, Map("ccode", "DEMO 001")); }, "空白");
            Refused("bar", delegate { Take(so, Map("ccode", "DEMO|001")); }, "|");
            Expect("max", Take(so, Map("ccode", new string('A', CodeKeep.MaxLength))).Code.Length == CodeKeep.MaxLength);
        }

        static void CheckManual()
        {
            Expect("redo", CodeKeep.Manual("0", "1"));
            Expect("hand", CodeKeep.Manual("1", "0") && CodeKeep.Manual("1", "1"));
            Expect("auto", !CodeKeep.Manual("0", "0") && !CodeKeep.Manual("", ""));
        }

        static void CheckSerial()
        {
            string head;
            long serial;
            Expect("serial", CodeKeep.SplitSerial("DEMO-202601010012", 4, out head, out serial) && head == "DEMO-20260101" && serial == 12);
            Expect("serial letters", !CodeKeep.SplitSerial("DEMO-00A", 4, out head, out serial));
            Expect("serial bare", CodeKeep.SplitSerial("00000101", 8, out head, out serial) && head == "" && serial == 101);
            Expect("serial short", !CodeKeep.SplitSerial("001", 4, out head, out serial));
            Expect("serial no len", !CodeKeep.SplitSerial("DEMO-0001", 0, out head, out serial));
            Expect("auto length", CodeKeep.AutoLength("DEMO-202601010012", 17));
            Expect("auto length manual prefix", !CodeKeep.AutoLength("DEMOF-202601010009", 17));
            Expect("auto length no rule", CodeKeep.AutoLength("DEMO-0001", 0));
        }

        // 种子为空的全局行；按种子（前缀结尾）取最长的；找不到 false。
        static void CheckIssued()
        {
            long issued;
            List<Dictionary<string, object>> global = new List<Dictionary<string, object>> { Map("seed", "", "num", "20") };
            Expect("issued global", CodeKeep.Issued(global, "DEMO-20260101", out issued) && issued == 20);
            List<Dictionary<string, object>> daily = new List<Dictionary<string, object>>
            {
                Map("seed", "20260101", "num", "6"), Map("seed", "20260102", "num", "9")
            };
            Expect("issued seed", CodeKeep.Issued(daily, "DEMOB-20260101", out issued) && issued == 6);
            Expect("issued bare", CodeKeep.Issued(global, "", out issued) && issued == 20 && !CodeKeep.Issued(daily, "", out issued));
            Expect("issued none", !CodeKeep.Issued(daily, "DEMOB-20260103", out issued));
            Expect("issued empty", !CodeKeep.Issued(new List<Dictionary<string, object>>(), "DEMO-", out issued));
        }

        static void CheckSwap()
        {
            Expect("head", CodeKeep.Swap("||st32|DEMO-002", "DEMO-002", "DEMO-001") == "||st32|DEMO-001");
            Expect("line", CodeKeep.Swap("||st32|DEMO-002|3", "DEMO-002", "DEMO-001") == "||st32|DEMO-001|3");
            Expect("row equals code", CodeKeep.Swap("||SA72|1|1", "1", "DEMO-001") == "||SA72|DEMO-001|1"
                && CodeKeep.Swap("||SA72|DEMO-001|1", "1", "DEMO-001") == null);
            Expect("empty", CodeKeep.Swap("", "DEMO-002", "DEMO-001") == null && CodeKeep.Swap(null, "DEMO-002", "DEMO-001") == null);
            Expect("absent", CodeKeep.Swap("||st32|DEMO-0021", "DEMO-002", "DEMO-001") == null);
            Expect("first part", CodeKeep.Swap("DEMO-002|x", "DEMO-002", "DEMO-001") == null);
            Expect("no old", CodeKeep.Swap("||st32|DEMO-002", "", "DEMO-001") == null);
        }

        static void CheckMeta()
        {
            VoucherKind so = Kinds.Find("sale_out");
            VoucherKind dl = Kinds.Find("dispatch");
            Expect("meta sale_out", StockEditSrc.MetaAllowed(so, true, "ccode") && !StockEditSrc.MetaAllowed(so, false, "ccode"));
            Expect("meta dispatch", SaleEditMore.MetaAllowed(dl, true, "cdlcode") && !SaleEditMore.MetaAllowed(dl, false, "cdlcode"));
            VoucherKind inv = Kinds.Find("sale_invoice");
            Expect("meta sale_invoice", SaleEditMore.MetaAllowed(inv, true, "csbvcode") && !SaleEditMore.MetaAllowed(inv, false, "csbvcode")
                && !SaleEditMore.MetaAllowed(dl, true, "csbvcode") && !SaleEditMore.MetaAllowed(inv, true, "cdlcode"));
            Expect("meta others", !SaleEditMore.MetaAllowed(Kinds.Find("sale_return"), true, "cdlcode")
                && !StockEditSrc.MetaAllowed(Kinds.Find("product_in"), true, "ccode")
                && !StockEditSrc.MetaAllowed(Kinds.Find("purchase_in"), true, "ccode"));
        }

        // 请求表头：修改放行该类型的单号字段，生单 / 新增 / 变更（OptionalHead）照旧拒绝，别的类型也拒绝。
        static void CheckJson()
        {
            VoucherKind so = Kinds.Find("sale_out");
            Dictionary<string, object> body = Map("head", Map("ccode", "DEMO-001", "cmemo", "文本A"));
            Expect("update head", Json.UpdateHead(body, so).Count == 2);
            Expect("update dispatch", Json.UpdateHead(Map("head", Map("cDLCode", "DEMO-001")), Kinds.Find("dispatch")).Count == 1);
            VoucherKind inv = Kinds.Find("sale_invoice");
            Dictionary<string, object> named = Map("head", Map("cSBVCode", "DEMO-001"));
            Expect("update invoice", Json.UpdateHead(named, inv).Count == 1);
            Refused("optional invoice", delegate { Json.OptionalHead(named, inv); }, "不能填写字段");
            Refused("optional head", delegate { Json.OptionalHead(body, so); }, "不能填写字段");
            Refused("other kind", delegate { Json.UpdateHead(Map("head", Map("ccode", "DEMO-001")), Kinds.Find("other_out")); },
                "不能填写字段");
            Refused("still blocked", delegate { Json.UpdateHead(Map("head", Map("cHandler", "op001")), so); }, "不能填写字段");
            Expect("update no head", Json.UpdateHead(Map("id", 1), so).Count == 0);
        }

        static void CheckSql()
        {
            CodeKeepAsk so = Take(Kinds.Find("sale_out"), Map("ccode", "DEMO-001"));
            Expect("lock sql", CodeKeep.Sql(so, CodeKeep.LockSql)
                == "select top 1 convert(varchar(20), ID) from rdrecord32 with (updlock, holdlock) where cCode=? and ID<>?");
            Expect("current sql", CodeKeep.Sql(so, CodeKeep.CurrentSql)
                == "select cCode as code, isnull(csysbarcode,N'') as bar from rdrecord32 where ID=?");
            Expect("line sql", CodeKeep.Sql(so, CodeKeep.LineBarSql)
                == "select convert(varchar(20), AutoID) as k, isnull(cbsysbarcode,N'') as bar from rdrecords32 where ID=?");
            CodeKeepAsk dl = Take(Kinds.Find("dispatch"), Map("cdlcode", "DEMO-001"));
            Expect("taken sql dispatch", CodeKeep.Sql(dl, CodeKeep.TakenSql)
                == "select top 1 convert(varchar(20), DLID) from DispatchList where cDLCode=? and DLID<>?");
            Expect("line sql dispatch", CodeKeep.Sql(dl, CodeKeep.LineBarSql)
                == "select convert(varchar(20), iDLsID) as k, isnull(cbsysbarcode,N'') as bar from DispatchLists where DLID=?");
            // 表名、列名与 VoucherKind 一致（SQL 是写全的，这里防漂移）。
            Expect("kind tables", so.Kind.HeadTable == "rdrecord32" && so.Kind.CodeColumn == "cCode"
                && dl.Kind.HeadTable == "DispatchList" && dl.Kind.CodeColumn == "cDLCode");
        }

        // 编号规则卡片随发票类型；红字 400、现结 409，蓝字非现结放行。
        static void CheckInvoice()
        {
            Expect("invoice cards", CodeKeep.InvoiceCard("26") == "07" && CodeKeep.InvoiceCard("27") == "13");
            CodeKeepAsk ask = Take(Kinds.Find("sale_invoice"), Map("cSBVCode", " DEMO-001 "));
            Expect("take invoice", ask.Code == "DEMO-001" && ask.Spec[3] == "AutoID" && ask.Card == "07");
            CodeKeep.RefuseShape(ask);
            CheckMoved();
            ask.Red = true;
            Refused("red invoice", delegate { CodeKeep.RefuseShape(ask); }, "红字");
            ask.Red = false;
            ask.Paid = true;
            try
            {
                CodeKeep.RefuseShape(ask);
            }
            catch (BridgeException ex)
            {
                Expect("paid invoice", ex.Status == 409 && ex.Code == "state_mismatch");
                return;
            }
            throw new InvalidOperationException("code_keep paid invoice not refused");
        }

        // 事务里重读：单号、类型不变且未复核、应收未审核才放行。
        static void CheckMoved()
        {
            CodeKeepAsk ask = Take(Kinds.Find("sale_invoice"), Map("cSBVCode", "DEMO-001"));
            ask.Old = "DEMO-002";
            ask.InvoiceType = "27";
            CodeKeep.RefuseMoved(ask, Map("code", "DEMO-002", "vt", "27", "checker", "", "arby", ""));
            foreach (Dictionary<string, object> now in new Dictionary<string, object>[] {
                Map("code", "DEMO-003", "vt", "27", "checker", "", "arby", ""), Map("code", "DEMO-002", "vt", "26", "checker", "", "arby", ""),
                Map("code", "DEMO-002", "vt", "27", "checker", "op001", "arby", ""),
                Map("code", "DEMO-002", "vt", "27", "checker", "", "arby", "op001") })
            {
                bool refused = false;
                try
                {
                    CodeKeep.RefuseMoved(ask, now);
                }
                catch (BridgeException ex)
                {
                    refused = ex.Status == 409 && ex.Code == "state_mismatch";
                }
                Expect("invoice moved", refused);
            }
        }

        // 占用按发票类型查，参数两个（单号、本单主键）；事务里那条带锁。
        static void CheckInvoiceSql()
        {
            CodeKeepAsk ask = Take(Kinds.Find("sale_invoice"), Map("csbvcode", "DEMO-001"));
            string taken = CodeKeep.Sql(ask, CodeKeep.TakenSql);
            string locked = CodeKeep.Sql(ask, CodeKeep.LockSql);
            Expect("invoice taken", taken.Contains("m.cVouchType=h.cVouchType") && taken.Split('?').Length == 3
                && taken.IndexOf("h.cSBVCode=?", StringComparison.Ordinal) < taken.IndexOf("m.SBVID=?", StringComparison.Ordinal));
            Expect("invoice lock", locked.Replace(" with (updlock, holdlock)", "") == taken && locked != taken);
            Expect("receivable lock", CodeKeep.ArLockSql.Replace(" with (updlock, holdlock)", "") == CodeKeep.ArSql
                && CodeKeep.ArSql.Split('?').Length == 5);
            Expect("invoice hold", CodeKeep.InvoiceHoldSql.Replace(" with (updlock, holdlock)", "") == CodeKeep.Sql(ask, CodeKeep.CurrentSql));
            Expect("invoice current", CodeKeep.Sql(ask, CodeKeep.CurrentSql).Contains("h.cVouchType as vt"));
            Expect("invoice bars", CodeKeep.Sql(ask, CodeKeep.LineBarSql)
                == "select convert(varchar(20), AutoID) as k, isnull(cbsysbarcode,N'') as bar from SaleBillVouchs where SBVID=?");
            Expect("invoice tables", ask.Kind.HeadTable == "SaleBillVouch" && ask.Kind.CodeColumn == "cSBVCode");
        }

        // 没有改单号（null）或与现在的单号相同（Same）时：Before / After 原样返回，Lock / Verify / ApplyDom 什么都不做。
        static void CheckChecks()
        {
            StockCheck inner = delegate(object conn) { };
            Expect("before null", object.ReferenceEquals(CodeKeep.Before(null, inner), inner));
            Expect("after null", object.ReferenceEquals(CodeKeep.After(null, null, inner), inner));
            CodeKeepAsk same = Take(Kinds.Find("sale_out"), Map("ccode", "DEMO-001"));
            same.Same = true;
            Expect("same", !CodeKeep.Active(same) && object.ReferenceEquals(CodeKeep.Before(same, inner), inner)
                && object.ReferenceEquals(CodeKeep.After(null, same, inner), inner));
            CodeKeep.Lock(null, same);
            CodeKeep.Verify(null, null, same);
            CodeKeep.ApplyDom(same, null, null);
            CodeKeep.Gate(null, null);
            CodeKeepAsk active = Take(Kinds.Find("sale_out"), Map("ccode", "DEMO-001"));
            Expect("wrapped", !object.ReferenceEquals(CodeKeep.Before(active, inner), inner)
                && CodeKeep.After(null, active, null) != null);
        }

        static CodeKeepAsk Take(VoucherKind kind, Dictionary<string, object> head)
        {
            Dictionary<string, object> rest;
            return CodeKeep.Take(kind, 7, head, out rest);
        }

        static void Refused(string name, Act act, string text)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name + " status", ex.Status == 400 && ex.Message.IndexOf(text, StringComparison.Ordinal) >= 0);
                return;
            }
            throw new InvalidOperationException("code_keep " + name + " not refused");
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

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("code_keep " + name);
            }
        }
    }
}
