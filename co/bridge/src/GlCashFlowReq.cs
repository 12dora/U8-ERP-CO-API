using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 一条分录的现金流量：entry 是凭证行号（GL_accvouch.inid）。
    internal sealed class GlCfLine
    {
        public int Entry;
        public List<GlFlow> Flows = new List<GlFlow>();
    }

    // 现金流量录入的请求：凭证键（会计年度取登录年度）和整张凭证的现金流量（没列出的分录清空）。
    internal sealed class GlCfAsk
    {
        public GlKey Key;
        public List<GlCfLine> Lines = new List<GlCfLine>();

        public int Rows()
        {
            int n = 0;
            foreach (GlCfLine line in Lines)
            {
                n += line.Flows.Count;
            }
            return n;
        }
    }

    // gl/vouchers/cash_flow 的请求校验。登录前只校验形状（loginYear 传 0），登录后补年度。
    // 金额同凭证的方向规则：debit、credit 只填一个且不为 0；红字凭证用负数（U8 的现金流量随分录取负）。
    internal static class GlCashFlowReq
    {
        public const string Op = "cash_flow";
        public const string Path = Requests.GlRoot + Op;
        // 权限规则键（PermRegistryGlCashFlow）。
        public const string RuleKey = "write:gl:cash_flow";
        public const int MaxLines = 50;
        public const int MaxFlows = 50;
        const decimal AmountMax = 1000000000000m;
        static readonly string[] LineNames = new string[] { "entry", "cash_flow" };
        static readonly string[] FlowNames = new string[] { "item", "debit", "credit" };

        public static GlCfAsk Parse(Dictionary<string, object> body, int loginYear)
        {
            GlCfAsk ask = new GlCfAsk();
            ask.Key = GlReq.Key(body, loginYear);
            object[] lines = GlReq.Field(body, "lines") as object[];
            if (lines == null || lines.Length > MaxLines)
            {
                throw GlReq.Bad("lines 必须是不超过 " + Int(MaxLines) + " 条分录的数组（空数组表示清空现金流量）", "lines");
            }
            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < lines.Length; i++)
            {
                GlCfLine line;
                try
                {
                    line = Line(lines[i]);
                }
                catch (BridgeException ex)
                {
                    throw GlReq.Under(ex, FieldPath.Item("lines", i));
                }
                if (!seen.Add(line.Entry))
                {
                    throw GlReq.Bad("分录 " + Int(line.Entry) + " 重复出现", FieldPath.Join(FieldPath.Item("lines", i), "entry"));
                }
                ask.Lines.Add(line);
            }
            return ask;
        }

        static GlCfLine Line(object raw)
        {
            Dictionary<string, object> row = raw as Dictionary<string, object>;
            if (row == null)
            {
                throw GlReq.Bad("lines 的元素必须是对象");
            }
            Allow(row, LineNames, "lines");
            GlCfLine line = new GlCfLine();
            line.Entry = GlReq.IntIn(GlReq.Field(row, "entry"), "entry", 1, 32767);
            object[] flows = GlReq.Field(row, "cash_flow") as object[];
            if (flows == null || flows.Length < 1 || flows.Length > MaxFlows)
            {
                throw GlReq.Bad("cash_flow 必须是 1 到 " + Int(MaxFlows) + " 项的数组（分录不要现金流量时不列出该分录）", "cash_flow");
            }
            for (int i = 0; i < flows.Length; i++)
            {
                try
                {
                    line.Flows.Add(Flow(flows[i]));
                }
                catch (BridgeException ex)
                {
                    throw GlReq.Under(ex, FieldPath.Item("cash_flow", i));
                }
            }
            return line;
        }

        static GlFlow Flow(object raw)
        {
            Dictionary<string, object> map = raw as Dictionary<string, object>;
            if (map == null)
            {
                throw GlReq.Bad("cash_flow 的元素必须是对象");
            }
            Allow(map, FlowNames, "cash_flow");
            GlFlow flow = new GlFlow();
            flow.Item = GlReq.OptText(map, "item", 20);
            if (flow.Item.Length == 0)
            {
                throw GlReq.Bad("现金流量项目 item 不能为空", "item");
            }
            object d = GlReq.Field(map, "debit");
            object c = GlReq.Field(map, "credit");
            if ((d == null) == (c == null))
            {
                throw GlReq.Bad("流入 debit 和流出 credit 必须且只能填一个", "debit");
            }
            flow.Debit = d == null ? 0 : Amount(d, "debit");
            flow.Credit = c == null ? 0 : Amount(c, "credit");
            return flow;
        }

        // 不为 0、最多两位小数、绝对值不超过 1000000000000。
        internal static decimal Amount(object value, string name)
        {
            decimal amount;
            if (!GlReq.TryNumber(value, out amount) || amount == 0 || Math.Abs(amount) > AmountMax)
            {
                throw GlReq.Bad(name + " 必须是不为 0、绝对值不超过 1000000000000 的数", name);
            }
            if (decimal.Round(amount, 2) != amount)
            {
                throw GlReq.Bad(name + " 最多两位小数", name);
            }
            return amount;
        }

        static void Allow(Dictionary<string, object> map, string[] names, string at)
        {
            foreach (string key in map.Keys)
            {
                if (Array.IndexOf(names, key) < 0)
                {
                    throw GlReq.Bad(at + " 不能设置字段 " + key, key);
                }
            }
        }

        internal static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
    }
}
