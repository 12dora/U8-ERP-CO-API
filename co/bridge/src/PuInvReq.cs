using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 采购发票参照采购入库单、采购订单生单的登录前校验。字段名不分大小写。
    // 表头：cPBVCode（税务发票号，必填）、cPBVBillType（01 专用 / 02 普通，缺省 01）、dPBVDate、cPBVMemo，部门、业务员等 U8 界面可填的
    // 字段（HeadKeys）和 cdefine1–16；参照采购订单另收 red（红字发票）。
    // 表体各来源合计 1 到 LineCap.MaxLines 行：source_line_id、quantity，可选单价 / 税率覆盖、cbmemo、cdefine22–37。
    internal static class PuInvReq
    {
        static readonly string[] HeadKeys = new string[]
        {
            "cpbvcode", "cpbvbilltype", "dpbvdate", "cpbvmemo", "cptcode", "cdepcode", "cpersoncode", "cunitcode", "cpaycode",
            "cvenbank", "cvenaccount", RateKey, ExchKey
        };
        internal const string RateKey = "ipbvtaxrate";
        internal const string ExchKey = "cexchrate";
        internal const string PoSource = "purchase_order";
        internal const string RedKey = "red";

        // 给 meta 路由用。
        internal static string[] HeadKeyList()
        {
            return (string[])HeadKeys.Clone();
        }

        // fromPo：参照采购订单，另收 red。
        internal static bool HeadKey(string low, bool fromPo)
        {
            return Array.IndexOf(HeadKeys, low) >= 0 || GenDefines.HeadKey(low) || (fromPo && low == RedKey);
        }

        // 无来源新增：另收供应商、币种、扣税类别（运费发票）和 red。
        internal static bool FreeHeadKey(string low)
        {
            return low == "cvencode" || low == "cexch_name" || low == PuInv.TaxKindKey || HeadKey(low, true);
        }

        // 单张的 id + lines 是一个来源；multi 为 true 时出错字段写成 sources.<i>.lines.<j>.x。
        public static void CheckGenerate(Dictionary<string, object> head, GenSource[] sources, bool multi, bool fromPo)
        {
            CheckHead(head, fromPo);
            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < sources.Length; i++)
            {
                try
                {
                    CheckLines(sources[i].Lines, seen);
                }
                catch (BridgeException ex)
                {
                    throw multi ? FieldPath.Under(ex, FieldPath.Item(GenSources.Field, i)) : ex;
                }
            }
        }

        static void CheckHead(Dictionary<string, object> head, bool fromPo)
        {
            if (head == null)
            {
                throw BridgeException.BadField("head.cpbvcode", "缺少发票号 cPBVCode");
            }
            foreach (KeyValuePair<string, object> kv in head)
            {
                string low = kv.Key == null ? "" : kv.Key.ToLowerInvariant();
                if (!HeadKey(low, fromPo))
                {
                    throw BridgeException.BadField(FieldPath.Join("head", kv.Key), "不能设置字段 " + kv.Key)
                        .WithHint(FieldPath.WritableHint);
                }
                if (!(kv.Value is string) && !AnyValue(low))
                {
                    throw BridgeException.BadField(FieldPath.Join("head", kv.Key), "字段 " + kv.Key + " 必须是字符串");
                }
            }
            CheckBasics(head);
            if (BillType(head) == PuBillType.Freight)
            {
                throw BridgeException.BadField("head.cpbvbilltype", "运费发票没有来源单据，请用新增 vouchers/create");
            }
        }

        // 税率、汇率、自定义项也收数字，red 是布尔（StockCo.RedHead 核对）。
        static bool AnyValue(string low)
        {
            return low == RateKey || low == ExchKey || low == RedKey || GenDefines.HeadKey(low);
        }

        // 发票号、发票类型、日期、备注和其余可填字段的取值；新增（SrcLessReq）共用。
        internal static void CheckBasics(Dictionary<string, object> head)
        {
            string code = Text(head, "cpbvcode");
            if (code.Length == 0)
            {
                throw BridgeException.BadField("head.cpbvcode", "缺少发票号 cPBVCode");
            }
            if (code.Length > 30)
            {
                throw BridgeException.BadField("head.cpbvcode", "发票号不能超过 30 个字符");
            }
            PuInv.CheckTaxKind(head, BillType(head));
            string date = Text(head, "dpbvdate");
            DateTime day;
            if (date.Length > 0 && !DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out day))
            {
                throw BridgeException.BadField("head.dpbvdate", "发票日期必须是 yyyy-MM-dd");
            }
            if (Text(head, "cpbvmemo").Length > 255)
            {
                throw BridgeException.BadField("head.cpbvmemo", "备注不能超过 255 个字符");
            }
            PuGenHead.Check(head, RateKey, ExchKey);
            PuInv.CheckFeeHeadRate(head, BillType(head));
            decimal rate;
            if (BillType(head) == PuBillType.Plain && StockUnits.Dec(Text(head, RateKey), out rate) && rate != 0m)
            {
                throw BridgeException.BadField("head." + RateKey, "普通发票税率必须为 0");
            }
        }

        static void CheckLines(object[] lines, HashSet<int> seen)
        {
            if (lines == null || lines.Length < 1 || lines.Length > LineCap.MaxLines)
            {
                throw BridgeException.BadField("lines", LineCap.BodyRange(1));
            }
            for (int i = 0; i < lines.Length; i++)
            {
                try
                {
                    Dictionary<string, object> line = GenLineOf(lines[i], false);
                    if (!seen.Add(MfgReq.LineId(line)))
                    {
                        throw BridgeException.BadField("lines.source_line_id", "来源明细重复");
                    }
                    LineQty(line);
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
            }
        }

        // 采购退货单、到货拒收单生单表体行：source_line_id、quantity，另收件数 inum。
        internal static Dictionary<string, object> RedLineOf(object raw)
        {
            Dictionary<string, object> line = LineOf(raw, delegate(string low) { return low == PuSrcUnit.NumKey; });
            PuSrcUnit.CheckNum(line);
            return line;
        }

        // 到货单、采购发票生单表体行：在 source_line_id、quantity 之外另收单价与税率覆盖（ioricost、ioritaxcost、itaxrate）、
        // cbmemo、cdefine22–37；到货单（arrival）另收仓库 cwhcode、件数 inum。
        internal static Dictionary<string, object> GenLineOf(object raw, bool arrival)
        {
            Dictionary<string, object> line = LineOf(raw, delegate(string low) { return GenLineKey(low, arrival); });
            PuPriceOverride.Check(line, false);
            if (arrival)
            {
                PuSrcUnit.CheckNum(line);
            }
            if (Text(line, "cbmemo").Length > 255)
            {
                throw BridgeException.BadField("lines.cbmemo", "备注不能超过 255 个字符");
            }
            GenDefines.Check(line, "lines");
            return line;
        }

        internal static bool GenLineKey(string low, bool arrival)
        {
            return low == "source_line_id" || low == "quantity" || PuPriceOverride.IsKey(low, false) || low == "cbmemo"
                || GenDefines.LineKey(low) || (arrival && (low == "cwhcode" || low == PuSrcUnit.NumKey));
        }

        // 数量；负数只用于红字入库单并入蓝字发票（是否允许按 GenSourceTargets 的声明在解析时已核对），其余规则同 MfgReq.LineQty。
        internal static decimal LineQty(Dictionary<string, object> line)
        {
            decimal qty;
            if (!Json.TryQty(MfgReq.Raw(line, "quantity"), out qty) || qty >= 0m)
            {
                return MfgReq.LineQty(line);
            }
            StockUnits.RequireSix(qty, "lines.quantity", "quantity");
            return qty;
        }

        static Dictionary<string, object> LineOf(object raw, Func<string, bool> extra)
        {
            Dictionary<string, object> line = raw as Dictionary<string, object>;
            if (line == null)
            {
                throw BridgeException.BadField("lines", "表体行不是对象");
            }
            foreach (string key in line.Keys)
            {
                string low = key == null ? "" : key.ToLowerInvariant();
                if (low == "source_line_id" || low == "quantity" || (extra != null && extra(low)))
                {
                    continue;
                }
                throw BridgeException.BadField(FieldPath.Join("lines", key), "不能设置字段 " + key);
            }
            return line;
        }

        // 01 专用发票、02 普通发票、03 运费发票（只能新增），缺省 01。
        internal static string BillType(Dictionary<string, object> head)
        {
            string type = Text(head, "cpbvbilltype");
            if (type.Length == 0)
            {
                return PuBillType.Special;
            }
            if (!PuBillType.Is(type))
            {
                throw BridgeException.BadField("head.cpbvbilltype", "cPBVBillType 只能是 01、02 或 03");
            }
            return type;
        }

        internal static string Text(Dictionary<string, object> map, string name)
        {
            return MfgReq.Text(map, name);
        }
    }
}
