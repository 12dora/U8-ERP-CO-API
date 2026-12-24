using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 采购类单据的原币与本位币折算、金额和单价取整，以及各类写入对折算方式的判断，都只在这里。一个实例对应一种币种和一个汇率。
    // 只支持 本位币 = 原币 × 汇率。折算方式 foreigncurrency.bcal（U8 标题「折算方式」）为 0 的外币（本位币 = 原币 ÷ 汇率）
    // 由 RequireMultiply 拒绝。本位币自己的行 bcal 可以是 0，不能用来判断：本位币、空币种、档案里没有的币种、bcal 为空都按乘。
    // foreigncurrency.idec 是汇率的小数位，不是金额的。金额固定 2 位，单价取账套选项（AccDefaults.PriceDigits），都是四舍五入远离 0。
    internal sealed class CurrencyCalc
    {
        internal const int MoneyDigits = 2;
        const string ModeSql = "select top 1 convert(varchar(5), isnull(iotherused,0)) as home, convert(varchar(5), bcal) as bcal"
            + " from foreigncurrency where cexch_name=?";

        public readonly decimal Rate;
        public readonly int PriceDigits;

        internal CurrencyCalc(decimal rate, int priceDigits)
        {
            RequireRate(rate);
            Rate = rate;
            PriceDigits = priceDigits;
        }

        // 汇率不大于 0 时 400；币种按除法折算时 409。
        public static CurrencyCalc Of(object conn, string currency, decimal rate)
        {
            RequireRate(rate);
            RequireMultiply(conn, currency);
            return new CurrencyCalc(rate, AccDefaults.PriceDigits(conn));
        }

        // 外币按除法折算时 409。写入前读取或校验单据币种的地方各调一次。
        public static void RequireMultiply(object conn, string currency)
        {
            string name = (currency ?? "").Trim();
            if (name.Length > 0)
            {
                CheckMode(name, Rows.One(conn, ModeSql, new object[] { name }));
            }
        }

        // row 是币种档案的行（home、bcal），档案里没有为 null。
        internal static void CheckMode(string name, Dictionary<string, object> row)
        {
            if (row != null && CoRows.Col(row, "home") != "-1" && CoRows.Col(row, "bcal") == "0")
            {
                throw new BridgeException(409, "state_mismatch", "币种 " + name + " 按除法折算，接口不支持");
            }
        }

        static void RequireRate(decimal rate)
        {
            if (rate <= 0m)
            {
                throw new BridgeException(400, "bad_request", "汇率必须大于 0");
            }
        }

        // 折成本位币，不取整。
        public decimal ToHome(decimal foreign)
        {
            return foreign * Rate;
        }

        // 折成原币，不取整。
        public decimal ToForeign(decimal home)
        {
            return home / Rate;
        }

        public decimal HomeMoney(decimal foreign)
        {
            return Money(ToHome(foreign));
        }

        public decimal HomePrice(decimal foreign)
        {
            return Price(ToHome(foreign));
        }

        public static decimal Money(decimal value)
        {
            return Math.Round(value, MoneyDigits, MidpointRounding.AwayFromZero);
        }

        public decimal Price(decimal value)
        {
            return Math.Round(value, PriceDigits, MidpointRounding.AwayFromZero);
        }

        // 采购类单据一行的单价、金额公式，新增、生单、修改共用。price 是口径单价：byTax 时为含税单价，否则为无税单价；r 是税率（0.13）。
        // 口径单价先取到账套单价位数再乘数量，写入的单价与金额才一致。按 6 位的账套，来源单价第 6 位以后的部分仍参与算金额。
        public PriceLine FromPrice(decimal qty, decimal price, bool byTax, decimal r)
        {
            decimal driving = PriceDigits == AccDefaults.DefaultPriceDigits ? price : Price(price);
            PriceLine line = new PriceLine();
            if (byTax)
            {
                line.TaxPrice = driving;
                line.Sum = Money(qty * driving);
                line.Net = Money(line.Sum / (1m + r));
                line.Unit = Price(driving / (1m + r));
            }
            else
            {
                line.Unit = driving;
                line.Net = Money(qty * driving);
                line.Sum = line.Net + Money(line.Net * r);
                line.TaxPrice = Price(driving * (1m + r));
            }
            return line;
        }

        public string PriceText(decimal value)
        {
            return Price(value).ToString("0.##########", CultureInfo.InvariantCulture);
        }
    }

    // CurrencyCalc.FromPrice 的结果（原币）：无税单价、含税单价、无税金额、价税合计；税额 = 价税合计 − 无税金额。
    internal sealed class PriceLine
    {
        public decimal Unit;
        public decimal TaxPrice;
        public decimal Net;
        public decimal Sum;

        public decimal Tax
        {
            get { return Sum - Net; }
        }
    }
}
