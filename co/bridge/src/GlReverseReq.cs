using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 部分冲销的一条分录指定：原凭证分录号 entry（1 起）；amount 省略表示整行冲销，给了表示按该正数金额部分冲销（同方向取负），
    // fc / qty 省略时按 amount 与原金额的比例折算。
    internal sealed class GlReverseEntry
    {
        public int Entry;
        public bool HasAmount;
        public decimal Amount;
        public bool HasFc;
        public decimal Fc;
        public bool HasQty;
        public decimal Qty;
    }

    // 红字冲销的请求：原凭证（fiscal_year、period、sign、no）、红字凭证日期 voucher_date、可选 allow_repeat（允许再次/分次冲销）
    // 与可选 entries（部分冲销的分录列表）。
    internal sealed class GlReverseAsk
    {
        // 原凭证的会计年度；0 表示登录前校验时还不知道登录年度。
        public int Year;
        public int Period;
        public string Sign;
        public int No;
        // 红字凭证日期；空串取登录日期。
        public string Date;
        public bool AllowRepeat;
        public List<GlReverseEntry> Entries = new List<GlReverseEntry>();

        public GlKey Source()
        {
            GlKey key = new GlKey();
            key.Year = Year;
            key.Period = Period;
            key.Sign = Sign;
            key.No = No;
            return key;
        }
    }

    // gl/vouchers/reverse 的请求校验与锁键。登录前只校验形状（loginYear 传 0），登录后补齐年度并核对。
    internal static class GlReverseReq
    {
        public const string Op = "reverse";
        public const string Path = Requests.GlRoot + Op;
        const int MaxEntries = 1000;

        public static GlReverseAsk Parse(Dictionary<string, object> body, int loginYear)
        {
            GlKey key = GlReq.Key(body, loginYear);
            GlReverseAsk ask = new GlReverseAsk();
            ask.Period = key.Period;
            ask.Sign = key.Sign;
            ask.No = key.No;
            object year = GlReq.Field(body, "fiscal_year");
            ask.Year = year == null ? loginYear : GlReq.IntIn(year, "fiscal_year", 1900, 9999);
            ask.Date = GlReq.OptDate(GlReq.Field(body, "voucher_date"), "voucher_date");
            ask.AllowRepeat = ListArgs.OptBool(body, "allow_repeat", "allow_repeat");
            ask.Entries = ParseEntries(GlReq.Field(body, "entries"));
            if (loginYear > 0 && ask.Year > loginYear)
            {
                throw GlReq.Bad("fiscal_year 不能晚于登录年度 " + Int(loginYear), "fiscal_year");
            }
            if (loginYear > 0 && ask.Date.Length > 0 && !ask.Date.StartsWith(Int(loginYear) + "-", StringComparison.Ordinal))
            {
                throw GlReq.Bad("红字凭证日期 voucher_date 必须在登录年度 " + Int(loginYear) + " 内", "voucher_date");
            }
            return ask;
        }

        static List<GlReverseEntry> ParseEntries(object raw)
        {
            List<GlReverseEntry> list = new List<GlReverseEntry>();
            if (raw == null)
            {
                return list;
            }
            IList arr = raw as IList;
            if (arr == null || arr.Count < 2 || arr.Count > MaxEntries)
            {
                throw GlReq.Bad("entries 必须是 2 到 " + Int(MaxEntries) + " 条分录的数组", "entries");
            }
            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < arr.Count; i++)
            {
                GlReverseEntry item = ParseEntry(arr[i], "entries[" + Int(i) + "]");
                if (!seen.Add(item.Entry))
                {
                    throw GlReq.Bad("entries 有重复的分录号 " + Int(item.Entry), "entries[" + Int(i) + "]");
                }
                list.Add(item);
            }
            return list;
        }

        static GlReverseEntry ParseEntry(object raw, string at)
        {
            GlReverseEntry item = new GlReverseEntry();
            if (raw is int || raw is long)
            {
                item.Entry = GlReq.IntIn(raw, at, 1, 10000);
                return item;
            }
            Dictionary<string, object> map = raw as Dictionary<string, object>;
            if (map == null)
            {
                throw GlReq.Bad("entries 每项必须是分录号整数或对象 {entry, amount?, fc?, qty?}", at);
            }
            CheckEntryKeys(map, at);
            object entryObj = GlReq.Field(map, "entry");
            if (entryObj == null)
            {
                throw GlReq.Bad("缺少 entry", at + ".entry");
            }
            item.Entry = GlReq.IntIn(entryObj, at + ".entry", 1, 10000);
            ParseOptDec(map, "amount", at, out item.HasAmount, out item.Amount);
            ParseOptDec(map, "fc", at, out item.HasFc, out item.Fc);
            ParseOptDec(map, "qty", at, out item.HasQty, out item.Qty);
            if ((item.HasFc || item.HasQty) && !item.HasAmount)
            {
                throw GlReq.Bad("指定 fc 或 qty 时必须同时指定 amount", at);
            }
            return item;
        }

        static void CheckEntryKeys(Dictionary<string, object> map, string at)
        {
            foreach (string key in map.Keys)
            {
                if (key != "entry" && key != "amount" && key != "fc" && key != "qty")
                {
                    throw GlReq.Bad("entries 不支持字段 " + key, at + "." + key);
                }
            }
        }

        static void ParseOptDec(Dictionary<string, object> map, string name, string at, out bool has, out decimal value)
        {
            has = false;
            value = 0;
            object raw = GlReq.Field(map, name);
            if (raw == null)
            {
                return;
            }
            decimal parsed;
            if (!TryDec(raw, out parsed) || parsed <= 0)
            {
                throw GlReq.Bad(name + " 必须是大于 0 的数字", at + "." + name);
            }
            has = true;
            value = parsed;
        }

        static bool TryDec(object raw, out decimal value)
        {
            value = 0;
            if (raw is bool)
            {
                return false;
            }
            if (raw is int)
            {
                value = (int)raw;
                return true;
            }
            if (raw is long)
            {
                value = (long)raw;
                return true;
            }
            if (raw is decimal)
            {
                value = (decimal)raw;
                return true;
            }
            if (raw is double)
            {
                double d = (double)raw;
                if (double.IsNaN(d) || double.IsInfinity(d))
                {
                    return false;
                }
                value = Convert.ToDecimal(d, CultureInfo.InvariantCulture);
                return true;
            }
            string s = raw as string;
            return s != null && decimal.TryParse(s.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
        }

        // 锁键：原凭证 "gl:<年度>:<期间>:<类别>:<凭证号>"，新凭证编号 "new:gl:<类别>"（与 gl/vouchers/create 互斥），
        // 以及 "gl:post"（与记账、取消记账互斥：原凭证的记账状态在冲销过程中不能变）。
        public static string[] LockKeys(Dictionary<string, object> body, string loginYear)
        {
            object year = Requests.Field(body, "fiscal_year");
            string fiscal = year == null ? loginYear : Requests.KeyPart(year);
            string sign = Requests.KeyPart(Requests.Field(body, "sign"));
            return new string[]
            {
                "gl:" + fiscal + ":" + Requests.KeyPart(Requests.Field(body, "period")) + ":" + sign + ":"
                    + Requests.KeyPart(Requests.Field(body, "no")),
                "new:gl:" + sign,
                "gl:post"
            };
        }

        internal static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
