using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml;

namespace U8Co
{
    // U8ApCancel.cLsCancel.Save 的报文，照 U8 信用证模块（CreditCardMngr）拼的形状，测试账套实测跑通：
    // <canceldata cdwcode crpflag dhxdate bsamehx><close …><vouch …/>…</close></canceldata>。
    // vouch 必须是 close 的子节点（平级时 U8 找不到 vouch，拿收付款单自己核销自己）；bcancelall 必须带（缺了 VB 错误 13）；
    // 数值属性缺了会被 U8 当成空串再转数字，同样报 13，所以一律写全。用 DOM 生成，属性值不做字符串拼接。
    // 币种、汇率在 close 和每个 vouch 上都写收付款单的（闸门已保证单据同币种；单据自己的汇率不同也一样，同 U8，
    // 汇兑差额留给期末汇兑损益 9M）；*_f 是原币，不带 _f 的是本币。本币照 U8 外币 9P 的常见写法：close 本币 =
    // round(原币合计 × 汇率, 2)，各 vouch 逐个折算，尾差并到第一个 vouch，使 vouch 本币之和等于 close 本币
    // （U8 自己生成的核销绝大多数如此，少数尾差在最后一个 vouch）。本位币汇率 1 时本币就是原币。
    internal static class WriteoffXml
    {
        public static string Build(WriteoffPlan plan, string date)
        {
            XmlDocument doc = new XmlDocument();
            XmlElement root = doc.CreateElement("canceldata");
            doc.AppendChild(root);
            Attr(root, "cdwcode", plan.Dw);
            Attr(root, "crpflag", plan.Flag);
            Attr(root, "dhxdate", date);
            Attr(root, "bsamehx", "True");
            XmlElement close = doc.CreateElement("close");
            root.AppendChild(close);
            Attr(close, "cdwcode", plan.Dw);
            Attr(close, "cexchname", plan.Currency);
            Attr(close, "cjsdnum", plan.ReceiptCode);
            Attr(close, "crpflag", plan.Flag);
            Attr(close, "djsddate", plan.ReceiptDate);
            Attr(close, "bprepay", plan.Prepay ? "1" : "0");
            Attr(close, "iexchrate", Rate(plan.Rate));
            decimal sign = plan.Refund ? -1m : 1m;
            Attr(close, "id", Int(plan.Line));
            Attr(close, "ijsdhxamount_f", Money(sign * plan.Sum));
            Attr(close, "ijsdhxamount", Money(sign * Home(plan.Sum, plan.Rate)));
            PutRuleAttrs(close, plan.RuleMask, plan.RuleFields);
            List<WriteoffTarget> owners;
            List<KeyValuePair<int, decimal>> vouchs = Flat(plan, out owners);
            decimal[] home = Locals(plan);
            for (int i = 0; i < vouchs.Count; i++)
            {
                close.AppendChild(Vouch(doc, plan, owners[i], vouchs[i].Key, sign * vouchs[i].Value, sign * home[i]));
            }
            return root.OuterXml;
        }

        // 全部 vouch，按单据、单据内按 t.Vouchs 的顺序；owners 是每个 vouch 所属的单据。
        static List<KeyValuePair<int, decimal>> Flat(WriteoffPlan plan, out List<WriteoffTarget> owners)
        {
            List<KeyValuePair<int, decimal>> all = new List<KeyValuePair<int, decimal>>();
            owners = new List<WriteoffTarget>();
            foreach (WriteoffTarget t in plan.Targets)
            {
                if (t.Vouchs == null)
                {
                    all.Add(new KeyValuePair<int, decimal>(t.Line, t.Amount));
                    owners.Add(t);
                    continue;
                }
                foreach (KeyValuePair<int, decimal> v in t.Vouchs)
                {
                    all.Add(v);
                    owners.Add(t);
                }
            }
            return all;
        }

