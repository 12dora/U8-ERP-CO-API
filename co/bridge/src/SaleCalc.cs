using System;
using System.Collections.Generic;

namespace U8Co
{
    // 销售 BodyCheck 只能对单行表体调用。多行时 U8 读第 R 行、写第 0 行。
    // 不用 CallRef：按引用传 DOM 会把文档换成无效对象。
    internal static class SaleCalc
    {
        public static void ForCreate(object co, object headDom, object bodyDom, object[] lines)
        {
            if (lines == null)
            {
                return;
            }
            int count = DomRows.RowsOf(bodyDom).Count;
            if (count != lines.Length)
            {
                throw new BridgeException(500, "internal", "模板行数不符");
            }
            for (int i = 0; i < lines.Length; i++)
            {
                Dictionary<string, object> map = lines[i] as Dictionary<string, object>;
                object row = At(bodyDom, i);
                Recalc(co, headDom, bodyDom, row, Flags(Has(map, "itaxunitprice"), Has(map, "iunitprice"), Has(map, "itaxrate")));
            }
        }

        public static SalePrices Flags(bool taxPrice, bool unitPrice, bool taxRate)
        {
            SalePrices flags = new SalePrices();
            flags.TaxPrice = taxPrice;
            flags.UnitPrice = unitPrice;
            flags.TaxRate = taxRate;
            return flags;
        }

        // 顺序：数量键，定价键，若改了税率再 itaxrate 并再算一次价格。
        public static void Recalc(object co, object headDom, object bodyDom, object row, SalePrices flags)
        {
            Anchored(co, headDom, bodyDom, row, flags, "iquantity");
        }

        // 件数是数量键：BodyCheck(inum) 回写 iquantity，再按定价键算金额。
        public static void RecalcNum(object co, object headDom, object bodyDom, object row, SalePrices flags)
        {
            Anchored(co, headDom, bodyDom, row, flags, "inum");
        }

        // 表头汇率或币种变了：按行上已有的数量和价格重算，含未改动的行。
        public static void RecalcExisting(object co, object headDom, object bodyDom, object row)
        {
            Anchored(co, headDom, bodyDom, row, new SalePrices(), "iquantity");
        }

        // 改单 / 参照生单带价格、税率、折扣字段时走这里（唯一属主）：
        // 顺序：数量（若变）→ 报价 iquotedprice → 唯一定价驱动键（itaxunitprice / iunitprice / isum / kl / kl2 / idiscount）
        // → 税率 itaxrate（若改，按驱动键或原单价键重新锚定）。每次 BodyCheck 前保留调用方请求值，避免被前一步冲掉。
        public static void RecalcFields(object co, object headDom, object bodyDom, object row, SalePrices flags, bool qtyMoved)
        {
            if (!qtyMoved)
            {
                ApplyPrices(co, headDom, bodyDom, row, flags);
                return;
            }
            string driver = flags.Driver();
            if (driver.Length == 0 && !flags.QuotedPrice)
            {
                Anchored(co, headDom, bodyDom, row, flags, "iquantity");
                return;
            }
            string qVal = SaveField(row, "iquotedprice", flags.QuotedPrice);
            string dVal = SaveField(row, driver, true);
            string tVal = SaveField(row, "itaxrate", flags.TaxRate);
            Check(co, headDom, bodyDom, row, "iquantity", true);
            RestoreField(bodyDom, row, "iquotedprice", qVal);
            RestoreField(bodyDom, row, driver, dVal);
            RestoreField(bodyDom, row, "itaxrate", tVal);
            ApplyPrices(co, headDom, bodyDom, row, flags);
        }

        public static void ApplyPrices(object co, object headDom, object bodyDom, object row, SalePrices flags)
        {
            string driver = flags.Driver();
            string dVal = SaveField(row, driver, true);
            string tVal = SaveField(row, "itaxrate", flags.TaxRate);
            if (flags.QuotedPrice)
            {
                Check(co, headDom, bodyDom, row, "iquotedprice", true);
                RestoreField(bodyDom, row, driver, dVal);
            }
            if (driver.Length > 0)
            {
                Check(co, headDom, bodyDom, row, driver, true);
            }
            if (!flags.TaxRate)
            {
                return;
            }
            RestoreField(bodyDom, row, "itaxrate", tVal);
            Check(co, headDom, bodyDom, row, "itaxrate", true);
            ReanchorAfterTax(co, headDom, bodyDom, row, driver, dVal);
        }

