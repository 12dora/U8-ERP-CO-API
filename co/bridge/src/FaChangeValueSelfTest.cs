using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的变动内容规则（FaChangeValue）、工作量信息（FaChangeWork）和各类型的报文 voucherdata（由 FaChangeSelfTest 调用）：
    // 只测纯逻辑，不连库、不建 COM。
    internal static class FaChangeValueSelfTest
    {
        public static void Run()
        {
            CheckCodes();
            CheckMonths();
            CheckAmounts();
            CheckSame();
            CheckWorkParse();
            CheckWorkMethod();
            CheckWorkTotal();
            CheckWorkXml();
            CheckLeftToU8();
            CheckXml();
        }

        static void CheckCodes()
        {
            int[] codes = new int[] { 4, 7, 10 };
            for (int i = 0; i < codes.Length; i++)
            {
                int type = codes[i];
                Expect("fa value code " + type, FaChangeValue.IsCode(type));
                Eq("fa code ok " + type, Parse(type, " 1002 "), "1002");
                Eq("fa code chars " + type, Parse(type, "A_1.b-2"), "A_1.b-2");
                Eq("fa code max " + type, Parse(type, new string('1', 20)), new string('1', 20));
                Reject("fa code missing " + type, type, null);
                Reject("fa code empty " + type, type, "  ");
                Reject("fa code long " + type, type, new string('1', 21));
                Reject("fa code xml " + type, type, "1<2");
                Reject("fa code space " + type, type, "10 01");
                Reject("fa code quote " + type, type, "1'");
                Reject("fa code cjk " + type, type, "在用");
                Reject("fa code number " + type, type, 1002);
            }
        }

        static void CheckMonths()
        {
            Eq("fa months 1", Parse(6, "1"), "1");
            Eq("fa months 999", Parse(6, "999"), "999");
            string[] bad = new string[] { "0", "1000", "012", "1.5", "-1", "x" };
            for (int i = 0; i < bad.Length; i++)
            {
                Reject("fa months " + bad[i], 6, bad[i]);
            }
        }

        static void CheckAmounts()
        {
            Eq("fa accumulated zero", Parse(5, "0"), "0");
            Eq("fa salvage zero", Parse(9, "0.00"), "0.00");
            Eq("fa salvage amount", Parse(9, "500.01"), "500.01");
            int[] zeroOk = new int[] { 5, 9 };
            for (int i = 0; i < zeroOk.Length; i++)
            {
                Reject("fa amount negative " + zeroOk[i], zeroOk[i], "-0.01");
                Reject("fa amount decimals " + zeroOk[i], zeroOk[i], "0.001");
                Reject("fa amount text " + zeroOk[i], zeroOk[i], "1e3");
            }
            int[] positive = new int[] { 1, 2, 8, 11 };
            for (int i = 0; i < positive.Length; i++)
            {
                Reject("fa amount zero " + positive[i], positive[i], "0.00");
            }
        }

        static void CheckSame()
        {
            FaCardNow now = Card();
            Eq("fa current status", FaChangeValue.Current(4, now), "1001");
            Eq("fa current life", FaChangeValue.Current(6, now), "60");
            Eq("fa current method", FaChangeValue.Current(7, now), "m3");
            Eq("fa current type", FaChangeValue.Current(10, now), "20");
            Expect("fa current delta", FaChangeValue.Current(1, now) == null && FaChangeValue.Current(11, now) == null);
            Same("fa same status", 4, "1001", now);
            Same("fa same life", 6, "60", now);
            Same("fa same method case", 7, "M3", now);
            Same("fa same type", 10, "20", now);
            Allow("fa other status", 4, "1002", now);
            Allow("fa other life", 6, "61", now);
            Allow("fa other method", 7, "m1", now);
            Allow("fa other type", 10, "200", now);
            Expect("fa unread current", FaChangeValue.Judge(4, "1001", null) == null);
            Eq("fa field status", FaChangeValue.Field(4), "status_code");
            Eq("fa field salvage", FaChangeValue.Field(9), "net_salvage_rate");
            Eq("fa field type", FaChangeValue.Field(10), "type_code");
        }

        // 登录前：只有 7 收 work_*；8 的新总量在 value；其余类型给 work_* 400。
        static void CheckWorkParse()
        {
            FaChangeAsk ask = FaChangeReq.Parse(Work(Body(7, "4"), 1000, " 小时 ", 10));
            Eq("fa work parse", ask.WorkTotal + "|" + ask.WorkUnit + "|" + ask.WorkDone, "1000|小时|10");
            Eq("fa work parse text", FaChangeReq.Parse(Work(Body(7, "4"), "1000.50", "km", "0")).WorkTotal, "1000.50");
            Eq("fa work parse decimal", FaChangeReq.Parse(Work(Body(7, "4"), 12.5m, "km", null)).WorkTotal + "|"
                + FaChangeReq.Parse(Work(Body(7, "4"), 12.5m, "km", null)).WorkDone, "12.5|");
            Eq("fa work parse none", FaChangeReq.Parse(Body(7, "4")).WorkTotal, "");
            Eq("fa work value 8", Parse(8, "1001.5"), "1001.5");
            RejectAt("fa work total zero", Work(Body(7, "4"), 0, "km", null), "work_total");
            RejectAt("fa work total decimals", Work(Body(7, "4"), "1.234", "km", null), "work_total");
            RejectAt("fa work total long", Work(Body(7, "4"), "1234567890123", "km", null), "work_total");
            RejectAt("fa work total text", Work(Body(7, "4"), "x", "km", null), "work_total");
            RejectAt("fa work total overflow", Work(Body(7, "4"), 1e30, "km", null), "work_total");
            RejectAt("fa work total nan", Work(Body(7, "4"), double.NaN, "km", null), "work_total");
            RejectAt("fa work done infinity", Work(Body(7, "4"), 10, "km", double.PositiveInfinity), "work_done");
            RejectAt("fa work done negative", Work(Body(7, "4"), 10, "km", -1), "work_done");
            RejectAt("fa work unit long", Work(Body(7, "4"), 10, new string('k', 11), null), "work_unit");
            RejectAt("fa work unit empty", Work(Body(7, "4"), 10, " ", null), "work_unit");
            RejectAt("fa work 8 unit", Work(Body(8, "1001"), null, "km", null), "work_unit");
            RejectAt("fa work 8 total", Work(Body(8, "1001"), 1001, null, null), "work_total");
            RejectAt("fa work 8 done", Work(Body(8, "1001"), null, null, 0), "work_done");
            RejectAt("fa work 1 done", Work(Body(1, "1"), null, null, 1), "work_done");
            RejectAt("fa work 8 value zero", Body(8, "0"), "value");
        }

        // 7：改出工作量法 409；改为工作量法要 work_total、work_unit，work_done 缺省 0；改为其他方法不收 work_*。
        static void CheckWorkMethod()
        {
            FaChangeAsk ask = FaChangeReq.Parse(Work(Body(7, "4"), 1000, "小时", null));
            Expect("fa work to work", FaChangeWork.Method(ask, false, true) == null && ask.WorkDone == "0");
            BridgeException from = FaChangeWork.Method(ask, true, false);
            Expect("fa work from work", from != null && from.Status == 409 && from.Message == FaChangeWork.FromWork);
            Expect("fa work from work to work", FaChangeWork.Method(ask, true, true).Message == FaChangeWork.FromWork);
            Expect("fa work to plain given", Field(FaChangeWork.Method(ask, false, false)) == "400 work_total");
            Expect("fa work to plain none", FaChangeWork.Method(FaChangeReq.Parse(Body(7, "1")), false, false) == null);
            FaChangeAsk done = FaChangeReq.Parse(Work(Body(7, "1"), null, null, 5));
            Expect("fa work to plain done", Field(FaChangeWork.Method(done, false, false)) == "400 work_done");
            FaChangeAsk noTotal = FaChangeReq.Parse(Work(Body(7, "4"), null, "小时", null));
            Expect("fa work need total", Field(FaChangeWork.Method(noTotal, false, true)) == "400 work_total");
            FaChangeAsk noUnit = FaChangeReq.Parse(Work(Body(7, "4"), 1000, null, 10));
            Expect("fa work need unit", Field(FaChangeWork.Method(noUnit, false, true)) == "400 work_unit");
        }

        // 8：卡片方法不用工作量信息 409；与现值相同 409；通过时表头取 value、卡片的单位和累计工作量。
        static void CheckWorkTotal()
        {
            FaCardNow now = Card();
            now.WorkTotal = "1000";
            now.WorkUnit = "小时";
            now.WorkDone = "10";
            BridgeException plain = FaChangeWork.Total(FaChangeReq.Parse(Body(8, "1001")), now, false);
            Expect("fa work not work card", plain != null && plain.Status == 409 && plain.Message == FaChangeWork.NotWork);
            Expect("fa work same total", FaChangeWork.Total(FaChangeReq.Parse(Body(8, "1000.00")), now, true).Message == FaChangeValue.Same);
            FaChangeAsk ask = FaChangeReq.Parse(Body(8, "1001"));
            Expect("fa work total ok", FaChangeWork.Total(ask, now, true) == null);
            Eq("fa work total head", ask.WorkTotal + "|" + ask.WorkUnit + "|" + ask.WorkDone, "1001|小时|10");
            now.WorkDone = "";
            FaChangeAsk none = FaChangeReq.Parse(Body(8, "1001"));
            FaChangeWork.Total(none, now, true);
            Eq("fa work total no done", none.WorkDone, "0");
            Dictionary<string, object> d = new Dictionary<string, object>();
            FaChangeWork.Preview(ask, d);
            Eq("fa work preview", d["work_total"] + "|" + d["work_unit"] + "|" + d["work_done"], "1001|小时|10");
            Dictionary<string, object> empty = new Dictionary<string, object>();
            FaChangeWork.Preview(FaChangeReq.Parse(Body(7, "1")), empty);
            Expect("fa work preview none", empty.Count == 0 && FaChangeWork.Note(FaChangeReq.Parse(Body(7, "1"))) == "");
            Eq("fa work note", FaChangeWork.Note(ask), " work_total=1001 work_done=10");
        }

        // 报文表头：8 带工作总量、累计工作量、单位；7 改为工作量法带请求的值；其余留空。
        static void CheckWorkXml()
        {
            FaCardNow now = Card();
            now.AssetNo = "900001";
            now.WorkTotal = "1000";
            now.WorkUnit = "小时";
            now.WorkDone = "10";
            FaChangeAsk eight = FaChangeReq.Parse(Body(8, "1001"));
            FaChangeWork.Total(eight, now, true);
            Expect("fa work xml 8", Head(eight, now).IndexOf("<vouchertype>8</vouchertype><assetno>900001</assetno><voucherdata>1001</voucherdata>",
                StringComparison.Ordinal) > 0 && Head(eight, now).IndexOf("<worktotal>1001</worktotal><accwork>10</accwork><workunit>小时</workunit>",
                StringComparison.Ordinal) > 0);
            FaChangeAsk seven = FaChangeReq.Parse(Work(Body(7, "4"), 1000, "小时", null));
            FaChangeWork.Method(seven, false, true);
            Expect("fa work xml 7", Head(seven, now).IndexOf("<worktotal>1000</worktotal><accwork>0</accwork><workunit>小时</workunit>",
                StringComparison.Ordinal) > 0);
            Expect("fa work xml plain", Head(FaChangeReq.Parse(Body(7, "1")), now).IndexOf("<worktotal></worktotal><accwork></accwork><workunit></workunit>",
                StringComparison.Ordinal) > 0);
        }

        static string Head(FaChangeAsk ask, FaCardNow now)
        {
            List<FaDeptRow> depts = new List<FaDeptRow>();
            depts.Add(Dept());
            return FaChangeXml.Build(ask, now, "人民币", "2026-09-15", 9, depts);
        }

        static Dictionary<string, object> Work(Dictionary<string, object> body, object total, object unit, object done)
        {
            if (total != null)
            {
                body["work_total"] = total;
            }
            if (unit != null)
            {
                body["work_unit"] = unit;
            }
            if (done != null)
            {
                body["work_done"] = done;
            }
            return body;
        }

        static string Field(BridgeException ex)
        {
            return ex == null ? "" : FaChangeReq.Int(ex.Status) + " " + ex.Field;
        }

        static void RejectAt(string name, Dictionary<string, object> body, string field)
        {
            try
            {
                FaChangeReq.Parse(body);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && ex.Field == field);
                return;
            }
            throw new InvalidOperationException(name);
        }

        // 累计折旧、净残值：桥不比较现值、不核上限；U8 的拒绝应答（succeed 非 0）带原文回 u8_rejected。
        static void CheckLeftToU8()
        {
            FaCardNow now = Card();
            Expect("fa current uncompared", FaChangeValue.Current(5, now) == null && FaChangeValue.Current(9, now) == null);
            Allow("fa accumulated left to u8", 5, "999999999999.99", now);
            Allow("fa salvage left to u8", 9, "500.00", now);
            const string Refusal = "变动后内容不应和变动前内容相同!";
            string dsc;
            int outcome = ArcXml.Outcome("<ufinterface roottag=\"return\"><item key=\"A900001\" succeed=\"999\" dsc=\"" + Refusal
                + "\"></item></ufinterface>", out dsc);
            Expect("fa same refused by u8", outcome == 0 && dsc == Refusal);
        }

        static void CheckXml()
        {
            string[][] cases = new string[][]
            {
                new string[] { "4", "1002" }, new string[] { "5", "0" }, new string[] { "6", "61" }, new string[] { "7", "1" },
                new string[] { "8", "1001" }, new string[] { "9", "500.01" }, new string[] { "10", "10" }
            };
            for (int i = 0; i < cases.Length; i++)
            {
                int type = int.Parse(cases[i][0]);
                FaChangeAsk ask = FaChangeReq.Parse(Body(type, cases[i][1]));
                FaCardNow now = new FaCardNow();
                now.AssetNo = "900001";
                List<FaDeptRow> depts = new List<FaDeptRow>();
                depts.Add(Dept());
                string xml = FaChangeXml.Build(ask, now, "人民币", "2026-09-15", 9, depts);
                string head = "<vouchertype>" + cases[i][0] + "</vouchertype><assetno>900001</assetno><voucherdata>" + cases[i][1]
                    + "</voucherdata>";
                Expect("fa xml head " + type, xml.IndexOf(head, StringComparison.Ordinal) > 0);
                Expect("fa xml body " + type, xml.IndexOf("<body><deptscale><assetno>900001</assetno><deptno>D901</deptno>", StringComparison.Ordinal) > 0
                    && xml.IndexOf("<sourcescale><sourcenum></sourcenum><sourcescale>1</sourcescale></sourcescale></body>", StringComparison.Ordinal) > 0);
            }
            FaChangeAsk raw = FaChangeReq.Parse(Body(4, "1002"));
            raw.Value = "a<&";
            Expect("fa xml value escape", FaChangeXml.Build(raw, new FaCardNow(), "人民币", "2026-09-15", 9, new List<FaDeptRow>())
                .IndexOf("<voucherdata>a&lt;&amp;</voucherdata>", StringComparison.Ordinal) > 0);
        }

        static FaCardNow Card()
        {
            FaCardNow now = new FaCardNow();
            now.Status = "1001";
            now.Method = "m3";
            now.TypeCode = "20";
            now.Life = "60";
            return now;
        }

        static FaDeptRow Dept()
        {
            FaDeptRow r = new FaDeptRow();
            r.Dept = "D901";
            r.Scale = "1";
            return r;
        }

        static Dictionary<string, object> Body(int type, object value)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["card"] = "00001";
            body["change_type"] = type;
            if (value != null)
            {
                body["value"] = value;
            }
            body["reason"] = "测试变动";
            return body;
        }

        static string Parse(int type, string value)
        {
            return FaChangeReq.Parse(Body(type, value)).Value;
        }

        static void Reject(string name, int type, object value)
        {
            try
            {
                FaChangeReq.Parse(Body(type, value));
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && ex.Field == "value");
                return;
            }
            throw new InvalidOperationException(name);
        }

        static void Same(string name, int type, string value, FaCardNow now)
        {
            Expect(name, FaChangeValue.Judge(type, value, FaChangeValue.Current(type, now)) == FaChangeValue.Same);
        }

        static void Allow(string name, int type, string value, FaCardNow now)
        {
            Expect(name, FaChangeValue.Judge(type, value, FaChangeValue.Current(type, now)) == null);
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