        // cvouchtype / cvouchcode / dvouchdate 是被核销单据；iinvid 是往来明细的 iBVid：按行项每行一个 vouch（U8 按它落行）；
        // 整张一个 vouch、iinvid 为 0（U8 按行先后分摊），应收应付单同样为 0。按行核销账套上的发票 vouch 带 hxstyle="3"。
        // 见 ArapWriteoffMerge。
        static XmlElement Vouch(XmlDocument doc, WriteoffPlan plan, WriteoffTarget t, int line, decimal amount, decimal home)
        {
            XmlElement v = doc.CreateElement("vouch");
            Attr(v, "cvouchtype", t.VType);
            Attr(v, "cvouchcode", t.Code);
            Attr(v, "dvouchdate", t.Date);
            Attr(v, "cinvcode", "");
            Attr(v, "cdigest", "");
            Attr(v, "iinvid", Int(line));
            Attr(v, "cexchname", plan.Currency);
            Attr(v, "iexchrate", Rate(plan.Rate));
            Attr(v, "icancelamount_f", Money(amount));
            Attr(v, "icancelamount", Money(home));
            Attr(v, "bcancelall", "false");
            if (t.Style != null)
            {
                Attr(v, "hxstyle", t.Style);
            }
            PutRuleAttrs(v, plan.RuleMask, t.RuleFields);
            return v;
        }

        // iHxRule != 0 时 U8 Save 按规则位校验/定位 <close> 与 <vouch> 的部门、业务员、合同、订单、项目、发货单属性。
        static readonly string[][] RuleMap = new string[][]
        {
            new string[] { "dept", "cdeptcode", "cdepcode" },
            new string[] { "person", "cperson", "cpersoncode" },
            new string[] { "contract", "ccontractid", "cconid" },
            new string[] { "ord", "corderno", "corderid" },
        };

        static void PutRuleAttrs(XmlElement e, int mask, Dictionary<string, string> fields)
        {
            if (mask == 0 || fields == null)
            {
                return;
            }
            for (int i = 0; i < RuleMap.Length; i++)
            {
                if ((mask & (1 << i)) != 0)
                {
                    string val = Field(fields, RuleMap[i][0]);
                    Attr(e, RuleMap[i][1], val);
                    Attr(e, RuleMap[i][2], val);
                }
            }
            if ((mask & 16) != 0)
            {
                string ic = Field(fields, "item_class");
                string code = Field(fields, "item_code");
                Attr(e, "citem_class", ic);
                Attr(e, "cxmclass", ic);
                Attr(e, "citemcode", code);
                Attr(e, "cxm", code);
            }
            if ((mask & 32) != 0)
            {
                Attr(e, "cdlcode", Field(fields, "dl"));
            }
        }

        static string Field(Dictionary<string, string> fields, string key)
        {
            string val;
            return fields.TryGetValue(key, out val) ? val : "";
        }

        // 原币折本币，两位小数，四舍五入。
        public static decimal Home(decimal amount, decimal rate)
        {
            return Math.Round(amount * rate, 2, MidpointRounding.AwayFromZero);
        }

        // 各 vouch 的本币（顺序同 Flat）：逐个折算，尾差（close 本币减各 vouch 之和）按 0.01 从第一个起轮流摊，
        // 每个 vouch 偏离自己的折算值不超过 0.01（vouch 多于尾差分数时）；close 本币始终等于各 vouch 之和（同 U8 的核销行）。
        public static decimal[] Locals(WriteoffPlan plan)
        {
            List<WriteoffTarget> owners;
            List<KeyValuePair<int, decimal>> vouchs = Flat(plan, out owners);
            decimal[] home = new decimal[vouchs.Count];
            decimal sum = 0m;
            for (int i = 0; i < home.Length; i++)
            {
                home[i] = Home(vouchs[i].Value, plan.Rate);
                sum += home[i];
            }
            decimal tail = Home(plan.Sum, plan.Rate) - sum;
            decimal step = tail > 0m ? 0.01m : -0.01m;
            for (int i = 0; home.Length > 0 && tail != 0m; i = (i + 1) % home.Length)
            {
                home[i] += step;
                tail -= step;
            }
            return home;
        }

        // 汇率按库里的精度写，去掉末尾的 0（1 写成 "1"，7.1235000000 写成 "7.1235"）。
        public static string Rate(decimal rate)
        {
            return rate.ToString("0.##########", CultureInfo.InvariantCulture);
        }

        static void Attr(XmlElement e, string name, string value)
        {
            e.SetAttribute(name, value ?? "");
        }

        static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        static string Money(decimal value)
        {
            return value.ToString("0.00", CultureInfo.InvariantCulture);
        }
    }
}
