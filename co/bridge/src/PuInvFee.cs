using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 运费发票（cPBVBillType=03，Init 单据键 ypurbill，卡片 2502）与专用、普通发票不同的部分，其余同 PuInvFree / PuInvEdit。
    // 没有来源单据（U8 客户端只能手工录入或拷贝发票），行只收「应税劳务」存货，bExBill=1。
    // 扣税类别 idiscounttaxtype：1 应税内含（U8 缺省，税额 = 价税合计 × 税率），0 应税外加（税额 = 无税金额 × 税率）。
    // 行上给单价，或只给价税合计 iorisum（此时数量可以不填，单价为空）。金额与组件 BodyCheck 的结果逐项一致（实测）。
    internal static partial class PuInv
    {
        internal const string TaxKindKey = "idiscounttaxtype";
        internal const string SumKey = "iorisum";

        // 登录前校验：扣税类别只有运费发票可选。
        internal static void CheckTaxKind(Dictionary<string, object> head, string billType)
        {
            string kind = PuInvReq.Text(head, TaxKindKey);
            if (kind.Length == 0)
            {
                return;
            }
            if (billType != PuBillType.Freight)
            {
                throw BridgeException.BadField("head." + TaxKindKey, "只有运费发票可以指定扣税类别");
            }
            if (kind != "0" && kind != "1")
            {
                throw BridgeException.BadField("head." + TaxKindKey, "扣税类别只能是 0（应税外加）或 1（应税内含）");
            }
        }

        // 运费发票的税率（行、表头或存货档案的）：内含税额 = 价税合计 × 税率，到 100 时无税金额为 0 或为负；按取整后的税率判断。
        static void RequireFeeRate(decimal rate, string field)
        {
            if (rate < 0m || StockUnits.TaxRate(rate) >= 100m)
            {
                throw BridgeException.BadField(field, "运费发票的税率必须不小于 0 且小于 100");
            }
        }

        // 登录前校验表头税率；行没给税率时用它。
        internal static void CheckFeeHeadRate(Dictionary<string, object> head, string billType)
        {
            decimal rate;
            if (billType == PuBillType.Freight && StockUnits.Dec(PuInvReq.Text(head, PuInvReq.RateKey), out rate))
            {
                RequireFeeRate(rate, "head." + PuInvReq.RateKey);
            }
        }

        // 行的价格写法：运费发票可以给 iorisum，与单价二选一；专用、普通发票不收 iorisum。写了键就按给了算，空值同样拒绝。
        internal static void CheckFeeLine(Dictionary<string, object> raw, string billType)
        {
            bool sum = PuPriceOverride.Sent(raw, SumKey);
            if (billType != PuBillType.Freight)
            {
                if (sum)
                {
                    throw BridgeException.BadField("lines." + SumKey, "只有运费发票可以按价税合计 iorisum 录入");
                }
                return;
            }
            decimal rate;
            if (StockUnits.Dec(PuInvReq.Text(raw, "itaxrate"), out rate))
            {
                RequireFeeRate(rate, "lines.itaxrate");
            }
            if (!sum)
            {
                return;
            }
            decimal value;
            if (!StockUnits.Dec(PuInvReq.Text(raw, SumKey), out value) || value <= 0m || CurrencyCalc.Money(value) != value)
            {
                throw BridgeException.BadField("lines." + SumKey, "价税合计 iorisum 必须大于 0 且最多 2 位小数");
            }
            if (PuPriceOverride.HasPrice(raw, false))
            {
                throw BridgeException.BadField("lines." + SumKey, "价税合计 iorisum 不能和单价同时填写");
            }
        }

        // 新增行是否可以不填数量。
        internal static bool QtyOptional(string billType, Dictionary<string, object> raw)
        {
            return billType == PuBillType.Freight && PuPriceOverride.Given(raw, SumKey)
                && PuInvReq.Text(raw, "ipbvquantity").Length == 0;
        }

        static bool TaxInside(string kind)
        {
            return kind != "0";
        }

        static InvLine FeeLine(InvJob job, InvLine line, CurrencyCalc fx)
        {
            Dictionary<string, object> src = line.Src;
            if (!CoRows.FlagOf(src, "Service"))
            {
                throw new BridgeException(409, "state_mismatch",
                    "存货 " + CoRows.Col(src, "cInvCode") + " 不是应税劳务属性，不能用于运费发票");
            }
            string rate = Or(PuInvReq.Text(line.Raw, "itaxrate"), CoRows.Col(src, "ArcRate"));
            if (rate.Length == 0)
            {
                throw BridgeException.BadField("lines.itaxrate", "存货档案没有税率，必须填写税率 itaxrate");
            }
            FeeAsk ask = FeeAsk.Of(line.Raw, line.Qty, job.Red ? -1 : 1);
            ask.Rate = Num(rate);
            ask.Inside = TaxInside(PuInvReq.Text(job.Head, TaxKindKey));
            line.Amt = FeeAmounts(ask, fx);
            return line;
        }

        // 修改：没给的单价取行上的无税单价；行上没有单价（只录金额）时，改税率按无税金额重算，改数量不动金额；
        // 改单价要有数量，否则金额会算成 0。
        internal static FeeAsk FeeEdit(Dictionary<string, string> row, Dictionary<string, object> raw, decimal qty, int sign)
        {
            FeeAsk ask = FeeAsk.Of(raw, qty, sign);
            bool newRate = PuPriceOverride.Given(raw, "itaxrate");
            ask.Rate = Num(newRate ? PuInvReq.Text(raw, "itaxrate") : row["itaxrate"]);
            if (ask.Mode.Length > 0)
            {
                if (qty == 0m && ask.Mode != "sum")
                {
                    throw BridgeException.BadField("lines.ipbvquantity", "明细行没有数量，修改单价必须同时填写数量 ipbvquantity");
                }
                return ask;
            }
            if (qty != 0m && Num(row["ioricost"]) != 0m)
            {
                ask.Mode = "net";
                ask.Value = Num(row["ioricost"]);
                return ask;
            }
            ask.Mode = newRate ? "money" : "sum";
            ask.Value = Num(row[newRate ? "iorimoney" : SumKey]);
            return ask;
        }

        static readonly string[] FeeRowKeys = new string[] { "itaxrate", "ioricost", "iorimoney", SumKey };

        static Dictionary<string, string> FeeRow(object row)
        {
            Dictionary<string, string> map = new Dictionary<string, string>();
            for (int i = 0; i < FeeRowKeys.Length; i++)
            {
                map[FeeRowKeys[i]] = DomRows.Get(row, FeeRowKeys[i]).Trim();
            }
            return map;
        }

        // 键同 StockGen.PoAmounts。组件在运费发票上写的 iCost 是本币含税单价，不是无税单价；没有数量时三个单价都为空。
        internal static Dictionary<string, string> FeeAmounts(FeeAsk ask, CurrencyCalc fx)
        {
            RequireFeeRate(ask.Rate, "lines.itaxrate");
            decimal rate = StockUnits.TaxRate(ask.Rate);
            decimal r = rate / 100m;
            PriceLine line = ask.Mode == "tax" ? fx.FromTaxPrice(ask.Qty, ask.Value, r, ask.Inside)
                : ask.Mode == "net" ? fx.FromNetPrice(ask.Qty, ask.Value, r, ask.Inside)
                : ask.Mode == "money" ? fx.FromNet(ask.Qty, ask.Value, r, ask.Inside)
                : fx.FromSum(ask.Qty, ask.Value, r, ask.Inside);
            PriceLine home = fx.HomeOf(line);
            Dictionary<string, string> amt = new Dictionary<string, string>();
            amt["itaxrate"] = rate.ToString("0.####", CultureInfo.InvariantCulture);
            amt["btaxcost"] = "0";
            amt["ioritaxcost"] = ask.Qty == 0m ? "" : fx.PriceText(line.TaxPrice);
            amt["ioricost"] = ask.Qty == 0m ? "" : fx.PriceText(line.Unit);
            amt["iunitcost"] = ask.Qty == 0m ? "" : fx.PriceText(fx.ToHome(line.TaxPrice));
            amt["iorimoney"] = StockUnits.Money(line.Net);
            amt["ioritaxprice"] = StockUnits.Money(line.Tax);
            amt["iorisum"] = StockUnits.Money(line.Sum);
            amt["iprice"] = StockUnits.Money(home.Net);
            amt["itaxprice"] = StockUnits.Money(home.Tax);
            amt["isum"] = StockUnits.Money(home.Sum);
            return amt;
        }

        // 运费发票一行的算价口径。Mode：tax 含税单价、net 无税单价、sum 价税合计、money 无税金额，空串表示请求没给价格。
        internal sealed class FeeAsk
        {
            public decimal Qty;
            public string Mode = "";
            public decimal Value;
            public decimal Rate;
            public bool Inside;

            // sign：红字 −1。单价总是正数，金额随符号。
            internal static FeeAsk Of(Dictionary<string, object> raw, decimal qty, int sign)
            {
                FeeAsk ask = new FeeAsk();
                ask.Qty = qty;
                if (PuPriceOverride.Given(raw, SumKey))
                {
                    ask.Mode = "sum";
                    ask.Value = sign * Num(PuInvReq.Text(raw, SumKey));
                }
                else if (PuPriceOverride.HasPrice(raw, false))
                {
                    bool tax = PuPriceOverride.Given(raw, "ioritaxcost");
                    ask.Mode = tax ? "tax" : "net";
                    ask.Value = Num(PuInvReq.Text(raw, tax ? "ioritaxcost" : "ioricost"));
                }
                return ask;
            }
        }
    }
}
