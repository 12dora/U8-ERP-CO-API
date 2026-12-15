using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace U8Co
{
    // --selftest 的单据画像部分（SaleParityProfile、SaleParityProfileConfig、SaleParityProfileRoute、SaleParityProfileSql）。不连库、不建 COM。
    internal static class SaleParityProfileSelfTest
    {
        public static void Run()
        {
            CheckClassify();
            CheckProtected();
            CheckSkipCsv();
            CheckProfileGuard();
            CheckNormAndEvaluate();
            CheckConfigParseAndDir();
            CheckRouteAndSql();
        }

        static void CheckClassify()
        {
            Expect("small n unknown", SaleParityProfile.Classify(Counts(29, 0, 0, 0, 100)) == SaleParityProfile.ClassUnknown);
            Expect("99% copy", SaleParityProfile.Classify(Counts(99, 1, 0, 0, 50)) == SaleParityProfile.ClassCopy);
            Expect("98% mixed", SaleParityProfile.Classify(Counts(98, 2, 0, 0, 50)) == SaleParityProfile.ClassMixed);
            Expect("30 all same copy", SaleParityProfile.Classify(Counts(30, 0, 0, 0, 0)) == SaleParityProfile.ClassCopy);
            Expect("0 same own", SaleParityProfile.Classify(Counts(0, 0, 20, 20, 10)) == SaleParityProfile.ClassOwn);
            Expect("1% same own", SaleParityProfile.Classify(Counts(1, 99, 0, 0, 0)) == SaleParityProfile.ClassOwn);
            Expect("2% same mixed", SaleParityProfile.Classify(Counts(2, 98, 0, 0, 0)) == SaleParityProfile.ClassMixed);
            Expect("80% same mixed", SaleParityProfile.Classify(Counts(732, 0, 186, 0, 99)) == SaleParityProfile.ClassMixed);
            Expect("98.6% same mixed", SaleParityProfile.Classify(Counts(427, 5, 1, 0, 1455)) == SaleParityProfile.ClassMixed);
            Expect("diff dominant mixed", SaleParityProfile.Classify(Counts(275, 524, 23, 0, 92)) == SaleParityProfile.ClassMixed);
        }

        static void CheckProtected()
        {
            string[] head = new string[]
            {
                "ccuscode", "ccusname", "cbustype", "cstcode", "cdepcode", "cpersoncode", "iexchrate", "cexch_name", "itaxrate",
                "cbcode", "bcredit", "cgatheringplan", "dcreditstart", "icreditdays", "dgatheringdate", "csaleout",
                "id", "dlid", "sbvid", "cdlcode", "csbvcode", "cdefine1", "CDEFINE22", "chdefine3", "cbdefine5"
            };
            for (int i = 0; i < head.Length; i++)
            {
                Expect("protect head " + head[i], SaleParityProfile.IsProtected(true, head[i]));
            }
            string[] body = new string[] { "cinvcode", "cinvname", "citemname", "iquantity", "isaleoutid", "cbsaleout", "itaxrate", "cdefine22", "cbdefine1" };
            for (int i = 0; i < body.Length; i++)
            {
                Expect("protect body " + body[i], SaleParityProfile.IsProtected(false, body[i]));
            }
            Expect("skippable csysbarcode", !SaleParityProfile.IsProtected(true, "csysbarcode"));
            Expect("skippable itb", !SaleParityProfile.IsProtected(false, "itb"));
            Expect("skippable bgsp", !SaleParityProfile.IsProtected(false, "bgsp"));
            Expect("skippable caddcode", !SaleParityProfile.IsProtected(true, "caddcode"));
        }

        static void CheckSkipCsv()
        {
            ParityProfile p = new ParityProfile();
            p.Route = SaleParityProfile.RouteInvoiceFromDispatch;
            AddCol(p, "head.bcredit", SaleParityProfile.ClassOwn, Counts(0, 0, 40, 40, 20));
            AddCol(p, "head.csysbarcode", SaleParityProfile.ClassOwn, Counts(0, 50, 0, 0, 0));
            AddCol(p, "head.cdefine10", SaleParityProfile.ClassOwn, Counts(0, 50, 0, 0, 0));
            AddCol(p, "head.cbcode", SaleParityProfile.ClassOwn, Counts(0, 40, 0, 5, 0));
            AddCol(p, "head.ccuscode", SaleParityProfile.ClassCopy, Counts(100, 0, 0, 0, 0));
            AddCol(p, "head.caddcode", SaleParityProfile.ClassMixed, Counts(427, 5, 1, 0, 1455));
            AddCol(p, "head.cdefine2", SaleParityProfile.ClassMixed, Counts(732, 0, 186, 0, 99));
            AddCol(p, "body.itb", SaleParityProfile.ClassOwn, Counts(0, 0, 50, 0, 0));
            AddCol(p, "body.imoney", SaleParityProfile.ClassOwn, Counts(0, 40, 0, 0, 0));

            string headSkip = SaleParityProfile.SkipCsv(p, true, "sbvid,csbvcode");
            Expect("skip csysbarcode", HasCsv(headSkip, "csysbarcode"));
            Expect("protect bcredit", !HasCsv(headSkip, "bcredit"));
            Expect("protect cdefine10", !HasCsv(headSkip, "cdefine10"));
            Expect("protect cbcode", !HasCsv(headSkip, "cbcode"));
            Expect("keep copy ccuscode", !HasCsv(headSkip, "ccuscode"));
            Expect("keep mixed caddcode", !HasCsv(headSkip, "caddcode"));
            Expect("keep mixed cdefine2", !HasCsv(headSkip, "cdefine2"));
            Expect("base kept", HasCsv(headSkip, "sbvid") && HasCsv(headSkip, "csbvcode"));

            string bodySkip = SaleParityProfile.SkipCsv(p, false, "autoid");
            Expect("skip body itb", HasCsv(bodySkip, "itb"));
            Expect("protect body imoney", !HasCsv(bodySkip, "imoney"));
            Expect("null profile base", SaleParityProfile.SkipCsv(null, true, "id") == "id");

            List<string> shown = SaleParityProfile.SkippedColumns(p);
            Expect("skipped list", shown.Count == 2 && shown[0] == "body.itb" && shown[1] == "head.csysbarcode");
            Dictionary<string, object> map = p.ToMap();
            Expect("skipped in map", ((List<string>)map["skipped"]).Count == 2);
        }

        static void CheckProfileGuard()
        {
            List<ParityViolation> ok = SaleParity.GuardProfile(delegate { return new List<ParityViolation>(); });
            Expect("guard pass through", ok.Count == 0);
            List<ParityViolation> failed = SaleParity.GuardProfile(delegate
            {
                throw new InvalidOperationException("sql broke");
            });
            Expect("guard profile_error", failed.Count == 1 && failed[0].Rule == SaleParityProfile.RuleError
                && failed[0].Actual.IndexOf("sql", StringComparison.OrdinalIgnoreCase) < 0);
            WorkContext ctx = new WorkContext();
            SaleParity.RunDeferredProfileChecks(ctx);
            Expect("deferred none", ctx.ParityWarnings == null);
        }

        static void CheckNormAndEvaluate()
        {
            Expect("norm null", SaleParityProfile.Norm("", false, false, false) == null);
            Expect("norm bit 0", SaleParityProfile.Norm("否", true, false, false) == null);
            Expect("norm bit 1", SaleParityProfile.Norm("是", true, false, false) == "1");
            Expect("norm num 0", SaleParityProfile.Norm("0.00", false, true, false) == null);
            Expect("norm num", SaleParityProfile.Norm("12.5", false, true, false) == "12.500000");
            Expect("norm date", SaleParityProfile.Norm("2026-04-01 12:30:00", false, false, true) == "2026-04-01");

            ParityProfile p = new ParityProfile();
            p.Route = SaleParityProfile.RouteInvoiceFromDispatch;
            AddCol(p, "head.ccuscode", SaleParityProfile.ClassCopy, Counts(100, 0, 0, 0, 0));
            AddCol(p, "head.csysbarcode", SaleParityProfile.ClassOwn, Counts(0, 50, 0, 0, 0));
            AddCol(p, "head.bcredit", SaleParityProfile.ClassOwn, Counts(0, 0, 50, 50, 0));
            AddCol(p, "head.caddcode", SaleParityProfile.ClassMixed, Counts(98, 2, 0, 0, 0));

            List<string> cols = new List<string> { "ccuscode", "csysbarcode", "bcredit", "caddcode", "cnewcol" };
            Dictionary<string, string> src = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            src["ccuscode"] = "C900001";
            src["csysbarcode"] = "BC1";
            src["bcredit"] = "1";
            src["caddcode"] = "A1";
            Dictionary<string, string> tgt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            tgt["ccuscode"] = "C900002";
            tgt["csysbarcode"] = "BC1";
            tgt["bcredit"] = "1";
            tgt["caddcode"] = "A2";

            List<ParityViolation> warns = SaleParityProfile.EvaluateSide(p, true, cols, "head", src, tgt);
            Expect("warn count", warns.Count == 3);
            Expect("warn copy", HasRule(warns, SaleParityProfile.RuleCopy, "ccuscode"));
            Expect("warn own", HasRule(warns, SaleParityProfile.RuleOwn, "csysbarcode"));
            Expect("warn new col", HasRule(warns, SaleParityProfile.RuleNewColumn, "cnewcol"));
            Expect("no warn protected own", !HasRule(warns, SaleParityProfile.RuleOwn, "bcredit"));
            Expect("no warn mixed", !HasRule(warns, SaleParityProfile.RuleCopy, "caddcode") && !HasRule(warns, SaleParityProfile.RuleOwn, "caddcode"));
        }

        static void CheckConfigParseAndDir()
        {
            string sample = "{\"ok\":true,\"route\":\"dispatch_from_order\","
                + "\"window\":{\"date_from\":\"2026-01-01\",\"date_to\":\"2026-06-30\"},\"n_docs\":100,"
                + "\"columns\":{\"head.ccuscode\":{\"class\":\"copy\","
                + "\"counts\":{\"SAME\":100,\"DIFF\":0,\"TARGET_NULL\":0,\"SOURCE_NULL\":0,\"BOTH_NULL\":0}},"
                + "\"head.caddcode\":{\"class\":\"mixed\","
                + "\"counts\":{\"SAME\":98,\"DIFF\":2,\"TARGET_NULL\":0,\"SOURCE_NULL\":0,\"BOTH_NULL\":0}}},"
                + "\"skipped\":[\"head.csysbarcode\"]}";
            ParityProfile parsed = SaleParityProfileConfig.ParseJson(sample, SaleParityProfile.RouteDispatchFromOrder);
            Expect("parse ok", parsed.NDocs == 100 && parsed.Columns.ContainsKey("head.ccuscode")
                && parsed.Columns["head.caddcode"].Class == SaleParityProfile.ClassMixed);

            ExpectConfigThrow("bad json", delegate { SaleParityProfileConfig.ParseJson("{", null); });
            ExpectConfigThrow("route mismatch", delegate { SaleParityProfileConfig.ParseJson(sample, SaleParityProfile.RouteInvoiceFromDispatch); });
            ExpectConfigThrow("bad class", delegate { SaleParityProfileConfig.ParseJson(sample.Replace("\"copy\"", "\"bad\""), null); });
            ExpectConfigThrow("class vs counts", delegate { SaleParityProfileConfig.ParseJson(sample.Replace("\"mixed\"", "\"own\""), null); });
            ExpectConfigThrow("class vs counts copy", delegate { SaleParityProfileConfig.ParseJson(sample.Replace("\"mixed\"", "\"copy\""), null); });

            string dir = Path.Combine(Path.GetTempPath(), "u8co-profile-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                ExpectConfigThrow("empty dir", delegate { SaleParityProfileConfig.LoadDir(dir); });
                File.WriteAllText(Path.Combine(dir, "dispatch_from_order.json"), sample, Encoding.UTF8);
                AccountParityProfile acct = SaleParityProfileConfig.LoadDir(dir);
                Expect("load dir ok", acct.ForRoute(SaleParityProfile.RouteDispatchFromOrder) != null
                    && acct.ForRoute(SaleParityProfile.RouteInvoiceFromDispatch) == null);
            }
            finally
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, true);
                }
            }
        }

        static void CheckRouteAndSql()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["route"] = SaleParityProfile.RouteDispatchFromOrder;
            body["date_from"] = "2026-01-01";
            body["date_to"] = "2026-06-30";
            body["exclude_ids"] = new object[] { 10, 20, 10 };
            ParityProfileAsk ask = SaleParityProfileRoute.Parse(body);
            Expect("parse dedup", ask.ExcludeIds.Length == 2 && ask.Spec.TargetKind == "dispatch");
            Expect("rule key", SaleParityProfileRoute.RuleKey(body) == "voucher:dispatch");
            Expect("perm registered", PermRegistry.IsRead(SaleParityProfileRoute.Path));
            Expect("not write", !WriteGate.IsWrite(SaleParityProfileRoute.Path));

            WorkItem item = new WorkItem();
            item.Path = SaleParityProfileRoute.Path;
            item.Body = body;
            Expect("sql read", RouteClass.IsSqlRead(item));
            Expect("perm rule", PermRegistry.Find(item) != null);

            ExpectBadReq("bad route", new Dictionary<string, object> { { "route", "other" }, { "date_from", "2026-01-01" }, { "date_to", "2026-01-02" } });
            ExpectBadReq("reversed dates", new Dictionary<string, object> { { "route", "dispatch_from_order" }, { "date_from", "2026-05-01" }, { "date_to", "2026-01-01" } });

            string ex = SaleParityProfileSql.ExcludeClause("h.DLID", new int[] { 1, 2 });
            Expect("exclude sql", ex == " AND h.DLID NOT IN (1,2)");
            string bitSql = SaleParityProfileSql.NormSql("s.[bcredit]", "bit", "bit", true);
            Expect("norm bit sql", bitSql.IndexOf("IS NULL", StringComparison.Ordinal) > 0);
            string dateSql = SaleParityProfileSql.NormSql("s.[ddate]", "nvarchar", "datetime", true);
            Expect("norm date sql no try_convert", dateSql.IndexOf("ISDATE", StringComparison.Ordinal) > 0
                && dateSql.IndexOf("TRY_CONVERT", StringComparison.OrdinalIgnoreCase) < 0);
        }

        static ProfileCounts Counts(int same, int diff, int tn, int sn, int bn)
        {
            ProfileCounts c = new ProfileCounts();
            c.Same = same;
            c.Diff = diff;
            c.TargetNull = tn;
            c.SourceNull = sn;
            c.BothNull = bn;
            return c;
        }

        static void AddCol(ParityProfile p, string name, string cls, ProfileCounts c)
        {
            ProfileCol col = new ProfileCol();
            col.Name = name;
            col.Class = cls;
            col.Counts = c;
            p.Columns[name] = col;
        }

        static bool HasCsv(string csv, string col)
        {
            return SaleParityProfile.ParseCsv(csv).Contains(col);
        }

        static bool HasRule(List<ParityViolation> list, string rule, string col)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Rule == rule && string.Equals(list[i].Column, col, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        static void ExpectConfigThrow(string name, Action act)
        {
            try
            {
                act();
            }
            catch (InvalidOperationException)
            {
                return;
            }
            throw new InvalidOperationException("parity_profile " + name);
        }

        static void ExpectBadReq(string name, Dictionary<string, object> body)
        {
            try
            {
                SaleParityProfileRoute.Parse(body);
            }
            catch (BridgeException ex)
            {
                if (ex.Status == 400)
                {
                    return;
                }
            }
            throw new InvalidOperationException("parity_profile " + name);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("parity_profile " + name);
            }
        }
    }
}
