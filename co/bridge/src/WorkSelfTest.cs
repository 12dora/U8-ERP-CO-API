using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的待制单清单 arap_pending_vouchers、系统选项 options 部分（不连库）：路由与规则、参数校验与缺省、
    // 单据类型和主键对应与 arap/voucher 一致、可制单的处理方式与 arap/process/voucher 一致、制单条件判断、金额、
    // SQL 的 ? 与参数一一对应。游标、口令类选项和 SQL 见 WorkSqlSelfTest。
    internal static class WorkSelfTest
    {
        const string Local = "人民币";
        static readonly PendDetail None = new PendDetail();

        public static void Run()
        {
            CheckRoutes();
            CheckParse();
            CheckRange();
            CheckKinds();
            CheckStyles();
            CheckGateRoute();
            CheckBills();
            CheckBatches();
            WorkDetailSelfTest.Run();
            CheckAmounts();
            WorkSqlSelfTest.Run();
        }

        static void CheckRoutes()
        {
            Expect("work names", ReportsWorkReq.Names.Length == 2 && ReportsFamilies.Owns("arap_pending_vouchers")
                && ReportsFamilies.Owns("options"));
            string[] list = ReportsWorkReq.Specs[0];
            string[] options = ReportsWorkReq.Specs[1];
            Expect("work spec list", Array.IndexOf(list, "after") > 0 && Array.IndexOf(list, "kind") > 0);
            Expect("work spec options", Array.IndexOf(options, "after") < 0 && Array.IndexOf(options, "limit") < 0
                && Array.IndexOf(options, "fiscal_year") > 0);
            Expect("work sub", Reports.SubOf("arap_pending_vouchers", Body("flag", "AP")) == "AP"
                && Reports.SubOf("arap_pending_vouchers", Body("flag", "AR")) == "AR"
                && Reports.SubOf("options", Body("sys_id", "AR")) == "GL");
            ExpectRule("arap_pending_vouchers", Body("flag", "AR"), "report:arap_pending_vouchers:ar", "AR0402");
            ExpectRule("arap_pending_vouchers", Body("flag", "AP"), "report:arap_pending_vouchers:ap", "AP0402");
            ExpectRule("options", Body(null, null), "report:options", "GL010801");
            ExpectRule("options", Body("sys_id", "GL"), "report:options", "GL010801");
            ExpectRule("options", Body("sys_id", "AR"), "report:options:ar", "AR0808");
            foreach (string[] one in ReportsOptionsReq.Systems)
            {
                ExpectRule("options", Body("sys_id", one[0]), ReportsOptionsReq.KeyOf(one[0]), one[1]);
            }
            Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>> map =
                new Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>>();
            ReportsWorkReq.AddRunners(map);
            Expect("work runners", map.Count == 2);
        }

        static void ExpectRule(string name, Dictionary<string, object> body, string key, string auth)
        {
            WorkItem item = new WorkItem();
            item.Path = Requests.ReportRoot + name;
            item.Body = body;
            PermRule rule = PermRegistry.Find(item);
            Expect("work rule " + key, rule != null && rule.Key == key && rule.Auths.Length == 1 && rule.Auths[0] == auth);
        }

        static void CheckParse()
        {
            PendListArgs a = ReportsArapPendReq.Parse(Body("flag", "AR"));
            Expect("pend default", a.Limit == 50 && a.Kind == "" && a.Partner == "" && a.After == null && a.DateFrom == "");
            Refused("pend no flag", Body(null, null), "flag", false);
            Refused("pend flag", Body("flag", "ar"), "flag", false);
            Refused("pend kind", With("kind", "bill2"), "kind", false);
            Refused("pend partner", With("partner", "  "), "partner", false);
            Refused("pend limit 0", With("limit", 0), "limit", false);
            Refused("pend limit 201", With("limit", 201), "limit", false);
            Refused("pend date", With("date_from", "2026/01/01"), "date_from", false);
            Refused("pend year", With("date_to", "9999-12-31"), "date_to", false);
            Refused("pend order", Dates("2026-03-02", "2026-03-01"), "date_from", false);
            Refused("pend wide", Dates("2025-01-01", "2026-01-02"), "date_to", false);
            ReportsArapPendReq.Parse(Dates("2024-01-01", "2024-12-31"));
            Refused("pend cursor", With("after", "abc"), "after", false);
            Refused("pend cursor base64", With("after", "!!!!"), "after", false);
            Refused("pend cursor type", With("after", 1), "after", false);
            Refused("pend cursor key 1", With("after", Reports.Cursor("2026-01-01", "1", "", "B")), "after", false);
            Refused("pend cursor key 2", With("after", Reports.Cursor("2026-01-01", "1", "A", "")), "after", false);
            Refused("pend cursor rank", With("after", Reports.Cursor("2026-01-01", "4", "A", "B")), "after", false);
            Refused("pend cursor date", With("after", Reports.Cursor("x", "1", "A", "B")), "after", false);

            OptionsArgs o = ReportsOptionsReq.Parse(Body(null, null));
            Expect("options default", o.SysId == "GL" && o.Names.Length == 0 && o.Year == 0);
            o = ReportsOptionsReq.Parse(Body("names", new object[] { " bXJLL " }));
            Expect("options names", o.Names.Length == 1 && o.Names[0] == "bXJLL");
            Refused("options sys", Body("sys_id", "MO"), "sys_id", true);
            Refused("options sys case", Body("sys_id", "gl"), "sys_id", true);
            Refused("options empty", Body("names", new object[0]), "names", true);
            Refused("options 201", Body("names", Many(201)), "names", true);
            Refused("options name", Body("names", new object[] { 1 }), "names.0", true);
            Refused("options year", Body("fiscal_year", 1999), "fiscal_year", true);
            ReportsOptionsReq.Parse(Body("names", Many(200)));
        }

        static void CheckRange()
        {
            PendListArgs a = ReportsArapPendReq.Parse(Body("flag", "AR"));
            ReportsArapPendReq.Range(a, "2024-02-10");
            Expect("range month", a.DateFrom == "2024-02-01" && a.DateTo == "2024-02-29");
            Expect("range next", ReportsArapPendReq.NextDay("2024-12-31") == "2025-01-01");
            PendListArgs open = ReportsArapPendReq.Parse(With("date_from", "2024-01-01"));
            ReportsArapPendReq.Range(open, "2024-03-05");
            Expect("range open", open.DateFrom == "2024-01-01" && open.DateTo == "2024-03-31");
            PendListArgs wide = ReportsArapPendReq.Parse(With("date_from", "2022-01-01"));
            try
            {
                ReportsArapPendReq.Range(wide, "2024-03-05");
                Expect("range wide", false);
            }
            catch (BridgeException ex)
            {
                Expect("range wide", ex.Status == 400);
            }
        }

        // 单据类型：arap/voucher 接受的每个 type 都能从往来明细的单据类型反查出来，且有主键列。
        static void CheckKinds()
        {
            foreach (string flag in new string[] { "AR", "AP" })
            {
                foreach (string kind in flag == "AP" ? ArapVoucherReq.ApKinds : ArapVoucherReq.ArKinds)
                {
                    Expect("kind flag " + kind, ArapVoucherReq.FlagOf(kind) == flag && PendGate.IdColumn(kind) != null);
                    string[] types = ArapVoucherDoc.Types(kind);
                    Expect("kind types " + kind, types.Length > 0);
                    foreach (string type in types)
                    {
                        Expect("kind of " + flag + type, PendGate.KindOf(flag, type) == kind);
                    }
                    Dictionary<string, object> body = Body("flag", flag);
                    body["type"] = kind;
                    body["id"] = 1;
                    Expect("kind accepted " + kind, ArapVoucherReq.Parse(body).Kind == kind);
                }
                Expect("kind none " + flag, PendGate.KindOf(flag, "50") == null && PendGate.IdColumn(null) == null);
            }
        }

        // 测试账套上能交给 arap/process/voucher 的处理方式集合，正好是 ArapProcVoucherReq.Styles。
        static void CheckStyles()
        {
            List<string> reached = new List<string>();
            foreach (string flag in new string[] { "AR", "AP" })
            {
                PendGate gate = Gate(flag, true, false);
                foreach (string prefix in ArapProcVoucherReq.PrefixesOf(flag))
                {
                    foreach (string style in ArapProcVoucherReq.Styles)
                    {
                        if (gate.Route(style, prefix + "1") == null && !reached.Contains(style))
                        {
                            reached.Add(style);
                        }
                    }
                }
            }
            Expect("styles all", reached.Count == ArapProcVoucherReq.Styles.Length);
            foreach (string style in ArapProcVoucherReq.Styles)
            {
                Expect("style " + style, reached.Contains(style));
            }
        }

        static void CheckGateRoute()
        {
            PendGate prod = Gate("AR", false, false);
            Expect("route plain", prod.Route("9N", "HRAR1") == null && prod.Route("9I", "YCFAP1") == null);
            Expect("route unknown", prod.Route("9K", "HRAR1") == PendGate.NoStyle);
            Expect("route mismatch", prod.Route("9N", "BZAR1") == PendGate.NoStyle && prod.Route("9N", "XX1") != null);
            Expect("route other side", prod.Route("9J", "FCYAR1") != null);
            Expect("route test only", prod.Route("9M", "SYRAR1") != null && prod.Route("9G", "HZAR1") != null
                && prod.Route("9F", "HZAR1") != null);
            // 核销 9P 已接入 U8 制单引擎，升为第一级写入（正式账套也可走路由）。
            Expect("route 9p tier1", prod.Route("9P", "HXAR1") == null);
            PendGate ap = Gate("AP", true, false);
            Expect("route ap notes", ap.Route("9A", "PJJAP1") == null && ap.Route("9E", "PJBAP1") != null);
        }

        static void CheckBills()
        {
            PendGate gate = Gate("AR", false, false);
            Expect("bill ok", gate.Bill("sale_invoice", "A1", 7, Facts(Fact("AR", "26"))) == null);
            Expect("bill kind", gate.Bill(null, "A1", 7, Facts(Fact("AR", "50"))) == PendGate.NoKind);
            Expect("bill head", gate.Bill("sale_invoice", "A1", 0, Facts(Fact("AR", "26"))) == PendGate.NoHead);
            Expect("bill empty", gate.Bill("sale_invoice", "A1", 7, new List<PendFact>()) != null);
            PendFact foreign = Fact("AR", "26");
            foreign.Currency = "美元";
            foreign.Rate = 7m;
            Expect("bill fx ok", gate.Bill("sale_invoice", "A1", 7, Facts(foreign)) == null);
            foreign.Rate = 0m;
            Expect("bill fx no rate", gate.Bill("sale_invoice", "A1", 7, Facts(foreign)) != null);
            PendFact red = Fact("AR", "49");
            red.Red = true;
            Expect("bill refund", gate.Bill("ar_refund", "A1", 7, Facts(red)) == null);
            Expect("bill red ok", gate.Bill("sale_invoice", "A1", 7, Facts(red)) == null);
            PendFact done = Fact("AR", "26");
            done.Pz = "AR0000000000001";
            Expect("bill done", gate.Bill("sale_invoice", "A1", 7, Facts(Fact("AR", "26"), done)) != null);
            Expect("bill cash prod exact text", gate.Bill("sale_invoice", "A1", 7, Facts(Fact("AR", "26"), Fact("AR", "XJ")))
                == ArapVoucherDoc.CashSettledText);
            Expect("bill cash xj only prod refused", gate.Bill("sale_invoice", "A1", 7, Facts(Fact("AR", "XJ")))
                == ArapVoucherDoc.NoRowsText);
            PendGate apProd = Gate("AP", false, false);
            Expect("bill cash xj only ap prod refused", apProd.Bill("purchase_invoice", "P1", 8, Facts(Fact("AP", "XJ")))
                == ArapVoucherDoc.NoRowsText);
            PendGate testGate = Gate("AR", true, false);
            Expect("bill cash test ok", testGate.Bill("sale_invoice", "A1", 7, Facts(Fact("AR", "26"), Fact("AR", "XJ"))) == null);
            Expect("bill cash xj only test ok", testGate.Bill("sale_invoice", "A1", 7, Facts(Fact("AR", "XJ"))) == null);
            Expect("bill recovered", gate.Bill("ar_receipt", "A1", 7, Facts(Fact("AR", "48"), Fact("AR", "9H"))) != null);
            Expect("bill closed", Gate("AR", false, true).Bill("sale_invoice", "A1", 7, Facts(Fact("AR", "26"))) != null);
        }

        static void CheckBatches()
        {
            PendGate gate = Gate("AR", false, false);
            Expect("batch pair", gate.Batch("9I", "YCFAP1", Facts(Fact("AR", "9I"), Fact("AP", "9I")), None) == null);
            Expect("batch one side", gate.Batch("9I", "YCFAP1", Facts(Fact("AR", "9I")), None) != null);
            Expect("batch own", gate.Batch("9N", "HRAR1", Facts(Fact("AR", "9N")), None) == null);
            Expect("batch other", gate.Batch("9N", "HRAR1", Facts(Fact("AR", "9N"), Fact("AP", "9N")), None) != null);
            Expect("batch gone", gate.Batch("9N", "HRAR1", new List<PendFact>(), None) != null);
            PendFact done = Fact("AR", "9N");
            done.Pz = "AR0000000000001";
            Expect("batch done", gate.Batch("9N", "HRAR1", Facts(Fact("AR", "9N"), done), None) != null);
            PendFact foreign = Fact("AR", "9N");
            foreign.Currency = "美元";
            Expect("batch fx", gate.Batch("9N", "HRAR1", Facts(foreign), None) != null);
            foreign.Style = "9M";
            Expect("batch fx gain", gate.Batch("9M", "SYRAR1", Facts(foreign), None) == null);
            Expect("batch closed", Gate("AR", false, true).Batch("9N", "HRAR1", Facts(Fact("AR", "9N")), None) != null);
        }

        static void CheckAmounts()
        {
            Expect("amt invoice", ReportsArapPend.BillAmount("AR", "sale_invoice", Sums("dm0", "5")) == 5m);
            Expect("amt receipt", ReportsArapPend.BillAmount("AR", "ar_receipt", Sums("cm0", "5")) == 5m);
            Expect("amt refund", ReportsArapPend.BillAmount("AR", "ar_refund", Sums("cm0", "-5")) == 5m);
            Expect("amt ap invoice", ReportsArapPend.BillAmount("AP", "purchase_invoice", Sums("cm0", "5")) == 5m);
            Expect("amt payment", ReportsArapPend.BillAmount("AP", "ap_payment", Sums("dm0", "5")) == 5m);
            Expect("amt ap refund", ReportsArapPend.BillAmount("AP", "ap_refund", Sums("dm0", "-5")) == 5m);
            Expect("amt red", ReportsArapPend.BillAmount("AR", "sale_invoice", Sums("dm0", "-5")) == -5m);
            Dictionary<string, object> offset = Sums("cp", "8");
            offset["cn"] = "-8";
            Expect("amt offset", ReportsArapPend.BatchAmount("AR", "9N", offset) == 8m);
            Expect("amt negative", ReportsArapPend.BatchAmount("AR", "9A", Sums("cn", "-8")) == -8m);
            Expect("amt gain", ReportsArapPend.BatchAmount("AR", "9M", Sums("cp", "3")) == -3m
                && ReportsArapPend.BatchAmount("AP", "9M", Sums("cp", "3")) == 3m);
            Expect("amt provision", ReportsArapPend.BatchAmount("AR", "9F", Sums("dn", "-2")) == -2m);
        }

        internal static PendGate Gate(string flag, bool test, bool closed)
        {
            WorkItem item = new WorkItem();
            item.Acc = "998";
            item.Config = new BridgeConfig();
            if (test)
            {
                item.Config.EnableReplicatedWrites = true;
                item.Config.TestAccounts = new string[] { "998" };
            }
            return new PendGate(item, flag, Local, delegate(string ledger, int year, int period) { return closed; });
        }

        internal static PendFact Fact(string ledger, string style)
        {
            PendFact f = new PendFact();
            f.Ledger = ledger;
            f.Style = style;
            f.Currency = Local;
            f.Period = 3;
            f.Year = 2024;
            f.Count = 1;
            return f;
        }

        internal static List<PendFact> Facts(params PendFact[] facts)
        {
            return new List<PendFact>(facts);
        }

        static Dictionary<string, object> Sums(string key, string value)
        {
            return Body(key, value);
        }

        static object[] Many(int count)
        {
            object[] names = new object[count];
            for (int i = 0; i < count; i++)
            {
                names[i] = "n" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            return names;
        }

        internal static Dictionary<string, object> Body(string key, object value)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            if (key != null)
            {
                body[key] = value;
            }
            return body;
        }

        // flag=AR 另带一个字段。
        static Dictionary<string, object> With(string key, object value)
        {
            Dictionary<string, object> body = Body("flag", "AR");
            body[key] = value;
            return body;
        }

        static Dictionary<string, object> Dates(string from, string to)
        {
            Dictionary<string, object> body = With("date_from", from);
            body["date_to"] = to;
            return body;
        }

        static void Refused(string name, Dictionary<string, object> body, string field, bool options)
        {
            try
            {
                ReportsWorkReq.Check(options ? "options" : "arap_pending_vouchers", body);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && (field == null || ex.Field == field));
                return;
            }
            Expect(name, false);
        }

        internal static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
