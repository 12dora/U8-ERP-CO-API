using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // gl/transfer/fx 的请求。Accounts 为空取全部可结转的外币末级科目（GlFxCheck.Accounts）；Sign 空串取 U8 汇兑损益
    // 结转定义上的类别；No 为 0 由桥取号（只在手工编号的账套上用到）。
    internal sealed class GlFxAsk
    {
        public int Year;
        public int Period;
        public List<string> Accounts = new List<string>();
        public bool ByPerson;
        public string Sign = "";
        public int No;
        public bool ConfirmUnposted;
        public bool AllowRepeat;

        // U8 BalanceRule 的期间参数 yyyyMM。
        public string YearMonth
        {
            get { return Year.ToString("0000", CultureInfo.InvariantCulture) + Period.ToString("00", CultureInfo.InvariantCulture); }
        }

        public string Title()
        {
            return "汇兑损益结转 " + GlTransferReq.Int(Year) + "年" + GlTransferReq.Int(Period) + "期";
        }
    }

    // 登录前的字段校验（只抛 400）、锁键和常量。处理在 GlFx。第二级写入：只对测试账套开放（TestAccountGate）。
    internal static class GlFxReq
    {
        public const string Path = "/u8co/v1/gl/transfer/fx";
        // 权限规则键（PermRegistryGlNet）：U8「转账生成 - 汇兑损益」GL1508；另要填制凭证 GL0201（GlFx.Run）。
        public const string Rule = "write:gl:transfer:fx";
        public const string Action = "gl_transfer_fx";
        public const string TestOnly = "汇兑损益结转只对配置为测试账套的账套开放";
        public const string Sub = "GL";
        // U8 生成的汇兑损益凭证在 GL_accvouch.coutsign 上的标记。
        public const string OutSign = "汇兑损益";
        // 一次最多指定的科目数。
        public const int MaxAccounts = 200;

        internal static readonly string[] Spec = new string[]
        {
            Path, "fiscal_year", "period", "accounts", "by_person", "sign", "no", "confirm_unposted", "allow_repeat"
        };

        public static bool IsPath(string path)
        {
            return path == Path;
        }

        // loginYear 为 0 时只校验形状（登录前）；登录后 fiscal_year 必须是登录日期的年份（U8 以登录日期作凭证日期）。
        public static GlFxAsk Parse(Dictionary<string, object> body, int loginYear)
        {
            GlFxAsk ask = new GlFxAsk();
            ask.Year = GlReq.IntIn(Need(body, "fiscal_year"), "fiscal_year", 1900, 9999);
            ask.Period = GlReq.IntIn(Need(body, "period"), "period", 1, 12);
            ask.Accounts = Accounts(GlReq.Field(body, "accounts"));
            ask.ByPerson = ListArgs.OptBool(body, "by_person", "by_person");
            ask.ConfirmUnposted = ListArgs.OptBool(body, "confirm_unposted", "confirm_unposted");
            ask.AllowRepeat = ListArgs.OptBool(body, "allow_repeat", "allow_repeat");
            object sign = GlReq.Field(body, "sign");
            ask.Sign = sign == null ? "" : GlReq.SignText(sign, "sign");
            object no = GlReq.Field(body, "no");
            ask.No = no == null ? 0 : GlReq.IntIn(no, "no", 1, short.MaxValue);
            if (loginYear > 0 && ask.Year != loginYear)
            {
                throw GlReq.Bad("fiscal_year 必须是登录日期 date 的年份 " + GlTransferReq.Int(loginYear), "fiscal_year");
            }
            return ask;
        }

        static object Need(Dictionary<string, object> body, string name)
        {
            object value = GlReq.Field(body, name);
            if (value == null)
            {
                throw GlReq.Bad("缺少 " + name, name);
            }
            return value;
        }

        // 科目编码数组：去空白、去重（保持顺序），只许字母数字，1 到 MaxAccounts 个。
        static List<string> Accounts(object value)
        {
            List<string> list = new List<string>();
            if (value == null)
            {
                return list;
            }
            IList raw = value as IList;
            if (raw == null || raw.Count == 0 || raw.Count > MaxAccounts)
            {
                throw GlReq.Bad("accounts 必须是 1 到 " + GlTransferReq.Int(MaxAccounts) + " 个科目编码的数组", "accounts");
            }
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < raw.Count; i++)
            {
                string code = OneAccount(raw[i], i);
                if (seen.Add(code))
                {
                    list.Add(code);
                }
            }
            return list;
        }

        static string OneAccount(object item, int index)
        {
            string code = item as string;
            code = code == null ? "" : code.Trim();
            if (code.Length == 0 || code.Length > 40 || !Plain(code))
            {
                throw GlReq.Bad("accounts 的每一项必须是科目编码（字母或数字）", "accounts[" + GlTransferReq.Int(index) + "]");
            }
            return code;
        }

        static bool Plain(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (!char.IsLetterOrDigit(text[i]))
                {
                    return false;
                }
            }
            return true;
        }

        // 锁键同期间损益结转（GlTransferReq.LockKeys）："gl:transfer:<年度>-<期间>"、"gl:post"、"period:gl"、
        // 常见类别的 "new:gl:<类别>"；给了 sign 且不在常见类别里时另锁它。
        public static string[] LockKeys(Dictionary<string, object> body)
        {
            List<string> keys = new List<string>(GlTransferReq.LockKeys(body));
            string sign = Requests.Field(body, "sign") as string;
            sign = sign == null ? "" : sign.Trim();
            if (sign.Length > 0 && Array.IndexOf(GlTransferReq.Signs, sign) < 0)
            {
                keys.Add("new:gl:" + sign);
            }
            return keys.ToArray();
        }
    }
}
