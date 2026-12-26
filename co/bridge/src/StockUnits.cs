using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 有换算率的存货要带辅计量。参照生单的行带来源行的辅计量单位（ApplySource）。08/09 的单价金额 U8 不算，桥按数量和单价补。
    // 数字的解析、取整和比较在 StockUnitsNum.cs。
    internal static partial class StockUnits
    {
        const string InvSql = "select iGroupType, cGroupCode, cSTComUnitCode, cComUnitCode from Inventory where cInvCode=?";
        const string RateSql = "select iChangRate from ComputationUnit where cComunitCode=? and cGroupCode=?";
        const string RateOnlySql = "select iChangRate from ComputationUnit where cComunitCode=?";
        // 改行时要记下原值的列：各类型的数量与件数成对（StockDom.MiscQty / MiscNum 及账面、核准、应发数量）。
        static readonly string[] BeforeNames = new string[]
        {
            "cInvCode", "cAssUnit", "iInvExchRate", "iQuantity", "iNum", "iTVQuantity", "iTVNum", "iAVQuantity", "iAVNum",
            "iCVCQuantity", "iCVCNum", "iCVQuantity", "iCVNum", "iTvChkQuantity", "iTVChkNum", "iNQuantity", "iNNum",
            "iPlanQuantity", "iPlanNum", "iActiQuantity", "iActiNum"
        };

        public static void FixPrice(List<string> names, Dictionary<string, string> row)
        {
            ApplyPrice(Get(row, "iQuantity"), Get(row, "iUnitCost"), Get(row, "iPrice"),
                delegate(string name, string value) { PutNamed(names, row, name, value); });
        }

        // 改行看的是这次 op 里调用方送来的字段，不看装入行上原来有没有单价。
        public static void FixPriceSent(object dom, object row, bool sentPrice, bool sentCost, bool sentQty, List<string> schema)
        {
            if (sentPrice && !sentCost)
            {
                decimal price;
                decimal qty;
                if (!Dec(DomRows.Get(row, "iPrice"), out price) || !Dec(DomRows.Get(row, "iQuantity"), out qty) || qty == 0m)
                {
                    return;
                }
                StockDom.SetCell(dom, row, "iUnitCost", Price(price / qty), schema);
                return;
            }
            if (!sentQty && !sentCost)
            {
                return;
            }
            decimal cost;
            decimal qtyOnly;
            if (!Dec(DomRows.Get(row, "iUnitCost"), out cost) || !Dec(DomRows.Get(row, "iQuantity"), out qtyOnly))
            {
                return;
            }
            StockDom.SetCell(dom, row, "iPrice", Money(qtyOnly * cost), schema);
        }

        // 来源行（表别名 alias）要带出的列：SrcUnit 是来源的辅计量单位，UnitQty、UnitNum 是来源的数量和件数；SrcRate 只在
        // 浮动换算（iGroupType=2）时给出 = 来源数量 / 件数，固定换算仍按单位档案。来源行缺省带 cInvCode、cUnitID、iQuantity、
        // iNum；检验单传自己的列名。
        internal static string SourceUnitCols(string alias)
        {
            return SourceUnitCols(alias, "cUnitID", "iQuantity", "iNum");
        }

        internal static string SourceUnitCols(string alias, string unit, string qty, string num)
        {
            string count = alias + "." + num;
            return alias + "." + unit + " as SrcUnit, " + NumText(alias + "." + qty) + " as UnitQty, " + NumText(count) + " as UnitNum,"
                + " case when isnull(" + count + ",0)<>0 and exists(select 1 from Inventory u"
                + " where u.cInvCode=" + alias + ".cInvCode and u.iGroupType=2) then " + NumText(alias + "." + qty + "/" + count)
                + " else '' end as SrcRate";
        }

        static string NumText(string expr)
        {
            return "convert(varchar(40), convert(decimal(28,10), " + expr + "))";
        }

        // 参照生单的新行（存货、数量已写好）：带来源的辅计量单位、换算率（SourceUnitCols）和按本次数量算的件数。
        // 没有计量单位组的存货什么都不写。
        internal static void ApplySource(object conn, object dom, object row, Dictionary<string, object> src, List<string> schema)
        {
            UnitAsk ask = SourceAsk(src, DomRows.Get(row, "cInvCode"), DomRows.Get(row, "iQuantity"));
            WritePlan(dom, row, "iNum", Build(conn, ask), schema);
        }

        // 浮动换算的件数按来源的数量与件数折算（EvenNum）。
        internal static UnitAsk SourceAsk(Dictionary<string, object> src, string inv, string qty)
        {
            UnitAsk ask = Ask(inv, CoRows.Col(src, "SrcUnit"), CoRows.Col(src, "SrcRate"), "", qty, true);
            ask.SrcQty = CoRows.Col(src, "UnitQty");
            ask.SrcNum = CoRows.Col(src, "UnitNum");
            return ask;
        }

        // 改写数量之前行上的存货、单位、换算率和各组数量、件数（UnitJob.Before）；行上没有的列为空串。
        internal static Dictionary<string, string> Before(object row)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in BeforeNames)
            {
                map[name] = DomRows.Get(row, name).Trim();
            }
            return map;
        }

        // 改已有行：存货、单位、换算率都没变时，浮动换算的件数按本行原来的数量与件数折算（EvenNum）。
        internal static UnitAsk EditAsk(UnitAsk ask, Dictionary<string, string> before, string qtyName, string numName)
        {
            if (before != null && SameCell(before, "cInvCode", ask.Inv) && SameCell(before, "cAssUnit", ask.Unit)
                && SameRate(before["iInvExchRate"], ask.Rate))
            {
                ask.SrcQty = before[qtyName];
                ask.SrcNum = before[numName];
            }
            return ask;
        }

        static bool SameCell(Dictionary<string, string> before, string name, string now)
        {
            return string.Equals(before[name], Trimmed(now), StringComparison.OrdinalIgnoreCase);
        }

        static bool SameRate(string was, string now)
        {
            decimal a;
            decimal b;
            bool known = Dec(was, out a);
            return known == Dec(now, out b) && a == b;
        }

        public static void Apply(object conn, List<string> names, Dictionary<string, string> row,
            string qtyName, string numName, bool forceNum)
        {
            UnitAsk ask = Ask(Get(row, "cInvCode"), Get(row, "cAssUnit"), Get(row, "iInvExchRate"),
                Get(row, numName), Get(row, qtyName), forceNum);
            Plan plan = Build(conn, ask);
            if (plan == null)
            {
                return;
            }
            PutNamed(names, row, "cAssUnit", plan.Unit);
            PutNamed(names, row, "iInvExchRate", plan.Rate);
            PutNamed(names, row, numName, plan.Num);
        }

        public static void ApplyDom(object conn, object dom, object row, UnitJob job)
        {
            if (job.Schema == null)
            {
                job.Schema = DomRows.Schema(dom);
            }
            UnitAsk ask = Ask(DomRows.Get(row, "cInvCode"), DomRows.Get(row, "cAssUnit"),
                DomRows.Get(row, "iInvExchRate"), DomRows.Get(row, job.NumName), DomRows.Get(row, job.QtyName), job.Force);
            WritePlan(dom, row, job.NumName, Build(conn, EditAsk(ask, job.Before, job.QtyName, job.NumName)), job.Schema);
        }

        static void WritePlan(object dom, object row, string numName, Plan plan, List<string> schema)
        {
            if (plan == null)
            {
                return;
            }
            SetIf(dom, row, "cAssUnit", plan.Unit, schema);
            SetIf(dom, row, "iInvExchRate", plan.Rate, schema);
            SetIf(dom, row, numName, plan.Num, schema);
        }

        // 红字行（数量为负）：件数、金额也须为负，单价不能为负。只给金额时单价由它算出，所以先查金额；金额按 2 位取整后可能为 0，单价另查。
        // costSent 为 false（修改没有改数量、单价、金额）时不查单价：行上原有的单价不因改别的字段被拒绝。
        public static void CheckRedSigns(string qtyText, string numText, string costText, string priceText, string at, bool costSent = true)
        {
            decimal qty;
            if (!Dec(qtyText, out qty) || qty >= 0m)
            {
                return;
            }
            RequireNotPositive(numText, FieldPath.Join(at, "inum"), "数量为负时件数不能为正");
            RequireNotPositive(priceText, FieldPath.Join(at, "iprice"), "数量为负时金额不能为正");
            decimal cost;
            if (costSent && Dec(costText, out cost) && cost < 0m)
            {
                throw BridgeException.BadField(FieldPath.Join(at, "iunitcost"), "数量为负时单价不能为负");
            }
        }

        static void RequireNotPositive(string text, string field, string message)
        {
            decimal value;
            if (Dec(text, out value) && value > 0m)
            {
                throw BridgeException.BadField(field, message);
            }
        }

        static void ApplyPrice(string qtyText, string costText, string priceText, Action<string, string> write)
        {
            if (costText.Trim().Length > 0)
            {
                decimal qty;
                decimal cost;
                if (Dec(qtyText, out qty) && Dec(costText, out cost))
                {
                    write("iPrice", Money(qty * cost));
                }
                return;
            }
            decimal price;
            decimal qtyOnly;
            if (priceText.Trim().Length == 0 || !Dec(priceText, out price) || !Dec(qtyText, out qtyOnly) || qtyOnly == 0m)
            {
                return;
            }
            write("iUnitCost", Price(price / qtyOnly));
        }

        static Plan Build(object conn, UnitAsk ask)
        {
            string code = Trimmed(ask.Inv);
            if (code.Length == 0)
            {
                return null;
            }
            return PlanOf(conn, Rows.One(conn, InvSql, new object[] { code }), ask);
        }

        // row 是存货的计量单位设置（InvSql），没有计量单位组时返回 null。只有要查单位档案的换算率时才用 conn。
        internal static Plan PlanOf(object conn, Dictionary<string, object> row, UnitAsk ask)
        {
            if (row == null || !Grouped(CoRows.Col(row, "iGroupType")))
            {
                return null;
            }
            Plan plan = new Plan();
            plan.Unit = PickUnit(ask.Unit, row);
            plan.Rate = PickRate(conn, ask.Rate, plan.Unit, row);
            plan.Num = PickNum(ask, plan.Rate, CoRows.Col(row, "iGroupType"));
            if (EmptyPlan(plan))
            {
                return null;
            }
            return plan;
        }

        static UnitAsk Ask(string inv, string unit, string rate, string num, string qty, bool forceNum)
        {
            UnitAsk ask = new UnitAsk();
            ask.Inv = inv;
            ask.Unit = unit;
            ask.Rate = rate;
            ask.Num = num;
            ask.Qty = qty;
            ask.ForceNum = forceNum;
            return ask;
        }

        static string Trimmed(string text)
        {
            return text == null ? "" : text.Trim();
        }

        static string PickUnit(string unit, Dictionary<string, object> row)
        {
            string picked = Trimmed(unit);
            if (picked.Length > 0)
            {
                return picked;
            }
            picked = CoRows.Col(row, "cSTComUnitCode");
            if (picked.Length > 0)
            {
                return picked;
            }
            return CoRows.Col(row, "cComUnitCode");
        }

        static string PickRate(object conn, string rateText, string unit, Dictionary<string, object> row)
        {
            string rate = Trimmed(rateText);
            decimal known;
            if (Dec(rate, out known) && known > 0m)
            {
                return rate;
            }
            return RateOf(conn, unit, CoRows.Col(row, "cComUnitCode"), CoRows.Col(row, "cGroupCode"));
        }

        static string PickNum(UnitAsk ask, string rate, string group)
        {
            string num = Trimmed(ask.Num);
            if ((ask.ForceNum || num.Length == 0) && rate.Length > 0)
            {
                return CountOf(group, ask, rate);
            }
            return num;
        }

        // 本次数量的件数：浮动换算（iGroupType=2）按原数量与原件数折算，折算不了和固定换算的按换算率 rate 算。
        internal static string CountOf(string group, UnitAsk ask, string rate)
        {
            decimal type;
            string even = Dec(group, out type) && type == 2m ? EvenNum(ask.Qty, ask.SrcQty, ask.SrcNum) : "";
            return even.Length > 0 ? even : NumOf(ask.Qty, rate);
        }

        // 本次数量 × 原件数 / 原数量，只在最后取整：换算率保留的位数有限，用它反算会有尾差。
        // 原数量、原件数取来源行或本行改写之前的值；缺一个、为 0 或符号相反时为空。
        static string EvenNum(string qtyText, string wasQtyText, string wasNumText)
        {
            decimal qty;
            decimal wasQty;
            decimal wasNum;
            if (!Dec(qtyText, out qty) || !Dec(wasQtyText, out wasQty) || !Dec(wasNumText, out wasNum)
                || Math.Sign(wasQty) * Math.Sign(wasNum) <= 0)
            {
                return "";
            }
            return Price(qty * wasNum / wasQty);
        }

        static bool EmptyPlan(Plan plan)
        {
            return plan.Unit.Length == 0 && plan.Rate.Length == 0 && plan.Num.Length == 0;
        }

        static string RateOf(object conn, string unit, string main, string group)
        {
            if (unit.Length == 0)
            {
                return "";
            }
            if (main.Length > 0 && string.Equals(unit, main.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return "1";
            }
            Dictionary<string, object> row = null;
            if (group.Trim().Length > 0)
            {
                row = Rows.One(conn, RateSql, new object[] { unit, group.Trim() });
            }
            if (row == null)
            {
                row = Rows.One(conn, RateOnlySql, new object[] { unit });
            }
            if (row == null)
            {
                return "";
            }
            decimal rate;
            string text = CoRows.Col(row, "iChangRate");
            if (!Dec(text, out rate) || rate <= 0m)
            {
                return "";
            }
            return text.Trim();
        }

        static string NumOf(string qtyText, string rateText)
        {
            decimal qty;
            decimal rate;
            if (!Dec(qtyText, out qty) || !Dec(rateText, out rate) || rate <= 0m)
            {
                return "";
            }
            return Price(qty / rate);
        }

        static void SetIf(object dom, object row, string name, string value, List<string> schema)
        {
            if (value == null || value.Length == 0)
            {
                return;
            }
            StockDom.SetCell(dom, row, name, value, schema);
        }

        static bool Grouped(string text)
        {
            decimal group;
            return Dec(text, out group) && group != 0m;
        }

        static void PutNamed(List<string> names, Dictionary<string, string> row, string key, string value)
        {
            if (value == null || value.Length == 0)
            {
                return;
            }
            string canon = Canon(names, key);
            if (canon == null)
            {
                return;
            }
            row[canon] = value;
        }

        static string Canon(List<string> names, string key)
        {
            if (names == null)
            {
                return key;
            }
            for (int i = 0; i < names.Count; i++)
            {
                if (string.Equals(names[i], key, StringComparison.OrdinalIgnoreCase))
                {
                    return names[i];
                }
            }
            return null;
        }

        static string Get(Dictionary<string, string> row, string name)
        {
            if (row == null || name == null)
            {
                return "";
            }
            string value;
            if (!row.TryGetValue(name, out value) || value == null)
            {
                return "";
            }
            return value.Trim();
        }

        internal sealed class Plan
        {
            public string Unit;
            public string Rate;
            public string Num;
        }

        internal sealed class UnitAsk
        {
            public string Inv;
            public string Unit;
            public string Rate;
            public string Num;
            public string Qty;
            public bool ForceNum;
            // 折算件数的原数量和原件数：参照生单取来源行，改已有行取本行原值；没有时按换算率算。
            public string SrcQty;
            public string SrcNum;
        }

        internal sealed class UnitJob
        {
            public string QtyName;
            public string NumName;
            public bool Force;
            public List<string> Schema;
            // 改已有行时 StockUnits.Before 记下的原值；新行为 null。
            public Dictionary<string, string> Before;
        }
    }
}
