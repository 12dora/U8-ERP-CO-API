using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 采购订单参照请购单生成：一张或多张请购单的行换成 PurchaseEdit 新增用的表头、表体字段。
    // 供应商由调用方给出；单价由调用方给出，没给时按采购选项取请购单行的原币单价或由 U8 取价（PuAppGenCost.cs）。
    // 表头部门、业务员、采购类型、备注、自定义项缺省取第一张请购单；行上的自由项、自定义项、项目、需求跟踪、备注取请购单行。
    // 可参照的条件与 U8 参照列表（视图 copyapplist）一致：已审核、未关闭、没有合同数量、业务流程允许订单参照请购单。
    // 超请购数量由 U8 按采购选项 bOverAPP 判断。保存见 PurchaseEditGen.cs，取数见 PuAppGenSql.cs。
    internal static partial class PuAppGen
    {
        internal const string SourceName = "purchase_requisition";
        internal const string PriceOption = "bCopyCGQGDToCGDDUseQGDPirce";
        internal const string CurrencyOption = "bCopyVouchCanUseDiffCurrency";
        const string NoPrice = "必须填写单价或含税单价（采购选项「订单参照请购生单携带价格」未打开，或请购单行没有同币种单价）";

        // 登录前校验：表头同采购订单新增（cvencode 必填）；表体收 source_line_id、quantity 和 LineKey 的字段。
        internal static void CheckRequest(WorkItem item)
        {
            HeadOf(item.Head);
            GenSources.Each(item, GenSources.Of(item, item.Id, item.Lines), delegate(GenSource one)
            {
                EachLine(one.Lines, delegate(int i) { LineOf(one.Lines[i]); });
            });
        }

        // 表体可写字段：采购订单行去掉存货、数量和自由项（这些取请购单行）。
        internal static bool LineKey(string low)
        {
            return low != "cinvcode" && low != "iquantity" && !low.StartsWith("cfree", StringComparison.Ordinal)
                && PuFields.Allowed(low, false);
        }

        // 逐行执行，400 的 field 补上 lines.<i>（单张来源也补）；来源下标由 GenSources.Each 补。
        static void EachLine(object[] lines, Action<int> act)
        {
            for (int i = 0; i < lines.Length; i++)
            {
                try
                {
                    act(i);
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
            }
        }

        internal static Dictionary<string, string> HeadOf(Dictionary<string, object> head)
        {
            Dictionary<string, string> fields = PuFields.Head(head ?? new Dictionary<string, object>());
            if (!PuFields.Has(fields, "cvencode"))
            {
                throw BridgeException.BadField("head.cvencode", "必须填写供应商");
            }
            PuFields.CheckHead(fields);
            return fields;
        }

        internal static PuAppGenLine LineOf(object raw)
        {
            Dictionary<string, object> row = raw as Dictionary<string, object>;
            if (row == null)
            {
                throw BridgeException.BadField("lines", "表体行必须是对象");
            }
            Dictionary<string, object> rest = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> pair in row)
            {
                string low = pair.Key == null ? "" : pair.Key.ToLowerInvariant();
                if (low == "source_line_id" || low == "quantity")
                {
                    continue;
                }
                if (!LineKey(low))
                {
                    throw BridgeException.BadField(FieldPath.Join("lines", pair.Key), "不能设置字段 " + pair.Key)
                        .WithHint(FieldPath.WritableHint);
                }
                rest[pair.Key] = pair.Value;
            }
            PuAppGenLine line = new PuAppGenLine();
            line.AutoId = MfgReq.LineId(row);
            line.Qty = MfgReq.LineQty(row);
            line.Fields = PuFields.Line(rest);
            PuFields.CheckLine(line.Fields, false);
            return line;
        }

        // 表头缺省：第一张请购单的部门、业务员、采购类型、备注；请购单也没有部门时 400。
        internal static void FillHead(Dictionary<string, string> head, Dictionary<string, object> first)
        {
            foreach (string name in new string[] { "cdepcode", "cpersoncode", "cptcode", "cmemo" })
            {
                Default(head, name, CoRows.Col(first, name));
            }
            FillDefines(head, first);
            if (!PuFields.Has(head, "cdepcode"))
            {
                throw BridgeException.BadField("head.cdepcode", "必须填写部门");
            }
        }

        // 表头自定义项 cdefine1–16：调用方给了的为准（空串即留空），没给的取请购单表头。
        static void FillDefines(Dictionary<string, string> head, Dictionary<string, object> first)
        {
            foreach (KeyValuePair<string, string> pair in GenDefines.Pick(null, first, 1, 16))
            {
                Default(head, pair.Key, pair.Value);
            }
            List<string> blank = new List<string>();
            foreach (KeyValuePair<string, string> pair in head)
            {
                if (GenDefines.HeadKey(pair.Key.ToLowerInvariant()) && pair.Value.Length == 0)
                {
                    blank.Add(pair.Key);
                }
            }
            foreach (string name in blank)
            {
                head.Remove(name);
            }
        }

        // 币种缺省取各行一致的请购币种（空视为本位币）；选项不允许币种不一致时订单币种须与各行相同。外币汇率缺省取请购单行。
        internal static void FillCurrency(Dictionary<string, string> head, List<PuAppGenLine> lines, string home, bool mixed)
        {
            string order = PuFields.Get(head, "cexch_name").Trim();
            for (int i = 0; i < lines.Count; i++)
            {
                string own = lines[i].Currency(home);
                if (order.Length == 0)
                {
                    order = own;
                }
                if (Same(own, order) || (mixed && PuFields.Has(head, "cexch_name")))
                {
                    continue;
                }
                if (mixed)
                {
                    throw BridgeException.BadField("head.cexch_name", "请购单行的币种不一致，必须填写订单币种");
                }
                throw new BridgeException(409, "state_mismatch", "请购单行的币种 " + own + " 与订单币种 " + order
                    + " 不一致，采购选项「订单拷贝请购单允许币种不一致」未打开");
            }
            head["cexch_name"] = order;
            FillRate(head, lines, home, order);
        }

        static void FillRate(Dictionary<string, string> head, List<PuAppGenLine> lines, string home, string order)
        {
            if (PuFields.Has(head, "nflat") || Same(order, home))
            {
                return;
            }
            for (int i = 0; i < lines.Count; i++)
            {
                decimal rate;
                if (Same(lines[i].Currency(home), order) && PuCalc.TryDec(CoRows.Col(lines[i].Row, "Rate"), out rate) && rate > 0m)
                {
                    head["nflat"] = PuCalc.Text(rate);
                    return;
                }
            }
            throw BridgeException.BadField("head.nflat", "外币订单必须填写汇率");
        }

        // 一行订单字段：调用方给的字段优先，其余取请购单行；另写 U8 回写请购单要读的来源字段。
        internal static void FillLine(PuAppGenLine line, Dictionary<string, string> head, string home, bool price)
        {
            Dictionary<string, string> to = line.Fields;
            Dictionary<string, object> row = line.Row;
            to["cinvcode"] = CoRows.Col(row, "cInvCode");
            to["iquantity"] = line.Qty.ToString(CultureInfo.InvariantCulture);
            for (int i = 0; i < CarryNames.Length; i++)
            {
                Default(to, CarryNames[i], CoRows.Col(row, CarryNames[i]));
            }
            if (!PuFields.Has(head, "darrivedate"))
            {
                Default(to, "darrivedate", CoRows.Col(row, "Need"));
            }
            if (!PuFields.Has(head, "itaxrate"))
            {
                Default(to, "ipertaxrate", CoRows.Col(row, "Tax"));
            }
            FillUnit(line);
            if (price && Same(line.Currency(home), PuFields.Get(head, "cexch_name").Trim()))
            {
                FillPrice(to, row);
            }
            if (!line.Lookup)
            {
                RequirePrice(to, NoPrice);
            }
            to["iappids"] = line.AutoId.ToString(CultureInfo.InvariantCulture);
            to["csource"] = "app";
            to["cupsocode"] = line.Code;
            // corufts 不在 zPurpotail 的 schema 里，照样写成属性：U8 回写请购单时用它做并发核对。
            to["corufts"] = CoRows.Col(row, "LineUfts");
        }

        // 辅计量单位取请购单行；浮动换算（2）的换算率取请购单行的数量与件数之比，调用方给了件数时取本次数量与件数之比，
        // 件数、换算率一致；固定换算由 PuFields.ApplyUnit 算。
        static void FillUnit(PuAppGenLine line)
        {
            Dictionary<string, string> to = line.Fields;
            string group = CoRows.Col(line.Row, "GroupType");
            string unit = CoRows.Col(line.Row, "cUnitID");
            if (group == "0" || unit.Length == 0
                || (PuFields.Has(to, "cunitid") && !Same(PuFields.Get(to, "cunitid").Trim(), unit)))
            {
                return;
            }
            to["cunitid"] = unit;
            if (group == "2")
            {
                PuFields.FillFloat(to, line.Qty, PuInv.Num(CoRows.Col(line.Row, "Qty")), PuInv.Num(CoRows.Col(line.Row, "Num")));
            }
        }

        // 请购单行的原币单价，口径按行上的 bTaxCost（含税 / 无税）；调用方给了任一单价时不取。
        static void FillPrice(Dictionary<string, string> to, Dictionary<string, object> row)
        {
            if (HasPrice(to))
            {
                return;
            }
            string tax = CoRows.Col(row, "OriTaxCost");
            string net = CoRows.Col(row, "OriCost");
            if (tax.Length > 0 && (CoRows.FlagOf(row, "TaxCost") || net.Length == 0))
            {
                to["itaxprice"] = tax;
            }
            else if (net.Length > 0)
            {
                to["iunitprice"] = net;
            }
        }

        internal static bool HasPrice(Dictionary<string, string> fields)
        {
            return PuFields.Has(fields, "itaxprice") || PuFields.Has(fields, "iunitprice");
        }

        static void RequirePrice(Dictionary<string, string> fields, string why)
        {
            if (!HasPrice(fields))
            {
                throw BridgeException.BadField("lines.iunitprice", why);
            }
        }

        static void Default(Dictionary<string, string> to, string name, string value)
        {
            if (!PuFields.Contains(to, name) && value.Length > 0)
            {
                to[name] = value;
            }
        }

        internal static bool Same(string left, string right)
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
    }

    internal sealed class PuAppGenLine
    {
        public int AutoId;
        public string Code;
        public decimal Qty;
        public decimal Received;
        public Dictionary<string, string> Fields;
        public Dictionary<string, object> Row;
        // 调用方没给单价且要由 U8 取价；调用方给了行税率时取价不改税率。
        public bool Lookup;
        public bool OwnTax;

        // 请购单行没有币种时按本位币。
        public string Currency(string home)
        {
            string own = CoRows.Col(Row, "cexch_name");
            return own.Length > 0 ? own : home;
        }
    }
}
