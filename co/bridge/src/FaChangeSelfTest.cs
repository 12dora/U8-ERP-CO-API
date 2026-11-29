using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的固定资产变动单新增 fa/changes/create（FaChangeReq、FaChangeXml、FaPeriod.Resolve / Clamp、登记）：
    // 只测纯逻辑，不连库、不建 COM。
    internal static class FaChangeSelfTest
    {
        public static void Run()
        {
            CheckParse();
            CheckRejects();
            CheckUnsupported();
            CheckXml();
            CheckPeriod();
            CheckWiring();
            FaChangeValueSelfTest.Run();
        }

        static void CheckParse()
        {
            FaChangeAsk ask = FaChangeReq.Parse(Body(1, "0.01"));
            Eq("fa change card", ask.Card, "00001");
            Eq("fa change type", ask.Type, 1);
            Eq("fa change value", ask.Value, "0.01");
            Eq("fa change reason", ask.Reason, "测试原值增加");
            Expect("fa change no depts", ask.Rate.Length == 0 && ask.Currency.Length == 0);
            Eq("fa change title", FaChangeReq.Title(ask), "固定资产变动单 1 00001");
            Dictionary<string, object> by = Body(2, "2");
            by.Remove("card");
            by["asset_no"] = "900001";
            Eq("fa change asset", FaChangeReq.Parse(by).AssetNo, "900001");
            Eq("fa change asset no card", FaChangeReq.Parse(by).Card, "");
            Eq("fa change lock card", Join(FaChangeReq.LockKeys(Body(1, "1"))), "arc:fa_card:00001|arc:write");
            Eq("fa change lock asset", Join(FaChangeReq.LockKeys(by)), "arc:fa_card:900001|arc:write");
            Eq("fa change lock bad", FaChangeReq.LockKeys(new Dictionary<string, object>()).Length, 0);
            CheckParseMore();
        }

        static void CheckParseMore()
        {
            Dictionary<string, object> full = Body(2, "10");
            full["site_after"] = "二号库";
            full["handler"] = "op001";
            full["currency"] = "USD";
            full["exchange_rate"] = 6.5m;
            FaChangeAsk f = FaChangeReq.Parse(full);
            Eq("fa change site", f.SiteAfter, "二号库");
            Eq("fa change handler", f.Handler, "op001");
            Eq("fa change currency", f.Currency, "USD");
            Eq("fa change rate", f.Rate, "6.5");
            Eq("fa change impairment 11", FaChangeReq.Parse(Body(11, "100")).Value, "100");
            FaChangeAsk work = FaChangeReq.Parse(Body(8, "1001"));
            Eq("fa change work total 8", work.Value + "|" + work.WorkTotal + "|" + work.WorkUnit + "|" + work.WorkDone, "1001|||");
        }

        static void CheckRejects()
        {
            Reject("fa both", With(Body(1, "1"), "asset_no", "900001"), "必须给且只能给一个");
            Reject("fa neither", Without(Body(1, "1"), "card"), "必须给且只能给一个");
            Reject("fa type 0", Body(0, "1"), "change_type");
            Reject("fa type 14", Body(14, "1"), "change_type");
            Reject("fa type text", With(Body(1, "1"), "change_type", "1"), "change_type");
            Reject("fa no value", Without(Body(1, "1"), "value"), "value");
            Reject("fa zero amount", Body(1, "0"), "大于 0");
            Reject("fa amount decimals", Body(2, "1.234"), "2 位小数");
            Reject("fa amount negative", Body(11, "-1"), "大于 0");
            Reject("fa no reason", Without(Body(1, "1"), "reason"), "reason");
            Reject("fa long reason", With(Body(1, "1"), "reason", new string('x', 201)), "reason");
            Reject("fa control", With(Body(1, "1"), "reason", "a\nb"), "reason");
            Reject("fa rate no currency", With(Body(1, "1"), "exchange_rate", 2), "currency");
        }

        // 只收实测通过的变动类型；其余 1 到 13 的类型一律 409（先于其他字段的校验），消息同 12f4f11、指向 U8 客户端。
        static void CheckUnsupported()
        {
            Eq("fa supported list", string.Join(",", Array.ConvertAll(FaChangeReq.Supported, delegate(int t) { return t.ToString(); })),
                "1,2,4,5,6,7,8,9,10,11");
            int[] other = new int[] { 3, 12, 13 };
            for (int type = 1; type <= FaChangeReq.Types; type++)
            {
                Eq("fa supported " + type, FaChangeReq.IsSupported(type), Array.IndexOf(other, type) < 0);
            }
            for (int i = 0; i < other.Length; i++)
            {
                ExpectState("fa unsupported " + other[i], other[i], Body(other[i], "1"));
            }
            ExpectState("fa unsupported before fields", 3, With(Without(Body(3, "x"), "reason"), "depts", new List<object>()));
            Eq("fa unsupported text", FaChangeReq.Unsupported, "该变动类型暂不支持经接口办理，请在 U8 客户端操作");
        }

        static void ExpectState(string name, int type, Dictionary<string, object> body)
        {
            try
            {
                FaChangeReq.Parse(body);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 409 && ex.Code == "state_mismatch" && ex.Message == FaChangeReq.Unsupported);
                return;
            }
            throw new InvalidOperationException(name);
        }

        static void CheckXml()
        {
            FaChangeAsk ask = FaChangeReq.Parse(With(Body(1, "0.01"), "reason", "R&D <x>"));
            List<FaDeptRow> depts = new List<FaDeptRow>();
            depts.Add(Row("D901", "0.4"));
            depts.Add(Row("D902", "0.6"));
            string xml = FaChangeXml.Build(ask, Now("900001", null), "人民币", "2026-09-15", 9, depts);
            Expect("fa xml root", xml.IndexOf("roottag='capitalvouchers'", StringComparison.Ordinal) > 0 && xml.IndexOf("proc='add'", StringComparison.Ordinal) > 0);
            Expect("fa xml header order", InOrder(xml, "<vouchertype>1</vouchertype>", "<assetno>900001</assetno>", "<voucherdata>0.01</voucherdata>",
                "<currency>人民币</currency>", "<exchangerate>1</exchangerate>", "<memreason>", "<siteafter></siteafter>", "<worktotal></worktotal>",
                "<accwork></accwork>", "<workunit></workunit>", "<transdate>2026-09-15</transdate>", "<transperiod>9</transperiod>", "<operator></operator>",
                "</header><body><deptscale>"));
            Expect("fa xml escape", xml.IndexOf("R&amp;D &lt;x&gt;", StringComparison.Ordinal) > 0);
            Expect("fa xml flat depts", Count(xml, "<deptscale><assetno>900001</assetno><deptno>") == 2 && xml.IndexOf("<entry>", StringComparison.Ordinal) < 0
                && Count(xml, "</deptscale>") == 4 && xml.IndexOf("<deptscale>0.4</deptscale>", StringComparison.Ordinal) > 0);
            Expect("fa xml dept fields", InOrder(xml, "<deptno>D901</deptno>", "<deptscale>0.4</deptscale>", "<depreciationitemno>",
                "<depreciationitemname>", "<relativeprojectno>", "<relativeprojectname>", "<relativecItemclsId>"));
            Expect("fa xml default source", xml.EndsWith("<sourcescale><sourcenum></sourcenum><sourcescale>1</sourcescale></sourcescale></body></capitalvouchers></ufinterface>",
                StringComparison.Ordinal));
            List<FaChangeXml.Source> two = new List<FaChangeXml.Source>();
            two.Add(Source("S1", "0.3"));
            two.Add(Source("S2", "0.7"));
            string multi = FaChangeXml.Build(ask, Now("900001", two), "人民币", "2026-09-15", 9, depts);
            Expect("fa xml sources", Count(multi, "<sourcescale><sourcenum>") == 2 && multi.IndexOf("<sourcenum>S2</sourcenum><sourcescale>0.7</sourcescale>", StringComparison.Ordinal) > 0);
            ask.Rate = "6.5";
            Expect("fa xml rate", FaChangeXml.Build(ask, Now("9", null), "USD", "2026-09-15", 9, depts).IndexOf("<exchangerate>6.5</exchangerate>", StringComparison.Ordinal) > 0);
            string dsc;
            Expect("fa outcome ok", ArcXml.Outcome("<ufinterface roottag=\"return\"><item key=\"A900001\" succeed=\"0\" dsc=\"ok\" u8key=\"A900001\"></item></ufinterface>", out dsc) == 1);
            Expect("fa outcome reject", ArcXml.Outcome("<ufinterface><item key=\"\" succeed=\"710\" dsc=\"固定资产模块暂不提供delete功能\" /></ufinterface>", out dsc) == 0
                && dsc.IndexOf("delete", StringComparison.Ordinal) > 0);
        }

        // 期间：年度取可写日期的年份；读不到期间 null；日期夹进期间。
        static void CheckPeriod()
        {
            DateTime login = new DateTime(2026, 9, 15);
            FaPeriod p = FaPeriod.Resolve(login, "9", "2026-09-01");
            Eq("fa period year", p.Year, 2026);
            Eq("fa period no", p.Period, 9);
            Eq("fa period first", p.First, "2026-09-01");
            Eq("fa period last", p.Last, "2026-09-30");
            FaPeriod other = FaPeriod.Resolve(new DateTime(2026, 12, 20), "11", "2026-11-01");
            Eq("fa period login elsewhere", other.Period + " " + other.First + " " + other.Last, "11 2026-11-01 2026-11-30");
            FaPeriod unmatched = FaPeriod.Resolve(new DateTime(2026, 3, 2), "5", "2025-12-01");
            Eq("fa period year fallback", unmatched.Year + " " + unmatched.Period, "2026 5");
            Expect("fa period none null", FaPeriod.Resolve(login, null, null) == null);
            Expect("fa period none 13", FaPeriod.Resolve(login, "13", null) == null);
            Expect("fa period none text", FaPeriod.Resolve(login, "x", null) == null);
            Eq("fa clamp inside", p.Clamp("2026-09-15"), "2026-09-15");
            Eq("fa clamp before", p.Clamp("2026-08-31"), "2026-09-01");
            Eq("fa clamp after", p.Clamp("2026-10-02"), "2026-09-30");
        }

        // 登记：写路由、写入分类（fa_card / fa_change，不被卡片新增连带）、预演 validate、权限 FA1602（独立于 FA1502）。
        static void CheckWiring()
        {
            Expect("fa wired write", WriteGate.IsWrite(FaChangeReq.Path));
            Expect("fa wired path", FaChangeReq.IsPath(FaChangeReq.Path));
            WriteRequestInfo info = WriteClass.Of(FaChangeReq.Path, new Dictionary<string, object>());
            Eq("fa class type", info.Type, "fa_card");
            Eq("fa class op", info.Op, "fa_change");
            Expect("fa class op known", WriteClass.IsOp(info.Op));
            Eq("fa dry", DryRunModes.Lookup("fa/changes/create", "", "", ""), DryRunModes.Validate);
            PermRule rule = PermRegistry.ForKey(FaChangeReq.RuleKey);
            PermRule create = PermRegistry.ForKey(ArcGuard.RuleKey(ArcFa.Name, "create"));
            Expect("fa perm rule", rule != null && create != null);
            Expect("fa perm id", Array.IndexOf(rule.Auths, "FA1602") >= 0);
            Expect("fa perm no objs", rule.Objs.Length == 0);
            Expect("fa perm independent", Array.IndexOf(create.Auths, "FA1602") < 0);
            Expect("fa perm not create id", Array.IndexOf(rule.Auths, "FA1502") < 0);
            Eq("fa sub", FaChangeReq.Sub, "AS");
            Eq("fa action", FaChangeReq.Action, "fa_change_create");
        }

        static Dictionary<string, object> Body(int type, string value)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["card"] = "00001";
            body["change_type"] = type;
            body["value"] = value;
            body["reason"] = "测试原值增加";
            return body;
        }

        static Dictionary<string, object> With(Dictionary<string, object> map, string key, object value)
        {
            map[key] = value;
            return map;
        }

        static Dictionary<string, object> Without(Dictionary<string, object> map, string key)
        {
            map.Remove(key);
            return map;
        }

        static FaCardNow Now(string asset, List<FaChangeXml.Source> sources)
        {
            FaCardNow now = new FaCardNow();
            now.AssetNo = asset;
            if (sources != null)
            {
                now.Sources = sources;
            }
            return now;
        }

        static FaDeptRow Row(string dept, string scale)
        {
            FaDeptRow r = new FaDeptRow();
            r.Dept = dept;
            r.Scale = scale;
            return r;
        }

        static FaChangeXml.Source Source(string num, string scale)
        {
            FaChangeXml.Source s = new FaChangeXml.Source();
            s.Num = num;
            s.Scale = scale;
            return s;
        }

        static string Join(string[] keys)
        {
            return string.Join("|", keys);
        }

        // parts 按次序都出现在 text 里。
        static bool InOrder(string text, params string[] parts)
        {
            int at = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                int found = text.IndexOf(parts[i], at, StringComparison.Ordinal);
                if (found < 0)
                {
                    return false;
                }
                at = found;
            }
            return true;
        }

        static int Count(string text, string part)
        {
            int n = 0;
            int at = 0;
            while ((at = text.IndexOf(part, at, StringComparison.Ordinal)) >= 0)
            {
                n++;
                at += part.Length;
            }
            return n;
        }

        static void Reject(string name, Dictionary<string, object> body, string text)
        {
            try
            {
                FaChangeReq.Parse(body);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && (ex.Message + " " + ex.Field).IndexOf(text, StringComparison.Ordinal) >= 0);
                return;
            }
            throw new InvalidOperationException(name);
        }

        static void Eq(string name, object actual, object expected)
        {
            Expect(name, object.Equals(actual, expected));
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}
