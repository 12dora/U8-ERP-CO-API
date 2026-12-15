using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的销售立账字段部分（SaleCredit）：纯决策、DOM 改写、协议解析与多来源冲突判断。不连库、不建 COM。
    internal static class SaleCreditSelfTest
    {
        public static void Run()
        {
            CheckDispatch();
            CheckInvoiceAfterShip();
            CheckInvoiceAfterBill();
            CheckNoPlan();
            CheckRefusals();
            CheckParseTerms();
            CheckConflict();
            CheckBadDate();
            CheckHeadIndex();
            CheckDoubleCredit();
            CheckEdit();
        }

        // 多来源发票表头取哪张：协议全相同取第一张；协议不同取 DLID 最大的一张（对应 2026 年手工单据：没协议的发货单与开票后协议的发货单一起开，
        // 表头协议、立账字段随 DLID 最大的那张；最大的那张没协议时表头也没协议）。
        static void CheckHeadIndex()
        {
            List<CreditSource> same = Many(Dl(900, "P01"), Dl(800, "P01"));
            Expect("head same plan first", SaleCredit.HeadIndex(same) == 0);
            Expect("head same blank", SaleCredit.HeadIndex(Many(Dl(900, ""), Dl(800, " "))) == 0);
            List<CreditSource> mixed = Many(Dl(100, ""), Dl(300, "P07"), Dl(200, ""));
            Expect("head newest plan", SaleCredit.HeadIndex(mixed) == 1);
            Expect("head newest blank", SaleCredit.HeadIndex(Many(Dl(100, ""), Dl(300, "P07"), Dl(400, ""))) == 2);
            Expect("head case insensitive", SaleCredit.HeadIndex(Many(Dl(100, "p07"), Dl(300, "P07"))) == 0);
            // 最新的那张是开票后协议：发票立账，立账日按发票日期；其余没协议的来源不参与。
            CreditSource head = mixed[1];
            CreditDecision d = SaleCredit.ForInvoice(head, Terms("P07", 1, 3, 60), "2026-12-12", false);
            Expect("mixed head bill", d.Action == CreditAction.Set && Is(d, "1", "2026-12-15", "60", "2027-02-13"));
            FakeDom dom = Fake("cgatheringplan", "", "bcredit", "0");
            SaleCredit.WritePlan(dom, head.Plan);
            SaleCredit.Write(dom, d);
            Expect("mixed dom plan", dom.Get("cgatheringplan") == "P07" && DomIs(dom, "1", "2026-12-15", "60", "2027-02-13"));
            FakeDom none = Fake("cgatheringplan", "P07");
            SaleCredit.WritePlan(none, "");
            Expect("mixed dom plan cleared", !none.Has("cgatheringplan"));
            // 表头取的不是抄来三列的那张时，发货后协议的发票按那张的发货日期补算，不用别张抄来的日期。
            CreditDecision dated = SaleCredit.ForInvoice(Src("P01", "2026-09-10", "2026-10-10"), Terms("P01", 0, 3, 30), "2026-12-14", false);
            Expect("head not copied recomputed", dated.Action == CreditAction.Set && Is(dated, "0", "2026-09-13", "30", "2026-10-13"));
        }

        // 发票要立账而来源发货单已立账：重复立账。
        static void CheckDoubleCredit()
        {
            CreditDecision bill = SaleCredit.ForInvoice(Src("P07", "2026-12-10", ""), Terms("P07", 1, 3, 60), "2026-12-14", true);
            CreditDecision keep = SaleCredit.ForInvoice(Src("P01", "2026-09-10", "2026-10-10"), Terms("P01", 0, 3, 30), "2026-12-14", true);
            CreditSource done = Dl(500, "P07");
            done.DispCredit = true;
            Expect("double refused", SaleCredit.DoubleCredit(bill, Many(Dl(400, ""), done)).Contains("500"));
            Expect("double single ok", SaleCredit.DoubleCredit(bill, Many(Dl(400, "P07"), Dl(500, "P07"))).Length == 0);
            Expect("double keep ok", SaleCredit.DoubleCredit(keep, Many(done)).Length == 0);
        }

        // 改单据日期：iLZYJ=0 发货单按新日期立账（款到发货到期日跟着发货日期走），iLZYJ=1 发货单仍清空；开票后发票按新发票日期；发货后发票不动。
        static void CheckEdit()
        {
            CreditDecision prepaid = SaleCredit.ForDispatch("P09", Terms("P09", 0, 0, 0), "2026-12-20");
            Expect("edit prepaid dispatch", Is(prepaid, "1", "2026-12-20", "0", "2026-12-20"));
            CreditDecision bill = SaleCredit.ForInvoiceEdit("P07", Terms("P07", 1, 3, 60), "2026-12-20");
            Expect("edit bill invoice", bill.Action == CreditAction.Set && Is(bill, "1", "2026-12-23", "60", "2027-02-21"));
            Expect("edit ship invoice keeps", SaleCredit.ForInvoiceEdit("P01", Terms("P01", 0, 3, 30), "2026-12-20").Action == CreditAction.Keep);
            Refuse("edit missing agreement", "P99", delegate { SaleCredit.ForInvoiceEdit("P99", Terms("P99", -2, 0, 0), "2026-12-20"); });
        }

        // 发货单：iLZYJ=0 立账（发货日期 + iPLNum、账期 dblZQNum、到期日 = 立账日 + 账期）；款到发货三列都是发货日期；iLZYJ=1 清空。
        static void CheckDispatch()
        {
            CreditDecision d = SaleCredit.ForDispatch("P01", Terms("P01", 0, 3, 30), "2026-12-01");
            Expect("disp set", d.Action == CreditAction.Set && Is(d, "1", "2026-12-04", "30", "2027-01-03"));
            CreditDecision pay = SaleCredit.ForDispatch("P09", Terms("P09", 0, 0, 0), "2026-12-02");
            Expect("disp prepaid", Is(pay, "1", "2026-12-02", "0", "2026-12-02"));
            CreditDecision after = SaleCredit.ForDispatch("P07", Terms("P07", 1, 3, 60), "2026-12-12");
            Expect("disp after bill", after.Action == CreditAction.Clear && after.Flag == "0");
            FakeDom dom = Fake("bcredit", "1", "dcreditstart", "2026-09-10", "icreditdays", "30", "dgatheringdate", "2026-10-10");
            SaleCredit.Write(dom, after);
            Expect("disp dom cleared", DomIs(dom, "0", null, null, null));
            FakeDom set = Fake("cgatheringplan", "P01");
            SaleCredit.Write(set, d);
            Expect("disp dom set", DomIs(set, "1", "2026-12-04", "30", "2027-01-03"));
        }

        // 发票，协议 iLZYJ=0：bcredit=0，保留发货单的三列；发货单没有到期日（旧桥生的发货单）时按发货日期补算。
        static void CheckInvoiceAfterShip()
        {
            CreditDecision keep = SaleCredit.ForInvoice(Src("P01", "2026-09-10", "2026-10-10"), Terms("P01", 0, 3, 30), "2026-12-14", true);
            Expect("inv keep", keep.Action == CreditAction.Keep && keep.Flag == "0");
            FakeDom dom = Fake("bcredit", "1", "dcreditstart", "2026-09-13", "icreditdays", "30", "dgatheringdate", "2026-10-10");
            SaleCredit.Write(dom, keep);
            Expect("inv keep dom", DomIs(dom, "0", "2026-09-13", "30", "2026-10-10"));
            CreditDecision fill = SaleCredit.ForInvoice(Src("P09", "2026-12-04", ""), Terms("P09", 0, 0, 0), "2026-12-14", true);
            Expect("inv fill", fill.Action == CreditAction.Set && Is(fill, "0", "2026-12-04", "0", "2026-12-04"));
        }

        // 发票，协议 iLZYJ=1：bcredit=1，发票日期 + iPLNum、账期、到期日（例：12-12 → 12-15 → 2027-02-13）。
        static void CheckInvoiceAfterBill()
        {
            CreditDecision d = SaleCredit.ForInvoice(Src("P07", "2026-12-10", ""), Terms("P07", 1, 3, 60), "2026-12-12", true);
            Expect("bill set", d.Action == CreditAction.Set && Is(d, "1", "2026-12-15", "60", "2027-02-13"));
            CreditDecision leap = SaleCredit.ForInvoice(Src("P08", "2028-02-01", ""), Terms("P08", 1, 2, 3), "2028-02-27", true);
            Expect("bill leap", Is(leap, "1", "2028-02-29", "3", "2028-03-03"));
            // 发货单已有三列（异常数据）也不影响：立账的是发票。
            CreditDecision dated = SaleCredit.ForInvoice(Src("P07", "2026-12-10", "2026-12-10"), Terms("P07", 1, 3, 60), "2026-12-12", true);
            Expect("bill ignores copied", Is(dated, "1", "2026-12-15", "60", "2027-02-13"));
        }

        static void CheckNoPlan()
        {
            Expect("no plan disp", SaleCredit.ForDispatch("  ", null, "2026-12-14").Action == CreditAction.Clear);
            CreditDecision inv = SaleCredit.ForInvoice(Src("", "2026-12-14", "2026-12-14"), null, "2026-12-14", true);
            Expect("no plan inv", inv.Action == CreditAction.Clear && inv.Flag == "0");
            Expect("null source", SaleCredit.ForInvoice(null, null, "2026-12-14", true).Action == CreditAction.Clear);
        }

        // 协议不存在、立账依据不明、条款不是纯天数：409，不猜。只有要算日期的路径才查条款是否纯天数。
        static void CheckRefusals()
        {
            Refuse("missing agreement", "P99", delegate { SaleCredit.ForDispatch("P99", Terms("P99", -2, 0, 0), "2026-12-14"); });
            Refuse("unknown basis", "P98", delegate { SaleCredit.ForInvoice(Src("P98", "2026-12-14", ""), Terms("P98", -1, 3, 30), "2026-12-14", true); });
            CreditTerms monthly = Terms("P05", 1, 3, 30);
            monthly.Plain = false;
            Refuse("non plain invoice", "P05", delegate { SaleCredit.ForInvoice(Src("P05", "2026-12-14", ""), monthly, "2026-12-14", true); });
            CreditTerms shipMonthly = Terms("P06", 0, 3, 30);
            shipMonthly.Plain = false;
            Refuse("non plain dispatch", "P06", delegate { SaleCredit.ForDispatch("P06", shipMonthly, "2026-12-14"); });
            Refuse("non plain fill", "P06", delegate { SaleCredit.ForInvoice(Src("P06", "2026-12-14", ""), shipMonthly, "2026-12-14", true); });
            // 不用算日期的路径不看条款是否纯天数。
            Expect("keep ignores plain", SaleCredit.ForInvoice(Src("P06", "2026-12-14", "2026-12-20"), shipMonthly, "2026-12-14", true).Action == CreditAction.Keep);
            Expect("dispatch after bill ignores plain", SaleCredit.ForDispatch("P05", monthly, "2026-12-14").Action == CreditAction.Clear);
        }

        static void CheckParseTerms()
        {
            Expect("parse none", !SaleCredit.ParseTerms("P01", null).Found);
            CreditTerms ok = SaleCredit.ParseTerms("P07", Row("1", "0", "3", "60.00000000"));
            Expect("parse ok", ok.Found && ok.Basis == 1 && ok.Plain && ok.Offset == 3 && ok.Days == 60);
            Expect("parse month", !SaleCredit.ParseTerms("P07", Row("1", "1", "3", "60")).Plain);
            Expect("parse fraction", !SaleCredit.ParseTerms("P07", Row("1", "0", "3", "60.5")).Plain);
            Expect("parse huge", !SaleCredit.ParseTerms("P07", Row("1", "0", "3", "99999999999999999999")).Plain);
            Expect("parse negative", !SaleCredit.ParseTerms("P07", Row("1", "0", "-1", "60")).Plain);
            Expect("parse null basis", SaleCredit.ParseTerms("P07", Row("", "0", "3", "60")).Basis == -1);
            Expect("parse blank terms", !SaleCredit.ParseTerms("P07", Row("1", "", "3", "60")).Plain);
        }

        // 多来源发票：bcredit 不同、或都立账而日期不同才冲突；都不立账时不比较。
        static void CheckConflict()
        {
            CreditDecision keep = SaleCredit.ForInvoice(Src("P01", "2026-09-10", "2026-10-10"), Terms("P01", 0, 3, 30), "2026-12-14", true);
            CreditDecision clear = SaleCredit.ForInvoice(Src("", "2026-09-10", ""), null, "2026-12-14", true);
            CreditDecision bill = SaleCredit.ForInvoice(Src("P07", "2026-12-10", ""), Terms("P07", 1, 3, 60), "2026-12-14", true);
            CreditDecision bill90 = SaleCredit.ForInvoice(Src("P08", "2026-12-10", ""), Terms("P08", 1, 3, 90), "2026-12-14", true);
            CreditDecision billAgain = SaleCredit.ForInvoice(Src("P17", "2026-12-11", ""), Terms("P17", 1, 3, 60), "2026-12-14", true);
            Expect("same keep/clear", SaleCredit.Conflict(keep, clear).Length == 0);
            Expect("same bill/bill", SaleCredit.Conflict(bill, billAgain).Length == 0);
            Expect("flag differs", SaleCredit.Conflict(keep, bill).Length > 0 && SaleCredit.Conflict(bill, clear).Length > 0);
            Expect("dates differ", SaleCredit.Conflict(bill, bill90).Length > 0);
        }

        static void CheckBadDate()
        {
            Bad("bad date slash", delegate { SaleCredit.ForDispatch("P01", Terms("P01", 0, 3, 30), "2026/12/12"); });
            Bad("bad date empty", delegate { SaleCredit.ForInvoice(Src("P07", "2026-12-10", ""), Terms("P07", 1, 3, 60), "", true); });
            Bad("bad head date", delegate { SaleCredit.CheckHeadDate("2026-12-14T00:00:00"); });
            SaleCredit.CheckHeadDate("");
            SaleCredit.CheckHeadDate("2026-12-14");
        }

        static bool Is(CreditDecision d, string flag, string start, string days, string due)
        {
            return d.Flag == flag && d.Start == start && d.Days == days && d.Due == due;
        }

        // null = 该属性不在 DOM 上。
        static bool DomIs(FakeDom dom, string flag, string start, string days, string due)
        {
            return dom.Get("bcredit") == flag && dom.Get("dcreditstart") == start && dom.Get("icreditdays") == days
                && dom.Get("dgatheringdate") == due;
        }

        static CreditSource Dl(int id, string plan)
        {
            CreditSource s = Src(plan, "2026-12-01", "");
            s.DlId = id;
            return s;
        }

        static List<CreditSource> Many(params CreditSource[] items)
        {
            return new List<CreditSource>(items);
        }

        static CreditSource Src(string plan, string date, string due)
        {
            CreditSource s = new CreditSource();
            s.Plan = plan;
            s.DispDate = date;
            s.DispDue = due;
            return s;
        }

        // basis -2 = 协议不存在。
        static CreditTerms Terms(string code, int basis, int offset, int days)
        {
            CreditTerms t = new CreditTerms();
            t.Code = code;
            t.Found = basis != -2;
            t.Basis = basis < 0 ? -1 : basis;
            t.Plain = true;
            t.Offset = offset;
            t.Days = days;
            return t;
        }

        static Dictionary<string, object> Row(string basis, string lzfs, string offset, string days)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["iLZYJ"] = basis;
            row["iLZFS"] = lzfs;
            string[] zero = new string[] { "iMon", "iDay1", "iDay2", "iDay3", "iLZJZ", "iZQ", "iGDSZR1", "iGDSZR2", "iGDSZR3" };
            for (int i = 0; i < zero.Length; i++)
            {
                row[zero[i]] = "0";
            }
            row["iPLNum"] = offset;
            row["dblZQNum"] = days;
            return row;
        }

        static FakeDom Fake(params string[] pairs)
        {
            FakeDom dom = new FakeDom();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                dom.Set(pairs[i], pairs[i + 1]);
            }
            return dom;
        }

        delegate void Act();

        static void Refuse(string name, string code, Act act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name + " status=" + ex.Status, ex.Status == 409 && ex.Code == "state_mismatch" && ex.Message.Contains(code));
                return;
            }
            throw new InvalidOperationException("sale_credit " + name);
        }

        static void Bad(string name, Act act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name + " field=" + ex.Field, ex.Status == 400 && ex.Code == "bad_request" && ex.Field == "head.ddate");
                return;
            }
            throw new InvalidOperationException("sale_credit " + name);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("sale_credit " + name);
            }
        }

        sealed class FakeDom : ICreditDom
        {
            readonly Dictionary<string, string> attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public void Set(string name, string value)
            {
                attrs[name] = value;
            }

            public void Clear(string name)
            {
                attrs.Remove(name);
            }

            internal bool Has(string name)
            {
                return attrs.ContainsKey(name);
            }

            internal string Get(string name)
            {
                string val;
                return attrs.TryGetValue(name, out val) ? val : null;
            }
        }
    }
}
