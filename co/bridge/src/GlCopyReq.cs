using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 复制凭证的请求：源凭证（period、sign、no，会计年度取登录年度）、新凭证日期 voucher_date、新凭证类别 sign_to、份数 copies。
    internal sealed class GlCopyAsk
    {
        public int Period;
        public string Sign;
        public int No;
        // 新凭证日期；空串取源凭证日期（所在期间已结账时 400）。
        public string Date;
        // 新凭证类别；空串同源凭证。
        public string SignTo;
        public int Copies;

        public GlKey Source(int year)
        {
            GlKey key = new GlKey();
            key.Year = year;
            key.Period = Period;
            key.Sign = Sign;
            key.No = No;
            return key;
        }

        public string TargetSign()
        {
            return SignTo.Length > 0 ? SignTo : Sign;
        }
    }

    // gl/vouchers/copy 的请求校验与锁键。登录前只校验形状（loginYear 传 0），登录后补查登录年度。
    internal static class GlCopyReq
    {
        public const string Op = "copy";
        public const string Path = Requests.GlRoot + Op;
        // 权限规则键（PermRegistryGlCopy）。
        public const string RuleKey = "write:gl:copy";
        public const int MaxCopies = 20;

        public static GlCopyAsk Parse(Dictionary<string, object> body, int loginYear)
        {
            GlKey key = GlReq.Key(body, loginYear);
            GlCopyAsk ask = new GlCopyAsk();
            ask.Period = key.Period;
            ask.Sign = key.Sign;
            ask.No = key.No;
            ask.Date = GlReq.OptDate(GlReq.Field(body, "voucher_date"), "voucher_date");
            object to = GlReq.Field(body, "sign_to");
            ask.SignTo = to == null ? "" : GlReq.SignText(to, "sign_to");
            object copies = GlReq.Field(body, "copies");
            ask.Copies = copies == null ? 1 : GlReq.IntIn(copies, "copies", 1, MaxCopies);
            if (loginYear > 0 && ask.Date.Length > 0 && !ask.Date.StartsWith(Int(loginYear) + "-", StringComparison.Ordinal))
            {
                throw GlReq.Bad("新凭证日期 voucher_date 必须在登录年度 " + Int(loginYear) + " 内", "voucher_date");
            }
            return ask;
        }

        // 锁键：源凭证 "gl:<年度>:<期间>:<类别>:<凭证号>"（复制期间源凭证不能被改、删），新凭证编号 "new:gl:<目标类别>"（与 create 互斥）。
        public static string[] LockKeys(Dictionary<string, object> body, string loginYear)
        {
            string sign = Requests.KeyPart(Requests.Field(body, "sign"));
            object to = Requests.Field(body, "sign_to");
            string target = to == null ? sign : Requests.KeyPart(to);
            return new string[]
            {
                "gl:" + loginYear + ":" + Requests.KeyPart(Requests.Field(body, "period")) + ":" + sign + ":"
                    + Requests.KeyPart(Requests.Field(body, "no")),
                "new:gl:" + target
            };
        }

        internal static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
