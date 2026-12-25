using System;
using System.Collections.Generic;

namespace U8Co
{
    // 参照请购单生单时的 U8 取价（本文件是唯一归属）：采购选项「订单参照请购生单重新取价」打开时，调用方没给单价的行由 U8 的
    // VoucherCO_PU.DoGetCost 按「其它单据单价录入方式」取价（取自供应商存货价格表价格、最新价格；手工录入时 U8 不取）。
    // 取到的单价替换请购单带来的单价；取不到时保留原值，仍没有单价时 400。取价在保存事务之前，只读。
    internal static partial class PuAppGen
    {
        internal const string LookupOption = "bCopyCGQGDToCGDDReGetCost";

        internal static bool AnyLookup(List<PuAppGenLine> lines)
        {
            return lines.Exists(delegate(PuAppGenLine line) { return line.Lookup; });
        }

        // 取价用的表体字段副本。空白行算价税要求有单价，缺单价的行先填 0。
        internal static Dictionary<string, string> AskFields(PuAppGenLine line)
        {
            Dictionary<string, string> fields = new Dictionary<string, string>(line.Fields, line.Fields.Comparer);
            if (!HasPrice(fields))
            {
                fields["iunitprice"] = "0";
            }
            return fields;
        }

        // found：取价后表体行的 iunitprice、itaxprice、ipertaxrate、btaxcost。单价按 btaxcost 取含税或无税；不大于 0 视为没取到。
        // 调用方没给行税率、表头税率时，税率取取价结果。
        internal static void TakeCost(PuAppGenLine line, Dictionary<string, string> head, Dictionary<string, string> found)
        {
            string name = PuCalc.Tax(found["btaxcost"]) ? "itaxprice" : "iunitprice";
            decimal price;
            if (!PuCalc.TryDec(found[name], out price) || price <= 0m)
            {
                return;
            }
            line.Fields.Remove("itaxprice");
            line.Fields.Remove("iunitprice");
            line.Fields[name] = PuCalc.Text(price);
            decimal rate;
            if (!line.OwnTax && !PuFields.Has(head, "itaxrate") && PuCalc.TryDec(found["ipertaxrate"], out rate) && rate >= 0m)
            {
                line.Fields["ipertaxrate"] = PuCalc.Text(rate);
            }
        }

        const string NoCost = "必须填写单价或含税单价（U8 取价没有取到单价）";

        // 取价之后仍没有单价的行 400，field 同 Load。
        internal static void RequirePrices(WorkContext ctx, GenSource[] sources, List<PuAppGenLine> lines)
        {
            int at = 0;
            GenSources.Each(ctx.Item, sources, delegate(GenSource one)
            {
                EachLine(one.Lines, delegate(int i) { RequirePrice(lines[at++].Fields, NoCost); });
            });
        }
    }

    internal static partial class PurchaseEdit
    {
        // DoGetCost 的取价类型：0、1、2 结果一致，3 不取价（实测）。
        const short CostKind = 0;

        // 按订单表头和各行建一套 DOM 交给 U8 取价，只把需要取价的行的结果写回 plan；DOM 用完即弃。
        static void LookUpCost(WorkContext ctx, object co, Dictionary<string, string> head, List<PuAppGenLine> plan)
        {
            List<Dictionary<string, string>> body = new List<Dictionary<string, string>>();
            foreach (PuAppGenLine line in plan)
            {
                body.Add(PuAppGen.AskFields(line));
            }
            object[] doms = new object[2];
            try
            {
                BlankDoms(ctx, co, doms, new Dictionary<string, string>(head, head.Comparer), body);
                object[] args = new object[] { CostKind, doms[0], doms[1], "" };
                ComUtil.CallRef(co, "DoGetCost", args, new int[] { 2, 3 });
                doms[1] = args[2];
                string err = Values.Text(args[3]).Trim();
                if (err.Length > 0)
                {
                    throw new BridgeException(409, "u8_rejected", err);
                }
                TakeCosts(doms[1], head, plan);
            }
            finally
            {
                ComUtil.Final(doms[1]);
                ComUtil.Final(doms[0]);
            }
        }

        // U8 保持行序（实测）；存货对不上时不写回任何价格。
        static void TakeCosts(object dom, Dictionary<string, string> head, List<PuAppGenLine> plan)
        {
            List<object> rows = DomRows.RowsOf(dom);
            try
            {
                if (rows.Count != plan.Count)
                {
                    throw new BridgeException(500, "internal", "取价后的表体行数不一致");
                }
                for (int i = 0; i < plan.Count; i++)
                {
                    if (!PuAppGen.Same(Clean(DomRows.Get(rows[i], "cinvcode")), PuFields.Get(plan[i].Fields, "cinvcode").Trim()))
                    {
                        throw new BridgeException(500, "internal", "取价后的表体行顺序不一致");
                    }
                    if (plan[i].Lookup)
                    {
                        PuAppGen.TakeCost(plan[i], head, CostOf(rows[i]));
                    }
                }
            }
            finally
            {
                ReleaseRows(rows);
            }
        }

        static Dictionary<string, string> CostOf(object row)
        {
            Dictionary<string, string> found = new Dictionary<string, string>();
            foreach (string name in new string[] { "iunitprice", "itaxprice", "ipertaxrate", "btaxcost" })
            {
                found[name] = DomRows.Get(row, name);
            }
            return found;
        }
    }
}
