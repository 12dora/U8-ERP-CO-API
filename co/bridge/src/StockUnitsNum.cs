using System;
using System.Globalization;

namespace U8Co
{
    // 数量、金额、税率的解析、取整和比较。
    internal static partial class StockUnits
    {
        public static decimal Round2(decimal value)
        {
            return Math.Round(value, 2, MidpointRounding.AwayFromZero);
        }

        public static decimal Round6(decimal value)
        {
            return Math.Round(value, 6, MidpointRounding.AwayFromZero);
        }

        // 数量比较的唯一口径：差额按 6 位小数取整，差 0.000001 也算不同，只吸收 6 位以后的尾差。
        public static bool QtyOver(decimal a, decimal b)
        {
            return Round6(a - b) > 0m;
        }

        public static bool QtySame(decimal a, decimal b)
        {
            return Round6(a - b) == 0m;
        }

        // 请求数量按写进 DOM 的 6 位小数取整。只在解析请求时调一次，之后的比较、累计、算价和写入都用取整后的数；不超过 6 位的原样返回。
        // 超过 6 位就拒绝的类型用 RequireSix。
        public static decimal AskQty(decimal qty)
        {
            decimal fit = Round6(qty);
            return fit == qty ? qty : fit;
        }

        public static bool AskQty(string text, out decimal qty)
        {
            bool ok = Dec(text, out qty);
            qty = AskQty(qty);
            return ok;
        }

        // 税率按写进 DOM 的 4 位小数取整，算价用同一个数；不超过 4 位的原样返回。
        public static decimal TaxRate(decimal rate)
        {
            decimal fit = Math.Round(rate, 4, MidpointRounding.AwayFromZero);
            return fit == rate ? rate : fit;
        }

        // 请求数量的小数位：写入 DOM 按 6 位小数格式化，多出的位数在入口拒绝，免得金额、累计数按另一个数算。
        public static void RequireSix(decimal qty, string field, string label)
        {
            if (decimal.Round(qty, 6) != qty)
            {
                throw BridgeException.BadField(field, label + " 最多 6 位小数");
            }
        }

        public static string Money(decimal value)
        {
            return Round2(value).ToString("0.00", CultureInfo.InvariantCulture);
        }

        public static string Price(decimal value)
        {
            return Round6(value).ToString("0.######", CultureInfo.InvariantCulture);
        }

        public static bool Dec(string text, out decimal value)
        {
            value = 0m;
            if (text == null || text.Trim().Length == 0)
            {
                return false;
            }
            return decimal.TryParse(text.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out value);
        }
    }
}
