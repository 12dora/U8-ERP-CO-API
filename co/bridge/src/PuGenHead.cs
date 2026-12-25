using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 到货单、采购发票生单与新增共用的表头规则：文本字段的长度、税率、汇率。税率列名：到货单 itaxrate、发票 ipbvtaxrate；
    // 汇率列名：到货单 iexchrate、发票 cexchrate。
    internal static class PuGenHead
    {
        // 名称与最长字符数，成对。值须是字符串；编码是否存在、是否末级由 U8 保存时核对（部门、业务员、采购类型、付款条件、开票单位，实测）。
        static readonly string[] Texts = new string[]
        {
            "cptcode", "2", "cdepcode", "12", "cpersoncode", "20", "cpaycode", "3", "csccode", "2", "cunitcode", "30",
            "cvenbank", "200", "cvenaccount", "50"
        };

        // 登录前：文本字段的类型与长度、税率、汇率、自定义项的取值。名单由调用方核过。
        internal static void Check(Dictionary<string, object> head, string rateKey, string exchKey)
        {
            CheckTexts(head);
            decimal value;
            string rate = MfgReq.Text(head, rateKey);
            if (rate.Length > 0 && (!StockUnits.Dec(rate, out value) || value < 0m || value >= 1000m))
            {
                throw BridgeException.BadField("head." + rateKey, "税率不正确");
            }
            string exch = MfgReq.Text(head, exchKey);
            if (exch.Length > 0 && (!StockUnits.Dec(exch, out value) || value <= 0m))
            {
                throw BridgeException.BadField("head." + exchKey, "汇率必须大于 0");
            }
            GenDefines.Check(head, "head");
        }

        static void CheckTexts(Dictionary<string, object> head)
        {
            for (int i = 0; i < Texts.Length; i += 2)
            {
                object raw = MfgReq.Raw(head, Texts[i]);
                if (raw != null && (!(raw is string) || ((string)raw).Trim().Length > int.Parse(Texts[i + 1], CultureInfo.InvariantCulture)))
                {
                    throw BridgeException.BadField("head." + Texts[i], "字段 " + Texts[i] + " 必须是不超过 " + Texts[i + 1] + " 个字符的字符串");
                }
            }
        }

        // 单据汇率：没给取来源的；本位币只能是 1。
        internal static decimal Exch(Dictionary<string, object> head, string exchKey, bool home, decimal source)
        {
            string text = MfgReq.Text(head, exchKey);
            decimal value;
            if (text.Length == 0 || !StockUnits.Dec(text, out value))
            {
                return source;
            }
            if (home && value != 1m)
            {
                throw BridgeException.BadField("head." + exchKey, "本位币的汇率必须为 1");
            }
            return value;
        }

        // 表头给了税率时，没有自带税率的行按表头税率（同 U8 界面改表头税率）；其余行原样返回。
        internal static Dictionary<string, object> WithRate(Dictionary<string, object> line, string headRate)
        {
            if (headRate.Length == 0 || PuPriceOverride.Given(line, "itaxrate"))
            {
                return line;
            }
            Dictionary<string, object> copy = new Dictionary<string, object>(line);
            copy["itaxrate"] = headRate;
            return copy;
        }

        // 请求里有这个字段（含空串）就用它，没有取来源的值。
        internal static string Pick(Dictionary<string, object> head, string key, string source)
        {
            return MfgReq.Raw(head, key) != null ? MfgReq.Text(head, key) : source;
        }
    }
}
