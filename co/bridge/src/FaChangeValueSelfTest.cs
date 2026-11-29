using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的变动内容规则（FaChangeValue）和各类型的报文 voucherdata（由 FaChangeSelfTest 调用）：只测纯逻辑，不连库、不建 COM。
    internal static class FaChangeValueSelfTest
    {
        public static void Run()
        {
            CheckCodes();
            CheckMonths();
            CheckAmounts();
            CheckSame();
            CheckMethod();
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
            int[] positive = new int[] { 1, 2, 11 };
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

        static void CheckMethod()
        {
            Expect("fa method ok", FaChangeValue.MethodRefusal(false) == null);
            Eq("fa method work load", FaChangeValue.MethodRefusal(true), FaChangeValue.WorkLoad);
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
                new string[] { "9", "500.01" }, new string[] { "10", "10" }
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
