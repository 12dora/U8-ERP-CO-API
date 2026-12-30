using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售生单单据修改 / 变更（发货单、退货单、销售发票）与发货单参照生单的价格 / 税率 / 折扣校验、
    // 经 SaleCalc 唯一属主重算，以及写后原币 / 本币 / 定价键核对（含新增行）。
    internal static partial class SaleEditMore
    {
        internal const string PriceCsv = "itaxunitprice,iunitprice,isum,itaxrate,kl,kl2,idiscount,iquotedprice";
        static readonly string[] PriceDrivers = new string[] {
            "itaxunitprice", "iunitprice", "isum", "kl", "kl2", "idiscount"
        };
        const decimal MaxPrice = 1000000000000m;
        const string MoneyCols = "convert(varchar(40), isnull(iMoney,0)) as m, "
            + "convert(varchar(40), isnull(iTax,0)) as t, convert(varchar(40), isnull(iSum,0)) as s, "
            + "convert(varchar(40), isnull(iNatMoney,0)) as nm, convert(varchar(40), isnull(iNatTax,0)) as nt, "
            + "convert(varchar(40), isnull(iNatSum,0)) as ns, convert(varchar(40), isnull(iTaxUnitPrice,0)) as itaxunitprice, "
            + "convert(varchar(40), isnull(iUnitPrice,0)) as iunitprice, convert(varchar(40), isnull(kl,0)) as kl, "
            + "convert(varchar(40), isnull(kl2,0)) as kl2, convert(varchar(40), isnull(iDiscount,0)) as idiscount, "
            + "convert(varchar(40), isnull(iQuotedPrice,0)) as iquotedprice, convert(varchar(40), isnull(iTaxRate,0)) as itaxrate";
        const string DispMoneySql = "select iDLsID as id, " + MoneyCols + " from DispatchLists where DLID=?";
        const string InvMoneySql = "select AutoID as id, " + MoneyCols + " from SaleBillVouchs where SBVID=?";

        internal static bool IsPriceKey(string lower)
        {
            return lower != null && ("," + PriceCsv + ",").IndexOf("," + lower + ",", StringComparison.Ordinal) >= 0;
        }

        // 校验表头 itaxrate（0–100，不能为 null）和每行价格 / 税率 / 折扣字段的取值范围与单驱动键互斥。
        static void CheckPrices(SaleEditPlan plan)
        {
            string htax;
            if (plan.Head != null && plan.Head.TryGetValue("itaxrate", out htax))
            {
                CheckRate(htax, "head.itaxrate");
            }
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                SaleEditRow row = plan.Rows[i];
                if (row.Deleted || row.Fields == null)
                {
                    continue;
                }
                try
                {
                    ValidateLinePrices(plan.RowNeg(row), row.Fields);
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", row.At);
                }
            }
        }

        // 每行最多一个定价驱动键（itaxunitprice / iunitprice / isum / kl / kl2 / idiscount），另可配 iquotedprice、itaxrate。
        internal static void ValidateLinePrices(bool neg, Dictionary<string, string> fields)
        {
            if (fields == null)
            {
                return;
            }
            CheckSingleDriver(fields);
            foreach (KeyValuePair<string, string> pair in fields)
            {
                if (IsPriceKey(pair.Key))
                {
                    CheckOnePrice(neg, pair.Key, pair.Value);
                }
            }
        }

        static void CheckSingleDriver(Dictionary<string, string> fields)
        {
            string first = "";
            for (int i = 0; i < PriceDrivers.Length; i++)
            {
                if (!fields.ContainsKey(PriceDrivers[i]))
                {
                    continue;
                }
                if (first.Length > 0)
                {
                    throw BridgeException.BadField(FieldPath.Join("lines", PriceDrivers[i]),
                        first + " 与 " + PriceDrivers[i] + " 不能同时修改，每行只能指定一个定价字段");
                }
                first = PriceDrivers[i];
            }
        }

        static void CheckOnePrice(bool neg, string key, string text)
        {
            string path = FieldPath.Join("lines", key);
            if (key == "itaxrate" || key == "kl" || key == "kl2")
            {
                CheckRate(text, path);
                return;
            }
            decimal v;
            if (!StockUnits.Dec(text, out v) || Math.Abs(v) > MaxPrice)
            {
                throw BridgeException.BadField(path, key + " 必须是有效数值");
            }
            if (key == "isum")
            {
                CheckSignedMoney(neg, v, path, true);
                return;
            }
            if (key == "idiscount")
            {
                CheckSignedMoney(neg, v, path, false);
                return;
            }
            if (v < 0m)
            {
                throw BridgeException.BadField(path, key + " 不能小于 0");
            }
        }

        static void CheckSignedMoney(bool neg, decimal v, string path, bool nonZero)
        {
            if (Math.Round(v, 2) != v)
            {
                throw BridgeException.BadField(path, "金额最多 2 位小数");
            }
            if (nonZero && (neg ? v >= 0m : v <= 0m))
            {
                throw BridgeException.BadField(path, neg ? "红字行 isum 必须小于 0" : "isum 必须大于 0");
            }
            if (!nonZero && (neg ? v > 0m : v < 0m))
            {
                throw BridgeException.BadField(path, neg ? "红字行折扣额不能大于 0" : "折扣额不能小于 0");
            }
        }

        static void CheckRate(string text, string path)
        {
            decimal v;
            if (!StockUnits.Dec(text, out v) || v < 0m || v > 100m)
            {
                throw BridgeException.BadField(path, "比率必须在 0 到 100 之间");
            }
        }

        internal static bool HasAnyPrice(Dictionary<string, string> fields)
        {
            if (fields == null)
            {
                return false;
            }
            foreach (string key in fields.Keys)
            {
                if (IsPriceKey(key))
                {
                    return true;
                }
            }
            return false;
        }

        static SalePrices BuildPrices(Dictionary<string, string> fields)
        {
            SalePrices flags = new SalePrices();
            if (fields == null)
            {
                return flags;
            }
            flags.TaxPrice = fields.ContainsKey("itaxunitprice");
            flags.UnitPrice = fields.ContainsKey("iunitprice");
            flags.Sum = fields.ContainsKey("isum");
            flags.Kl = fields.ContainsKey("kl");
            flags.Kl2 = fields.ContainsKey("kl2");
            flags.Discount = fields.ContainsKey("idiscount");
            flags.QuotedPrice = fields.ContainsKey("iquotedprice");
            flags.TaxRate = fields.ContainsKey("itaxrate");
            return flags;
        }

        // 把非价格字段写进 DOM，再统一交给 SaleCalc 重算（旧的纯改数量路径保留原比例缩放 + RecalcScaled）。
        static void ApplyLineFieldsAndCalc(WorkContext ctx, object co, object[] doms, object node, SaleEditRow row, List<string> schema)
        {
            bool unitMoved = WriteNonPriceAndUnit(ctx, doms[1], node, row, schema);
            bool qtyMoved = row.Qty && row.New != row.Old;
            bool priced = HasAnyPrice(row.Fields);
            if (!qtyMoved && !priced)
            {
                if (unitMoved)
                {
                    SoUnits.SetRowPieces(doms[1], node, row.New, schema);
                }
                return;
            }
            SaleTaxFlag.Keep(ctx, doms[1], node);
            if (qtyMoved)
            {
                ScaleTo(doms[1], node, row.New, schema);
            }
            if (unitMoved)
            {
                SoUnits.SetRowPieces(doms[1], node, row.New, schema);
            }
            if (!priced)
            {
                SaleCalc.RecalcScaled(ctx, co, doms, node);
            }
            else
            {
                WritePrices(doms[1], node, row.Fields, schema);
                SaleCalc.RecalcFields(co, doms[0], doms[1], node, BuildPrices(row.Fields), qtyMoved);
            }
            CaptureExpect(node, row);
        }

        static bool WriteNonPriceAndUnit(WorkContext ctx, object body, object node, SaleEditRow row, List<string> schema)
        {
            string unit = "";
            foreach (KeyValuePair<string, string> pair in row.Fields)
            {
                if (pair.Key == "cunitid")
                {
                    unit = pair.Value.Trim();
                    continue;
                }
                if (!IsPriceKey(pair.Key))
                {
                    DomRows.Set(body, node, Known(schema, pair.Key, "lines"), pair.Value, schema);
                }
            }
            return SoUnits.ApplyRowUnit(ctx.Conn, body, node, unit, FieldPath.Join(FieldPath.Item("lines", row.At), "cunitid"), schema);
        }

        // 写进价格字段并交 SaleCalc 唯一属主按顺序 BodyCheck（参照生单与新增行共用）。
        internal static void RunPriceChecks(object co, object[] doms, object node, Dictionary<string, string> fields, List<string> schema)
        {
            WritePrices(doms[1], node, fields, schema);
            SaleCalc.ApplyPrices(co, doms[0], doms[1], node, BuildPrices(fields));
        }

        static void WritePrices(object body, object node, Dictionary<string, string> fields, List<string> schema)
        {
            foreach (KeyValuePair<string, string> pair in fields)
            {
                if (IsPriceKey(pair.Key))
                {
                    DomRows.Set(body, node, Known(schema, pair.Key, "lines"), pair.Value, schema);
                }
            }
        }

        internal static void CaptureExpect(object node, SaleEditRow row)
        {
            decimal sum;
            if (StockUnits.Dec(DomRows.Get(node, "isum"), out sum))
            {
                row.CheckSum = true;
                row.WantSum = Math.Round(sum, 2, MidpointRounding.AwayFromZero);
            }
            decimal nat;
            if (StockUnits.Dec(DomRows.Get(node, "inatsum"), out nat))
            {
                row.CheckNat = true;
                row.WantNatSum = Math.Round(nat, 2, MidpointRounding.AwayFromZero);
            }
            CaptureKey(node, row);
        }

        static void CaptureKey(object node, SaleEditRow row)
        {
            SalePrices flags = BuildPrices(row.Fields);
            string key = flags.Driver();
            if (key.Length == 0 && flags.QuotedPrice)
            {
                key = "iquotedprice";
            }
            else if (key.Length == 0 && flags.TaxRate)
            {
                key = "itaxrate";
            }
            string raw = RequestedKeyVal(node, row, key);
            decimal v;
            if (raw.Length > 0 && StockUnits.Dec(raw, out v))
            {
                row.WantPriceKey = key;
                row.WantPriceVal = v;
            }
        }

        static string RequestedKeyVal(object node, SaleEditRow row, string key)
        {
            if (key.Length == 0)
            {
                return "";
            }
            string req;
            if (row.Fields != null && row.Fields.TryGetValue(key, out req) && !string.IsNullOrEmpty(req))
            {
                return req;
            }
            return DomRows.Get(node, key);
        }

        // 保存后提交前：核对所有改了价格 / 数量的行以及新增行的原币金额、本币金额与请求的定价键（容差 0.01）。
        static void RequireAmounts(object conn, WorkItem item, SaleEditPlan plan)
        {
            if (!AnyCheckSum(plan))
            {
                return;
            }
            List<Dictionary<string, object>> now = LineCap.QueryLines(conn, plan.Invoice ? InvMoneySql : DispMoneySql,
                new object[] { plan.Id });
            Dictionary<int, Dictionary<string, object>> byId = IndexMoney(now);
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                RequireRowAmount(item, plan.Rows[i], byId);
            }
        }

        static void RequireRowAmount(WorkItem item, SaleEditRow row, Dictionary<int, Dictionary<string, object>> byId)
        {
            if (row.Deleted || !row.CheckSum)
            {
                return;
            }
            int id = row.Added ? row.SavedLineId : row.LineId;
            Dictionary<string, object> got;
            if (id <= 0 || !byId.TryGetValue(id, out got))
            {
                throw new BridgeException(409, "u8_rejected", "U8 保存的金额与重算结果不一致");
            }
            RequireRowMoneyPair(item, id, got, row);
            RequireRowPriceKey(item, id, got, row);
        }

        static void RequireRowMoneyPair(WorkItem item, int id, Dictionary<string, object> got, SaleEditRow row)
        {
            if (!MoneyPairOk(got, "m", "t", "s", row.WantSum))
            {
                CoRows.Note(item, "回写核对 本单行" + id.ToString(CultureInfo.InvariantCulture)
                    + " 原币金额不一致 应为 " + row.WantSum.ToString("0.00", CultureInfo.InvariantCulture));
                throw new BridgeException(409, "u8_rejected", "U8 保存的金额与重算结果不一致");
            }
            if (row.CheckNat && !MoneyPairOk(got, "nm", "nt", "ns", row.WantNatSum))
            {
                CoRows.Note(item, "回写核对 本单行" + id.ToString(CultureInfo.InvariantCulture)
                    + " 本币金额不一致 应为 " + row.WantNatSum.ToString("0.00", CultureInfo.InvariantCulture));
                throw new BridgeException(409, "u8_rejected", "U8 保存的本币金额与重算结果不一致");
            }
        }

        static void RequireRowPriceKey(WorkItem item, int id, Dictionary<string, object> got, SaleEditRow row)
        {
            if (string.IsNullOrEmpty(row.WantPriceKey))
            {
                return;
            }
            string col = row.WantPriceKey == "isum" ? "s" : row.WantPriceKey;
            decimal stored = PuInv.Num(CoRows.Col(got, col));
            if (Math.Abs(stored - row.WantPriceVal) > 0.01m)
            {
                CoRows.Note(item, "回写核对 本单行" + id.ToString(CultureInfo.InvariantCulture)
                    + " " + row.WantPriceKey + " 应为 " + Num(row.WantPriceVal) + " 实际 " + Num(stored));
                throw new BridgeException(409, "u8_rejected", "U8 保存的" + row.WantPriceKey + "与请求不一致");
            }
        }

        static bool MoneyPairOk(Dictionary<string, object> got, string mCol, string tCol, string sCol, decimal wantSum)
        {
            decimal m = PuInv.Num(CoRows.Col(got, mCol));
            decimal t = PuInv.Num(CoRows.Col(got, tCol));
            decimal s = PuInv.Num(CoRows.Col(got, sCol));
            return Math.Abs(s - wantSum) <= 0.01m && Math.Abs(m + t - s) <= 0.01m;
        }

        static bool AnyCheckSum(SaleEditPlan plan)
        {
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                if (!plan.Rows[i].Deleted && plan.Rows[i].CheckSum)
                {
                    return true;
                }
            }
            return false;
        }

        static Dictionary<int, Dictionary<string, object>> IndexMoney(List<Dictionary<string, object>> rows)
        {
            Dictionary<int, Dictionary<string, object>> map = new Dictionary<int, Dictionary<string, object>>();
            for (int i = 0; i < rows.Count; i++)
            {
                map[CoRows.AsId(CoRows.Col(rows[i], "id"))] = rows[i];
            }
            return map;
        }

        // 发货单参照销售订单生单：行上带了价格 / 税率 / 折扣覆盖时走同一套校验和 SaleCalc。
        internal static Dictionary<string, object> ApplyGenPrices(object co, object[] doms, object node, Dictionary<string, object> raw, bool neg)
        {
            Dictionary<string, string> prices = ExtractGenPrices(raw);
            if (prices.Count == 0)
            {
                return raw;
            }
            ValidateLinePrices(neg, prices);
            RunPriceChecks(co, doms, node, prices, DomRows.Schema(doms[1]));
            return StripGenPrices(raw);
        }

        static Dictionary<string, string> ExtractGenPrices(Dictionary<string, object> raw)
        {
            Dictionary<string, string> prices = new Dictionary<string, string>();
            if (raw == null)
            {
                return prices;
            }
            foreach (KeyValuePair<string, object> pair in raw)
            {
                string low = pair.Key == null ? "" : pair.Key.ToLowerInvariant();
                if (!IsPriceKey(low))
                {
                    continue;
                }
                string text = Cell(pair.Value);
                if (text == null)
                {
                    throw BridgeException.BadField(FieldPath.Join("lines", low), "字段 " + pair.Key + " 不能为 null");
                }
                prices[low] = text;
            }
            return prices;
        }

        static Dictionary<string, object> StripGenPrices(Dictionary<string, object> raw)
        {
            Dictionary<string, object> rest = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> pair in raw)
            {
                string low = pair.Key == null ? "" : pair.Key.ToLowerInvariant();
                if (!IsPriceKey(low))
                {
                    rest[pair.Key] = pair.Value;
                }
            }
            return rest;
        }
    }
}
