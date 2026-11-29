using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的凭证整理（GlCompact）与总账选项修改（GlOptions）部分：只测纯逻辑（请求校验、排序映射、计划 SQL、
    // 回读核对、选项值规整、锁键、写入分类、预演模式、权限登记），不连库、不加载 U8 组件。由 GlPostSelfTest 调用。
    internal static class GlNetSelfTest
    {
        public static void Run()
        {
            CheckCompactParse();
            CheckCompactPlan();
            CheckOptionsParse();
            CheckOptionsValues();
            CheckRegistry();
        }

        static Dictionary<string, object> Month(object year, object period, object order)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            if (year != null)
            {
                body["fiscal_year"] = year;
            }
            if (period != null)
            {
                body["period"] = period;
            }
            if (order != null)
            {
                body["order"] = order;
            }
            return body;
        }

        static void CheckCompactParse()
        {
            GlCompactAsk ask = GlCompactReq.Parse(Month(null, 9, null), 2026);
            Expect("compact default", ask.Year == 2026 && ask.Period == 9 && ask.Order == "number" && ask.SortType == 0);
            Expect("compact date", GlCompactReq.Parse(Month(2026, 9, "date"), 2026).SortType == 1);
            Expect("compact audit", GlCompactReq.Parse(Month(2026, 9, "audit"), 0).SortType == 2);
            Bad("compact no period", delegate { GlCompactReq.Parse(Month(2026, null, null), 2026); });
            Bad("compact period range", delegate { GlCompactReq.Parse(Month(2026, 13, null), 2026); });
            Bad("compact order", delegate { GlCompactReq.Parse(Month(2026, 9, "voucher"), 2026); });
            Bad("compact year", delegate { GlCompactReq.Parse(Month(2025, 9, null), 2026); });
            string keys = string.Join("|", GlCompactReq.LockKeys(Month(null, 9, null), "2026"));
            Expect("compact keys", keys == "gl:compact:2026-9|gl:post|period:gl|gl:transfer:2026-9|new:gl:转|new:gl:记|new:gl:收|new:gl:付");
        }

        static GlCompactSign Sign(int seq, int b, int count, int moved, int max)
        {
            GlCompactSign s = new GlCompactSign();
            s.Sign = seq == 1 ? "收" : "付";
            s.Seq = seq;
            s.Base = b;
            s.Count = count;
            s.Moved = moved;
            s.Max = max;
            return s;
        }

        static void CheckCompactPlan()
        {
            Expect("plan number", GlCompactCheck.PlanSql(0).IndexOf("ORDER BY a.ino_id) rn", StringComparison.Ordinal) > 0);
            Expect("plan date", GlCompactCheck.PlanSql(1).IndexOf("ORDER BY a.dbill_date, a.ino_id) rn", StringComparison.Ordinal) > 0);
            Expect("plan audit", GlCompactCheck.PlanSql(2).IndexOf("ISNULL(a.daudit_date, a.dbill_date), a.ino_id) rn", StringComparison.Ordinal) > 0);
            Expect("plan params", Count(GlCompactCheck.PlanSql(0), '?') == 4 && GlCompactCheck.PlanSql(0).IndexOf("ibook=0", StringComparison.Ordinal) > 0);
            List<GlCompactSign> before = new List<GlCompactSign> { Sign(1, 11, 35, 35, 47), Sign(2, 0, 5, 0, 5) };
            List<GlCompactSign> good = new List<GlCompactSign> { Sign(1, 11, 35, 0, 46), Sign(2, 0, 5, 0, 5) };
            Expect("compact verified", GlCompactCheck.Mismatch(before, good) == null && before[0].LastNo == 46);
            List<GlCompactSign> gap = new List<GlCompactSign> { Sign(1, 11, 35, 1, 47), Sign(2, 0, 5, 0, 5) };
            Expect("compact gap", GlCompactCheck.Mismatch(before, gap) == "收");
            List<GlCompactSign> lost = new List<GlCompactSign> { Sign(1, 11, 34, 0, 45), Sign(2, 0, 5, 0, 5) };
            Expect("compact count", GlCompactCheck.Mismatch(before, lost) == "收");
            Expect("compact gone", GlCompactCheck.Mismatch(before, new List<GlCompactSign> { good[0] }) == "付");
            List<GlCompactSign> same = new List<GlCompactSign> { Sign(1, 11, 35, 35, 47), Sign(2, 0, 5, 0, 5) };
            Expect("compact same", GlCompactCheck.Same(before, same) && !GlCompactCheck.Same(before, good));
            GlCompactAsk ask = new GlCompactAsk();
            ask.Signs = before;
            Expect("compact moved", ask.Moved() == 35);
        }

        static int Count(string text, char c)
        {
            int n = 0;
            foreach (char x in text)
            {
                if (x == c)
                {
                    n++;
                }
            }
            return n;
        }

        static Dictionary<string, object> Items(Dictionary<string, object> items)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["items"] = items;
            return body;
        }

        static void CheckOptionsParse()
        {
            Dictionary<string, object> items = new Dictionary<string, object>();
            items["bAllowUnCheckOther"] = true;
            items["iXchgRateStl"] = 4;
            GlOptionsAsk ask = GlOptionsReq.Parse(Items(items), 0);
            Expect("options parse", ask.Items.Count == 2 && ask.Items[0].Name == "bAllowUnCheckOther");
            Bad("options missing", delegate { GlOptionsReq.Parse(new Dictionary<string, object>(), 0); });
            Bad("options empty", delegate { GlOptionsReq.Parse(Items(new Dictionary<string, object>()), 0); });
            Dictionary<string, object> many = new Dictionary<string, object>();
            for (int i = 0; i <= GlOptionsReq.Max; i++)
            {
                many["b" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)] = true;
            }
            Bad("options too many", delegate { GlOptionsReq.Parse(Items(many), 0); });
            Dictionary<string, object> name = new Dictionary<string, object>();
            name["b'x"] = true;
            Bad("options name", delegate { GlOptionsReq.Parse(Items(name), 0); });
            Dictionary<string, object> value = new Dictionary<string, object>();
            value["bCashCode"] = new object[0];
            Bad("options value", delegate { GlOptionsReq.Parse(Items(value), 0); });
            Expect("options hidden", GlOptionsCheck.Hidden("cAccArchiveFtpPwd") && GlOptionsCheck.Hidden("cAccArchiveAppSecret")
                && !GlOptionsCheck.Hidden("bCashCode"));
            Expect("options fixed", GlOptionsCheck.Fixed("dGLStartDatePeriod", "") && GlOptionsCheck.Fixed("dGLFirstDate", "")
                && GlOptionsCheck.Fixed("xYZ", "科目编码级次") && !GlOptionsCheck.Fixed("bCashCode", "现金流量科目必录现金流量项目")
                && !GlOptionsCheck.Fixed("bStartRPA", "启用RPA"));
        }

        static GlOptionItem Option(string type, object raw)
        {
            GlOptionItem item = new GlOptionItem();
            item.Name = "x";
            item.Type = type;
            item.Raw = raw;
            return item;
        }

        static void CheckOptionsValues()
        {
            Expect("bool json", GlOptionsCheck.Normal(Option("Boolean", true)) == "True");
            Expect("bool text", GlOptionsCheck.Normal(Option("Boolean", "false")) == "False");
            Bad("bool number", delegate { GlOptionsCheck.Normal(Option("Boolean", 1)); });
            Expect("long", GlOptionsCheck.Normal(Option("Long", 12)) == "12" && GlOptionsCheck.Normal(Option("integer", "-3")) == "-3");
            Bad("long range", delegate { GlOptionsCheck.Normal(Option("Long", 3000000000L)); });
            Bad("byte range", delegate { GlOptionsCheck.Normal(Option("byte", 256)); });
            Expect("byte", GlOptionsCheck.Normal(Option("byte", 255)) == "255");
            Bad("long text", delegate { GlOptionsCheck.Normal(Option("Long", "1;")); });
            Expect("text", GlOptionsCheck.Normal(Option("String", "元 .-_A1")) == "元 .-_A1");
            Bad("text quote", delegate { GlOptionsCheck.Normal(Option("String", "a'b")); });
            Bad("text semicolon", delegate { GlOptionsCheck.Normal(Option("String", "a;b")); });
            Bad("text long", delegate { GlOptionsCheck.Normal(Option("String", new string('a', 51))); });
            Bad("text bool", delegate { GlOptionsCheck.Normal(Option("String", true)); });
            GlOptionItem flag = Option("Boolean", true);
            flag.Value = "True";
            Expect("same bool", GlOptionsCheck.Same(flag, "1") && GlOptionsCheck.Same(flag, "True") && !GlOptionsCheck.Same(flag, "0"));
            Expect("typed bool", GlOptionsCheck.Typed(flag) is bool && (bool)GlOptionsCheck.Typed(flag));
            GlOptionItem number = Option("Long", 7);
            number.Value = "7";
            Expect("same long", GlOptionsCheck.Same(number, "7") && !GlOptionsCheck.Same(number, "8") && GlOptionsCheck.Typed(number) is int);
        }

        static void CheckRegistry()
        {
            Expect("compact rule", PermRegistry.ForKey(GlCompactReq.Rule) != null && PermRegistry.ForKey(GlOptionsReq.Rule) != null);
            Expect("compact write", WriteGate.IsWrite(GlCompactReq.Path) && WriteGate.IsWrite(GlOptionsReq.Path));
            WriteRequestInfo compact = WriteClass.Of(GlCompactReq.Path, Month(2026, 9, null));
            WriteRequestInfo options = WriteClass.Of(GlOptionsReq.Path, new Dictionary<string, object>());
            Expect("compact class", compact != null && compact.Type == "gl" && compact.Op == "compact");
            Expect("options class", options != null && options.Type == "gl" && options.Op == "options");
            Expect("compact dry", DryRunModes.Lookup("gl/vouchers/compact", "", "", "") == DryRunModes.Validate
                && DryRunModes.Lookup("gl/options", "", "", "") == DryRunModes.Validate);
            Expect("options keys", string.Join("|", GlOptionsReq.LockKeys()) == "gl:options");
            CheckSerial();
            CheckStationAndMeta();
        }

        static void CheckStationAndMeta()
        {
            string station = GlNetCtx.Station();
            Expect("station", station.Length > 0 && station.IndexOf('\'') < 0 && station.IndexOf(' ') < 0);
            Expect("meta dry", (string)MetaDryRun.Routes()["gl/vouchers/compact"] == DryRunModes.Validate
                && (string)MetaDryRun.Routes()["gl/options"] == DryRunModes.Validate);
        }

        // serializeWrites 关着时凭证整理 409（单张凭证写入的锁与整理不相交）；开着（含按账套）时放行。
        static void CheckSerial()
        {
            WorkItem item = new WorkItem();
            item.Config = new BridgeConfig();
            GlCompactReq.RequireSerial(item);
            item.Config.SerializePerAccount = true;
            GlCompactReq.RequireSerial(item);
            item.Config.SerializeWrites = false;
            try
            {
                GlCompactReq.RequireSerial(item);
            }
            catch (BridgeException ex)
            {
                Expect("serial off", ex.Status == 409 && ex.Message == GlCompactReq.SerialText);
                return;
            }
            throw new InvalidOperationException("glnet serial off");
        }

        static void Bad(string name, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && ex.Code == "bad_request");
                return;
            }
            throw new InvalidOperationException("glnet " + name);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("glnet " + name);
            }
        }
    }
}