        static string SaveField(object row, string key, bool want)
        {
            return want && key.Length > 0 ? DomRows.Get(row, key) : "";
        }

        static void RestoreField(object bodyDom, object row, string key, string val)
        {
            if (key.Length > 0 && val.Length > 0)
            {
                DomRows.Set(bodyDom, row, key, val);
            }
        }

        static void ReanchorAfterTax(object co, object headDom, object bodyDom, object row, string driver, string saved)
        {
            if (driver.Length > 0)
            {
                if (saved.Length > 0)
                {
                    DomRows.Set(bodyDom, row, driver, saved);
                }
                Check(co, headDom, bodyDom, row, driver, true);
                return;
            }
            string price = PriceKey(row);
            if (price.Length > 0)
            {
                Check(co, headDom, bodyDom, row, price, true);
            }
        }

        // 数量键的 BodyCheck 会用无税单价把含税单价重算一遍（实测：改价被冲掉，只改数量时含税单价逐次漂移）。
        // 先记下这次定价的键和值（调用方给的价格，否则行上原有的价格），数量算完放回去，再按它算金额。
        static void Anchored(object co, object headDom, object bodyDom, object row, SalePrices flags, string qtyKey)
        {
            string key = Anchor(row, flags);
            string value = key.Length > 0 ? DomRows.Get(row, key) : "";
            Check(co, headDom, bodyDom, row, qtyKey, true);
            if (value.Length > 0)
            {
                DomRows.Set(bodyDom, row, key, value);
            }
            Prices(co, headDom, bodyDom, row, flags, true);
        }

        static string Anchor(object row, SalePrices flags)
        {
            if (flags.TaxPrice)
            {
                return "itaxunitprice";
            }
            if (flags.UnitPrice)
            {
                return "iunitprice";
            }
            return PriceKey(row);
        }

        static void Prices(object co, object headDom, object bodyDom, object row, SalePrices flags, bool force)
        {
            string price = "";
            if (flags.TaxPrice)
            {
                price = "itaxunitprice";
            }
            else if (flags.UnitPrice)
            {
                price = "iunitprice";
            }
            else if (force)
            {
                price = PriceKey(row);
            }
            if (price.Length > 0)
            {
                Check(co, headDom, bodyDom, row, price, true);
            }
            if (!flags.TaxRate)
            {
                return;
            }
            Check(co, headDom, bodyDom, row, "itaxrate", true);
            if (price.Length == 0)
            {
                price = PriceKey(row);
            }
            if (price.Length > 0)
            {
                Check(co, headDom, bodyDom, row, price, true);
            }
        }

        // 按比例缩放过的行（退货单生单、生单单据改数量）：先数量，再单价键（有含税单价用它，否则无税单价）。
        // U8 拒绝只记审计，保留按比例算出的金额。
        public static void RecalcScaled(WorkContext ctx, object co, object[] doms, object row)
        {
            string msg = Check(co, doms[0], doms[1], row, "iquantity", false);
            if (msg.Length > 0)
            {
                CoRows.Note(ctx.Item, "BodyCheck iquantity " + msg);
            }
            string price = DomRows.Get(row, "itaxunitprice").Trim().Length > 0 ? "itaxunitprice" : "iunitprice";
            if (DomRows.Get(row, price).Trim().Length == 0)
            {
                return;
            }
            msg = Check(co, doms[0], doms[1], row, price, false);
            if (msg.Length > 0)
            {
                CoRows.Note(ctx.Item, "BodyCheck " + price + " " + msg);
            }
        }

