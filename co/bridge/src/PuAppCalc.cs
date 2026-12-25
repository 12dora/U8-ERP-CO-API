using System;
using System.Collections.Generic;

namespace U8Co
{
    // 请购单表体的单位、币种与金额。CO 的 VoucherSave2 不算价，由桥填（折算与取整见 CurrencyCalc）。
    // 币种和汇率按行，没给时是本位币（WorkContext.HomeCurrency，一个请求只查一次）、汇率 1。
    internal static class PuAppCalc
    {
        // 金额列的含义取自 voucheritems_lang（卡片 27）：ioricost 原币单价、ioritaxcost 原币含税单价、iorimoney 原币金额、
        // ioritaxprice 原币税额、iorisum 原币价税合计、funitprice / ftaxprice 本币单价 / 含税单价、imoney 本币金额、
        // itaxprice 本币税额、fmoney 本币价税合计。保存后 U8 界面显示是否一致，未经实测。
        // 顺序：单价、含税单价、金额、税额、价税合计；每项是原币列、本币列。
        static readonly string[][] Money = new string[][]
        {
            new string[] { "ioricost", "funitprice" },
            new string[] { "ioritaxcost", "ftaxprice" },
            new string[] { "iorimoney", "imoney" },
            new string[] { "ioritaxprice", "itaxprice" },
            new string[] { "iorisum", "fmoney" }
        };
        static readonly string[] Keep = new string[]
        {
            "cinvcode", "fquantity", "ioricost", "ioritaxcost", "ipertaxrate", "btaxcost", "cunitid", "iinvexchrate", "fnum",
            "cexch_name", "iexchrate"
        };

        // 行上现有的计算用字段（修改时打底）；新增行 row 为 null。
        public static Dictionary<string, string> FromRow(object row)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (row == null)
            {
                return map;
            }
            for (int i = 0; i < Keep.Length; i++)
            {
                string text = DomRows.Get(row, Keep[i]).Trim();
                if (text.Length > 0)
                {
                    map[Keep[i]] = text;
                }
            }
            return map;
        }

        // 新增行、换存货或改数量时重填单位；caller 是调用方这次送的字段。返回要写回行上的单位字段（空值表示清掉）。
        public static Dictionary<string, string> Units(object conn, Dictionary<string, string> calc, Dictionary<string, string> caller, bool adding)
        {
            Dictionary<string, string> put = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bool invChanged = caller.ContainsKey("cinvcode") && !Same(caller["cinvcode"], PuAppFields.Get(calc, "cinvcode"));
            if (!adding && !invChanged && !caller.ContainsKey("fquantity"))
            {
                return put;
            }
            Dictionary<string, string> po = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            po["cinvcode"] = caller.ContainsKey("cinvcode") ? caller["cinvcode"] : PuAppFields.Get(calc, "cinvcode");
            po["iquantity"] = caller.ContainsKey("fquantity") ? caller["fquantity"] : PuAppFields.Get(calc, "fquantity");
            if (!adding && !invChanged && PuAppFields.Has(calc, "cunitid"))
            {
                po["cunitid"] = calc["cunitid"];
            }
            PuFields.ApplyUnit(conn, po, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
            put["cunitid"] = PuAppFields.Get(po, "cunitid");
            put["iinvexchrate"] = PuAppFields.Get(po, "iinvexchrate");
            put["fnum"] = PuAppFields.Get(po, "inum");
            return put;
        }

        // 有单价时算金额。calc 已叠上调用方字段。没有单价返回空表（不写金额）。
        public static Dictionary<string, string> Prices(WorkContext ctx, Dictionary<string, string> calc, Dictionary<string, string> caller, bool adding)
        {
            Dictionary<string, string> put = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!adding && !Touched(caller))
            {
                return put;
            }
            bool tax = TaxMode(calc, caller);
            string priceText = PuAppFields.Get(calc, tax ? "ioritaxcost" : "ioricost");
            if (priceText.Trim().Length == 0)
            {
                return put;
            }
            decimal qty = PuCalc.Need(PuAppFields.Get(calc, "fquantity"), "数量不正确");
            decimal rate = RateOf(ctx, calc);
            decimal price = PuCalc.Need(priceText, "单价不正确");
            string exch = PuAppFields.Get(calc, "iexchrate");
            CurrencyCalc fx = new CurrencyCalc(exch.Length == 0 ? 1m : PuCalc.Need(exch, "汇率不正确"), ctx.PriceDigits);
            put = Amounts(fx, qty, price, tax, rate / 100m);
            put["ipertaxrate"] = PuCalc.Text(rate);
            put["btaxcost"] = tax ? "1" : "0";
            return put;
        }

