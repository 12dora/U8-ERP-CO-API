using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace U8Co
{
    // ia/estimate_cost 请求里的一行：Line 是采购入库单行 rdrecords01.AutoID；Cost 是不含税单价（≥0）；
    // Amount 是不含税金额，null 表示按单价 × 数量取整；HasCost 只用于 expect（null 表示「当前没有值」）。
    internal sealed class IaEstimateLine
    {
        public int Line;
        public decimal Cost;
        public decimal? Amount;
        public bool HasCost;
    }

    internal sealed class IaEstimateAsk
    {
        public List<IaEstimateLine> Lines = new List<IaEstimateLine>();
        public List<IaEstimateLine> Expect = new List<IaEstimateLine>();
    }

    // 存货核算暂估成本录入 ia/estimate_cost 在登录前的校验（400）、测试账套名单（403）、锁键和常量。处理在 IaEstimate。
    // 复现 U8「暂估成本录入」窗体（授权 IA0020）自己的写 SQL，U8 没有对应组件；第二级写入，只对测试账套开放。登录子系统 IA。
    internal static class IaEstimateReq
    {
        public const string Path = "/u8co/v1/ia/estimate_cost";
        public const string Action = "ia_estimate_cost";
        public const string Op = "estimate_cost";
        public const string RuleKey = "write:ia:estimate_cost";
        public const string TestOnly = "存货核算暂估成本录入只对配置为测试账套的账套开放";
        public const int LineMax = 200;
        // 单价最多 10 位小数（列 decimal(30,10)），金额最多 4 位小数（列 money）；两者原样写入，不按账套小数位取整。
        const int CostScale = 10;
        const int AmountScale = 4;
        static readonly Regex NumberRe = new Regex("^[0-9]{1,12}(\\.[0-9]{1,10})?\\z", RegexOptions.CultureInvariant);
        static readonly string[] LineKeys = new string[] { "inbound_line", "unit_cost", "amount" };

        // 登录前的字段名单（RequestsSpecs 的 ExtraSpecs）：dry_run、幂等键在字段校验前已取走。
        internal static readonly string[] Spec = new string[] { Path, "lines", "expect" };

        public static bool IsPath(string path)
        {
            return path == Path;
        }

        public static IaEstimateAsk Parse(Dictionary<string, object> body)
        {
            IaEstimateAsk ask = new IaEstimateAsk();
            IList lines = Requests.Field(body, "lines") as IList;
            if (lines == null || lines.Count < 1 || lines.Count > LineMax)
            {
                throw Bad("lines 必须是 1 到 " + Int(LineMax) + " 行 {inbound_line, unit_cost, amount?}", "lines");
            }
            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < lines.Count; i++)
            {
                IaEstimateLine one = Line(lines[i], FieldPath.Item("lines", i), false);
                if (!seen.Add(one.Line))
                {
                    throw Bad("lines 有重复的入库单行", FieldPath.Item("lines", i));
                }
                ask.Lines.Add(one);
            }
            ParseExpect(Requests.Field(body, "expect"), ask, seen);
            return ask;
        }

        // expect：改前的值，按入库单行逐项核对（unit_cost、amount 不写或写 null 表示当前为空）；只能列 lines 里有的行。
        static void ParseExpect(object value, IaEstimateAsk ask, HashSet<int> known)
        {
            if (value == null)
            {
                return;
            }
            IList list = value as IList;
            if (list == null || list.Count > LineMax)
            {
                throw Bad("expect 必须是 {inbound_line, unit_cost, amount} 的数组", "expect");
            }
            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < list.Count; i++)
            {
                string at = FieldPath.Item("expect", i);
                IaEstimateLine one = Line(list[i], at, true);
                if (!known.Contains(one.Line))
                {
                    throw Bad("expect 里的入库单行不在 lines 中", FieldPath.Join(at, "inbound_line"));
                }
                if (!seen.Add(one.Line))
                {
                    throw Bad("expect 有重复的入库单行", at);
                }
                ask.Expect.Add(one);
            }
        }

        static IaEstimateLine Line(object value, string at, bool expect)
        {
            Dictionary<string, object> one = Obj(value, at);
            IaEstimateLine line = new IaEstimateLine();
            line.Line = Id(Requests.Field(one, "inbound_line"), FieldPath.Join(at, "inbound_line"));
            object cost = Requests.Field(one, "unit_cost");
            if (!expect || cost != null)
            {
                line.Cost = Number(cost, FieldPath.Join(at, "unit_cost"), CostScale);
                line.HasCost = true;
            }
            object amount = Requests.Field(one, "amount");
            if (amount != null)
            {
                line.Amount = Number(amount, FieldPath.Join(at, "amount"), AmountScale);
            }
            return line;
        }

        static Dictionary<string, object> Obj(object value, string at)
        {
            Dictionary<string, object> one = value as Dictionary<string, object>;
            if (one == null)
            {
                throw Bad("每一项必须是对象", at);
            }
            foreach (string key in one.Keys)
            {
                if (Array.IndexOf(LineKeys, key) < 0)
                {
                    throw Bad("含未知字段 " + key, FieldPath.Join(at, key));
                }
            }
            return one;
        }

        static int Id(object value, string at)
        {
            long number = 0;
            if (value is int)
            {
                number = (int)value;
            }
            else if (value is long)
            {
                number = (long)value;
            }
            if (number < 1 || number > int.MaxValue)
            {
                throw Bad("inbound_line 必须是正整数（采购入库单行 AutoID）", at);
            }
            return (int)number;
        }

        // 非负数：JSON 数字或数字文本，不带指数；小数位不超过 scale。
        static decimal Number(object value, string at, int scale)
        {
            string text = Text(value);
            if (text == null || !NumberRe.IsMatch(text))
            {
                throw Bad(Last(at) + " 必须是非负数（最多 12 位整数）", at);
            }
            decimal n = decimal.Parse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
            int dot = text.IndexOf('.');
            if (dot >= 0 && text.Length - dot - 1 > scale)
            {
                throw Bad(Last(at) + " 最多 " + Int(scale) + " 位小数", at);
            }
            return n;
        }

        static string Text(object value)
        {
            if (value is int || value is long)
            {
                return Convert.ToString(value, CultureInfo.InvariantCulture);
            }
            if (value is decimal)
            {
                return ((decimal)value).ToString(CultureInfo.InvariantCulture);
            }
            if (value is double)
            {
                return DoubleText((double)value);
            }
            string s = value as string;
            return s == null ? null : s.Trim();
        }

        static string DoubleText(double d)
        {
            if (!(d >= 0) || d >= 1e13)
            {
                return null;
            }
            return ((decimal)d).ToString(CultureInfo.InvariantCulture);
        }

        // 去尾零的十进制文本（响应、日志）。
        internal static string Plain(decimal value)
        {
            string text = value.ToString(CultureInfo.InvariantCulture);
            return text.IndexOf('.') < 0 ? text : text.TrimEnd('0').TrimEnd('.');
        }

        // 锁键：存货核算的 "period:ia"（与记账、期末处理、月末结账串行）和每行 "ia:estimate:<AutoID>"。
        // 入库单表头登录后才知道，数据库里另对表头和行加 UPDLOCK。请求体不合法时（登录前已 400）返回空。
        public static string[] LockKeys(Dictionary<string, object> body)
        {
            IaEstimateAsk ask;
            try
            {
                ask = Parse(body);
            }
            catch (BridgeException)
            {
                return new string[0];
            }
            List<string> keys = new List<string>();
            keys.Add("period:ia");
            for (int i = 0; i < ask.Lines.Count; i++)
            {
                keys.Add("ia:estimate:" + Int(ask.Lines[i].Line));
            }
            return keys.ToArray();
        }

        public static string Title(IaEstimateAsk ask)
        {
            return "存货核算暂估成本录入 " + Int(ask.Lines.Count) + " 行";
        }

        internal static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        static string Last(string at)
        {
            int dot = at.LastIndexOf('.');
            return dot < 0 ? at : at.Substring(dot + 1);
        }

        internal static BridgeException Bad(string message, string field)
        {
            return new BridgeException(400, "bad_request", message, field);
        }
    }
}