        // strict 为假时，U8 返回非空则保留调用前的行，不抛错。不释放调用方持有的 row。
        public static string Check(object co, object headDom, object bodyDom, object row, string key, bool strict)
        {
            string current = DomRows.Get(row, key);
            object tmp = DomRows.SingleRowCopy(bodyDom, row);
            try
            {
                List<object> tmpRows = DomRows.RowsOf(tmp);
                if (tmpRows.Count < 1)
                {
                    throw new BridgeException(500, "internal", "重算后没有明细");
                }
                if (current.Length > 0)
                {
                    DomRows.Set(tmp, tmpRows[0], key, current);
                }
                object ret = ComUtil.Call(co, "BodyCheck", new object[] { key, tmp, headDom, 1 });
                string msg = ret == null ? "" : Convert.ToString(ret);
                if (msg.Length > 0)
                {
                    if (strict)
                    {
                        throw new BridgeException(409, "u8_rejected", msg);
                    }
                    return msg;
                }
                tmpRows = DomRows.RowsOf(tmp);
                if (tmpRows.Count > 0)
                {
                    DomRows.CopyAttrs(tmpRows[0], row);
                    return "";
                }
                // 按价格键调用时 U8 不改行，而是把 DOM 换成 <body><R K="imoney" V="486.73"/>…</body>。
                if (ApplyPairs(tmp, bodyDom, row) == 0)
                {
                    throw new BridgeException(500, "internal", "重算后没有明细");
                }
                return "";
            }
            finally
            {
                ComUtil.Final(tmp);
            }
        }

        static int ApplyPairs(object result, object bodyDom, object row)
        {
            List<string> schema = DomRows.Schema(bodyDom);
            object list = ComUtil.Call(result, "selectNodes", new object[] { "//R[@K]" });
            int applied = 0;
            try
            {
                int n = Convert.ToInt32(ComUtil.Get(list, "length"));
                for (int i = 0; i < n; i++)
                {
                    object node = ComUtil.Call(list, "item", new object[] { i });
                    try
                    {
                        string key = Values.Text(ComUtil.Call(node, "getAttribute", new object[] { "K" })).Trim();
                        string name = Known(schema, key);
                        if (name.Length == 0)
                        {
                            continue;
                        }
                        DomRows.Set(bodyDom, row, name, Values.Text(ComUtil.Call(node, "getAttribute", new object[] { "V" })));
                        applied++;
                    }
                    finally
                    {
                        ComUtil.ReleaseOne(node);
                    }
                }
                return applied;
            }
            finally
            {
                ComUtil.ReleaseOne(list);
            }
        }

        static string Known(List<string> schema, string key)
        {
            if (key.Length == 0)
            {
                return "";
            }
            for (int i = 0; i < schema.Count; i++)
            {
                if (string.Equals(schema[i], key, StringComparison.OrdinalIgnoreCase))
                {
                    return schema[i];
                }
            }
            return "";
        }

        static string PriceKey(object row)
        {
            if (DomRows.Get(row, "itaxunitprice").Length > 0)
            {
                return "itaxunitprice";
            }
            if (DomRows.Get(row, "iunitprice").Length > 0)
            {
                return "iunitprice";
            }
            return "";
        }

        static object At(object bodyDom, int index)
        {
            List<object> rows = DomRows.RowsOf(bodyDom);
            if (index < 0 || index >= rows.Count)
            {
                throw new BridgeException(500, "internal", "模板行数不符");
            }
            return rows[index];
        }

        static bool Has(Dictionary<string, object> map, string name)
        {
            if (map == null || name == null)
            {
                return false;
            }
            foreach (KeyValuePair<string, object> pair in map)
            {
                if (!string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                return pair.Value != null && !(pair.Value is DBNull);
            }
            return false;
        }
    }

    internal sealed class SalePrices
    {
        internal bool TaxPrice;
        internal bool UnitPrice;
        internal bool Sum;
        internal bool Kl;
        internal bool Kl2;
        internal bool Discount;
        internal bool QuotedPrice;
        internal bool TaxRate;

        internal string Driver()
        {
            if (TaxPrice)
            {
                return "itaxunitprice";
            }
            if (UnitPrice)
            {
                return "iunitprice";
            }
            if (Sum)
            {
                return "isum";
            }
            if (Kl)
            {
                return "kl";
            }
            if (Kl2)
            {
                return "kl2";
            }
            return Discount ? "idiscount" : "";
        }
    }
}
