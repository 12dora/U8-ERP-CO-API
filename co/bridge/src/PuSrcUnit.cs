using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 到货单、采购退货单、到货拒收单新行的辅计量：单位、换算率、件数，都按正数算，红字单写行时取负（Put 的 sign）。
    // 换算规则在 PuFields（ApplyUnit、FloatRate、FillFloat），这里只把来源行或存货档案换成它的输入。
    internal sealed class PuSrcUnit
    {
        internal const string NumKey = "inum";
        const decimal NumMax = 1000000000000m;
        internal string Unit = "";
        internal decimal Rate;
        internal decimal Num;

        // 登录前校验调用方给的件数：正数、最多 6 位小数；没给不查。
        internal static void CheckNum(Dictionary<string, object> raw)
        {
            string text = MfgReq.Text(raw, NumKey);
            if (text.Length == 0)
            {
                return;
            }
            decimal num;
            if (!StockUnits.Dec(text, out num) || num <= 0m || num > NumMax)
            {
                throw BridgeException.BadField("lines." + NumKey, "件数必须大于 0 且不超过 1000000000000");
            }
            StockUnits.RequireSix(num, "lines." + NumKey, "件数");
        }

        // 参照来源行（列 GroupType、cUnitID、ChangRate、SrcQty、SrcNum）：单位取来源行；固定换算（1）取 ChangRate，没有时用来源数量 ÷ 件数；
        // 浮动换算（2）按 PuFields.FillFloat。来源行没有辅计量时不写，此时调用方不能给件数。
        internal static PuSrcUnit OfSource(Dictionary<string, object> src, decimal qty, Dictionary<string, object> raw)
        {
            string group = CoRows.Col(src, "GroupType");
            string unit = CoRows.Col(src, "cUnitID");
            Dictionary<string, string> line = Line(qty, raw);
            decimal rate = 0m;
            if (group == "2" && unit.Length > 0)
            {
                PuFields.FillFloat(line, qty, PuInv.Num(CoRows.Col(src, "SrcQty")), PuInv.Num(CoRows.Col(src, "SrcNum")));
                rate = PuFields.FloatRate(2m, line, line);
            }
            else if (group == "1" && unit.Length > 0)
            {
                rate = FixedRate(src);
            }
            if (rate > 0m)
            {
                return Made(unit, rate, line, qty);
            }
            if (PuFields.Has(line, NumKey))
            {
                throw BridgeException.BadField("lines." + NumKey, "来源行没有辅计量单位，不能填写件数");
            }
            return new PuSrcUnit();
        }

        // 无来源行：规则同采购订单行（PuFields.ApplyUnit）。固定换算的存货没有采购默认单位或换算率、调用方也没给单位和件数时不写辅计量。
        internal static PuSrcUnit OfItem(object conn, Dictionary<string, object> item, decimal qty, Dictionary<string, object> raw)
        {
            Dictionary<string, string> line = Line(qty, raw);
            line["cinvcode"] = CoRows.Col(item, "cInvCode");
            Dictionary<string, string> caller = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Give(line, caller, "cunitid", MfgReq.Text(raw, "cunitid"));
            Give(line, caller, NumKey, MfgReq.Text(raw, NumKey));
            string group = CoRows.Col(item, "GroupType");
            if (group == "1" && caller.Count == 0
                && (CoRows.Col(item, "cUnitID").Length == 0 || PuInv.Num(CoRows.Col(item, "ChangRate")) <= 0m))
            {
                return new PuSrcUnit();
            }
            if (group == "2")
            {
                PuFields.FillFloat(line, qty, 0m, 0m);
            }
            PuFields.ApplyUnit(conn, line, caller);
            decimal rate = PuInv.Num(PuFields.Get(line, "iinvexchrate"));
            return rate > 0m ? Made(PuFields.Get(line, "cunitid"), rate, line, qty) : new PuSrcUnit();
        }

        // 写进新行：没有辅计量时 inum 写 0，有时写 cunitid、iinvexchrate 和带符号的件数。
        internal void Put(object dom, object row, List<string> schema, int sign)
        {
            if (Rate <= 0m)
            {
                StockDom.SetCell(dom, row, NumKey, "0", schema);
                return;
            }
            StockDom.SetCell(dom, row, "cunitid", Unit, schema);
            StockDom.SetCell(dom, row, "iinvexchrate", StockUnits.Price(Rate), schema);
            StockDom.SetCell(dom, row, NumKey, StockUnits.Price(sign * Num), schema);
        }

        static PuSrcUnit Made(string unit, decimal rate, Dictionary<string, string> line, decimal qty)
        {
            PuSrcUnit made = new PuSrcUnit();
            made.Unit = unit;
            made.Rate = rate;
            made.Num = PuFields.Has(line, NumKey) ? PuInv.Num(PuFields.Get(line, NumKey)) : StockUnits.Round6(qty / rate);
            return made;
        }

        static decimal FixedRate(Dictionary<string, object> src)
        {
            decimal rate = PuInv.Num(CoRows.Col(src, "ChangRate"));
            decimal num = PuInv.Num(CoRows.Col(src, "SrcNum"));
            return rate > 0m || num == 0m ? rate : PuInv.Num(CoRows.Col(src, "SrcQty")) / num;
        }

        static Dictionary<string, string> Line(decimal qty, Dictionary<string, object> raw)
        {
            Dictionary<string, string> line = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            line["iquantity"] = qty.ToString(CultureInfo.InvariantCulture);
            Give(line, line, NumKey, MfgReq.Text(raw, NumKey));
            return line;
        }

        static void Give(Dictionary<string, string> line, Dictionary<string, string> caller, string key, string value)
        {
            if (value.Length > 0)
            {
                line[key] = value;
                caller[key] = value;
            }
        }
    }

    // 到货单、采购退货单、到货拒收单新行的自由项 cfree1–10：参照生单照抄来源行，无来源取请求行；没有值的不写。
    internal static class PuSrcFree
    {
        const int Count = 10;

        internal static bool Key(string low)
        {
            return ArapReq.Span(low, "cfree", 1, Count);
        }

        // 来源查询的列（以逗号开头）。
        internal static string Cols(string alias)
        {
            string text = "";
            for (int n = 1; n <= Count; n++)
            {
                text += ", " + alias + ".cFree" + n.ToString(CultureInfo.InvariantCulture) + " as " + Name(n);
            }
            return text;
        }

        internal static void Put(object dom, object row, List<string> schema, Dictionary<string, object> from)
        {
            for (int n = 1; n <= Count; n++)
            {
                string value = MfgReq.Text(from, Name(n));
                if (value.Length > 0)
                {
                    StockDom.SetCell(dom, row, Name(n), value, schema);
                }
            }
        }

        static string Name(int n)
        {
            return "cfree" + n.ToString(CultureInfo.InvariantCulture);
        }
    }
}