        // 原币单价、金额按 CurrencyCalc.FromPrice，本币列按行汇率折算（CurrencyCalc.HomeOf）。
        internal static Dictionary<string, string> Amounts(CurrencyCalc fx, decimal qty, decimal price, bool tax, decimal r)
        {
            try
            {
                PriceLine line = fx.FromPrice(qty, fx.Price(price), tax, r);
                decimal[] own = Columns(line);
                decimal[] local = Columns(fx.HomeOf(line));
                Dictionary<string, string> put = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < Money.Length; i++)
                {
                    put[Money[i][0]] = PuCalc.Text(own[i]);
                    put[Money[i][1]] = PuCalc.Text(local[i]);
                }
                return put;
            }
            catch (OverflowException)
            {
                throw new BridgeException(400, "bad_request", "数量或单价超出范围");
            }
        }

        // 一行金额按 Money 的顺序。
        static decimal[] Columns(PriceLine line)
        {
            return new decimal[] { line.Unit, line.TaxPrice, line.Net, line.Tax, line.Sum };
        }

        // 新增行、改量价或改币种时行上的币种和汇率（卡片 27 必输）。row 是行上现值（新增行为空表），caller 是调用方字段。
        // 币种取调用方、行上、本位币；汇率取调用方，没给时币种没变就沿用行上的，本位币为 1。按除法折算的外币 409。
        public static Dictionary<string, string> Currency(WorkContext ctx, Dictionary<string, string> row,
            Dictionary<string, string> caller, bool adding)
        {
            Dictionary<string, string> put = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (adding || Touched(caller))
            {
                put = Rate(ctx.HomeCurrency, row, caller);
                if (caller.ContainsKey("cexch_name"))
                {
                    CurrencyCalc.RequireKnown(ctx.Conn, put["cexch_name"], "lines.cexch_name");
                }
                CurrencyCalc.RequireMultiply(ctx.Conn, put["cexch_name"]);
            }
            return put;
        }

        internal static Dictionary<string, string> Rate(string home, Dictionary<string, string> row, Dictionary<string, string> caller)
        {
            string was = PuAppFields.Has(row, "cexch_name") ? row["cexch_name"].Trim() : home;
            string name = caller.ContainsKey("cexch_name") ? caller["cexch_name"].Trim() : was;
            if (Same(name, home))
            {
                name = home;
            }
            string text = RateText(row, caller, Same(name, was), name == home);
            decimal rate = PuCalc.Need(text, "汇率不正确");
            bool given = caller.ContainsKey("cexch_name") || caller.ContainsKey("iexchrate");
            if (given && name == home && rate != 1m)
            {
                throw BridgeException.BadField("lines.iexchrate", "本位币的汇率只能是 1");
            }
            Dictionary<string, string> put = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            put["cexch_name"] = name;
            put["iexchrate"] = PuCalc.Text(rate);
            return put;
        }

        // 汇率取调用方；没给时币种没变沿用行上的，本位币为 1。
        static string RateText(Dictionary<string, string> row, Dictionary<string, string> caller, bool kept, bool home)
        {
            string text = PuAppFields.Get(caller, "iexchrate");
            if (text.Length == 0 && kept)
            {
                text = PuAppFields.Get(row, "iexchrate");
            }
            if (text.Length > 0)
            {
                return text;
            }
            if (!home)
            {
                throw BridgeException.BadField("lines.iexchrate", "外币行必须填写汇率");
            }
            return "1";
        }

        internal static bool Touched(Dictionary<string, string> caller)
        {
            return caller.ContainsKey("fquantity") || caller.ContainsKey("ioricost")
                || caller.ContainsKey("ioritaxcost") || caller.ContainsKey("ipertaxrate")
                || caller.ContainsKey("cexch_name") || caller.ContainsKey("iexchrate");
        }

        static bool TaxMode(Dictionary<string, string> calc, Dictionary<string, string> caller)
        {
            if (caller.ContainsKey("ioritaxcost"))
            {
                return true;
            }
            if (caller.ContainsKey("ioricost"))
            {
                return false;
            }
            return PuCalc.Tax(PuAppFields.Get(calc, "btaxcost"));
        }

        static decimal RateOf(WorkContext ctx, Dictionary<string, string> calc)
        {
            decimal rate;
            if (PuCalc.TryDec(PuAppFields.Get(calc, "ipertaxrate"), out rate))
            {
                return rate;
            }
            return PuCalc.Need(DefaultRate(ctx, PuAppFields.Get(calc, "cinvcode")), "税率不正确");
        }

        // 行上没给税率时：存货档案的税率，没有时取账套采购缺省税率。供应商存货调价单也用它。
        internal static string DefaultRate(WorkContext ctx, string inventory)
        {
            decimal rate;
            string inv = (inventory ?? "").Trim();
            if (inv.Length > 0 && PuCalc.TryDec(Rows.Scalar(ctx.Conn, PuCalc.InvTaxSql, new object[] { inv }), out rate) && rate >= 0m && rate < 1000m)
            {
                return PuCalc.Text(rate);
            }
            return ctx.PurchaseTaxRate;
        }

        static bool Same(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
