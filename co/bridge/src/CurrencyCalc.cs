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

        // 调用方给的币种名须在币种档案里：部分组件保存时不核对（请购单，实测）。
        public static void RequireKnown(object conn, string currency, string field)
        {
            if (Rows.One(conn, ModeSql, new object[] { (currency ?? "").Trim() }) == null)
            {
                throw BridgeException.BadField(field, "币种不存在：" + currency);
            }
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

        // 一行的本币单价与金额：单价、无税金额、价税合计各自折算；税额取价税合计与无税金额之差（PriceLine.Tax），三列相加一致。
        public PriceLine HomeOf(PriceLine line)
        {
            PriceLine home = new PriceLine();
            home.Unit = HomePrice(line.Unit);
            home.TaxPrice = HomePrice(line.TaxPrice);
            home.Net = HomeMoney(line.Net);
            home.Sum = HomeMoney(line.Sum);
            return home;
        }

        public static decimal Money(decimal value)
        {
            return Math.Round(value, MoneyDigits, MidpointRounding.AwayFromZero);
        }

        public decimal Price(decimal value)
        {
            return Math.Round(value, PriceDigits, MidpointRounding.AwayFromZero);
        }

        // 口径单价先取到账套单价位数再乘数量，写入的单价与金额才一致。按 6 位的账套，来源单价第 6 位以后的部分仍参与算金额。
        decimal Driving(decimal price)
        {
            return PriceDigits == AccDefaults.DefaultPriceDigits ? price : Price(price);
        }

        // 采购类单据一行的单价、金额公式，新增、生单、修改共用。price 是口径单价：byTax 时为含税单价，否则为无税单价；r 是税率（0.13）。
        public PriceLine FromPrice(decimal qty, decimal price, bool byTax, decimal r)
        {
            decimal driving = Driving(price);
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

        // 以下四个用于运费发票：r 是税率，inside 为应税内含（税额 = 价税合计 × 税率）。没给的单价由金额除数量得出，数量为 0 时为 0。
        // 与采购组件 BodyCheck 的结果一致（实测）。
        public PriceLine FromSum(decimal qty, decimal sum, decimal r, bool inside)
        {
            PriceLine line = new PriceLine();
            line.Sum = Money(sum);
            line.Net = inside ? line.Sum - Money(line.Sum * r) : Money(line.Sum / (1m + r));
            return Derive(line, qty);
        }

        public PriceLine FromNet(decimal qty, decimal net, decimal r, bool inside)
        {
            PriceLine line = new PriceLine();
            line.Net = Money(net);
            line.Sum = inside ? Money(line.Net / (1m - r)) : line.Net + Money(line.Net * r);
            return Derive(line, qty);
        }

        public PriceLine FromTaxPrice(decimal qty, decimal price, decimal r, bool inside)
        {
            decimal driving = Driving(price);
            PriceLine line = FromSum(qty, qty * driving, r, inside);
            line.TaxPrice = driving;
            return line;
        }

        public PriceLine FromNetPrice(decimal qty, decimal price, decimal r, bool inside)
        {
            decimal driving = Driving(price);
            PriceLine line = FromNet(qty, qty * driving, r, inside);
            line.Unit = driving;
            return line;
        }

        PriceLine Derive(PriceLine line, decimal qty)
        {
            line.TaxPrice = qty == 0m ? 0m : Price(line.Sum / qty);
            line.Unit = qty == 0m ? 0m : Price(line.Net / qty);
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
