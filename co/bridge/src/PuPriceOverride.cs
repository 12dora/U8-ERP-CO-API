using System;
using System.Collections.Generic;

namespace U8Co
{
    // 采购 / 采购入库生单与修改的唯一单价、税率键清单与互斥校验属主。
    // 到货单 / 采购退货单 / 采购发票收 ioricost（原币无税单价）、ioritaxcost（原币含税单价）、itaxrate（税率）；
    // 采购入库另收 iunitcost（本币无税单价，按给定值直接写入本币单价）和 iprice（无税金额，仅在允许金额覆盖处）。
    // 覆盖单价时保留来源/原行的 bTaxCost 标志，用 _priceMode 告知公式按哪一个单价推导另一个单价。
    internal static class PuPriceOverride
    {
        const decimal PriceMax = 1000000000000m;

        internal static bool IsKey(string low, bool allowUnitCost)
        {
            return IsKey(low, allowUnitCost, false);
        }

        internal static bool IsKey(string low, bool allowUnitCost, bool allowMoney)
        {
            if (low == "ioricost" || low == "ioritaxcost" || low == "itaxrate")
            {
                return true;
            }
            if (allowUnitCost && low == "iunitcost")
            {
                return true;
            }
            return allowMoney && low == "iprice";
        }

        internal static bool AnySent(Dictionary<string, object> raw, bool allowUnitCost, bool allowMoney)
        {
            if (raw == null)
            {
                return false;
            }
            foreach (KeyValuePair<string, object> kv in raw)
            {
                string low = kv.Key == null ? "" : kv.Key.Trim().ToLowerInvariant();
                if (IsKey(low, allowUnitCost, allowMoney))
                {
                    return true;
                }
            }
            return false;
        }

        internal static bool HasPrice(Dictionary<string, object> raw, bool allowUnitCost)
        {
            if (Given(raw, "ioricost") || Given(raw, "ioritaxcost"))
            {
                return true;
            }
            return allowUnitCost && Given(raw, "iunitcost");
        }

        internal static bool HasEffectivePrice(Dictionary<string, object> priced, string billType)
        {
            string mode = CoRows.Col(priced, "_priceMode");
            if (mode == "tax")
            {
                return CoRows.Col(priced, "iTaxPrice").Length > 0;
            }
            if (mode == "net")
            {
                return CoRows.Col(priced, "iUnitPrice").Length > 0;
            }
            if (billType == "02")
            {
                return CoRows.Col(priced, "iTaxPrice").Length > 0 || CoRows.Col(priced, "iUnitPrice").Length > 0;
            }
            return CoRows.Col(priced, CoRows.FlagOf(priced, "bTaxCost") ? "iTaxPrice" : "iUnitPrice").Length > 0;
        }

        internal static void Check(Dictionary<string, object> raw, bool allowUnitCost)
        {
            Check(raw, allowUnitCost, false);
        }

        internal static void Check(Dictionary<string, object> raw, bool allowUnitCost, bool allowMoney)
        {
            if (raw == null)
            {
                return;
            }
            CheckMutex(raw, allowUnitCost, allowMoney);
            CheckPrice(raw, "ioritaxcost");
            CheckPrice(raw, "ioricost");
            if (allowUnitCost)
            {
                CheckPrice(raw, "iunitcost");
            }
            if (allowMoney)
            {
                CheckPrice(raw, "iprice");
            }
            CheckTaxRate(raw);
        }

        static bool GivenIf(Dictionary<string, object> raw, bool allow, string key)
        {
            return allow && Given(raw, key);
        }

        static void CheckMutex(Dictionary<string, object> raw, bool allowUnitCost, bool allowMoney)
        {
            bool tax = Given(raw, "ioritaxcost");
            bool ori = Given(raw, "ioricost");
            bool unit = GivenIf(raw, allowUnitCost, "iunitcost");
            bool money = GivenIf(raw, allowMoney, "iprice");
            bool local = unit || money;
            if (tax && (ori || local))
            {
                throw BridgeException.BadField("lines.ioritaxcost", "含税单价 ioritaxcost 不能和无税单价或无税金额同时填写");
            }
            if (ori && local)
            {
                throw BridgeException.BadField("lines.ioricost", "原币无税单价 ioricost 不能和本币无税单价 iunitcost 或无税金额 iprice 同时填写");
            }
            if (unit && money)
            {
                throw BridgeException.BadField("lines.iunitcost", "无税单价 iunitcost 不能和无税金额 iprice 同时填写");
            }
        }

        internal static void RequirePlainTax(Dictionary<string, object> raw, string billType)
        {
            if (billType != "02" || !Given(raw, "itaxrate"))
            {
                return;
            }
            decimal rate;
            if (!StockUnits.Dec(Text(raw, "itaxrate"), out rate) || rate != 0m)
            {
                throw BridgeException.BadField("lines.itaxrate", "普通发票税率必须为 0");
            }
        }

        // 在来源行快照上叠入调用方给出的单价与税率，交给 StockGen.PoAmounts / Amounts 计算。
        // 保留来源/原行的 bTaxCost，不强行翻转；给出 iunitcost 时直接记下本币单价 _localUnitCost，避免汇率往返舍入漂移。
        // fx 只在 allowUnitCost 时用到，其余可传 null。
        internal static Dictionary<string, object> Apply(Dictionary<string, object> src, Dictionary<string, object> raw,
            CurrencyCalc fx, bool allowUnitCost)
        {
            Dictionary<string, object> copy = new Dictionary<string, object>(src);
            if (raw == null)
            {
                return copy;
            }
            if (Given(raw, "itaxrate"))
            {
                copy["iPerTaxRate"] = Text(raw, "itaxrate");
            }
            if (Given(raw, "ioritaxcost"))
            {
                copy["iTaxPrice"] = Text(raw, "ioritaxcost");
                copy["_priceMode"] = "tax";
                return copy;
            }
            if (Given(raw, "ioricost"))
            {
                copy["iUnitPrice"] = Text(raw, "ioricost");
                copy["_priceMode"] = "net";
                return copy;
            }
            if (allowUnitCost && Given(raw, "iunitcost"))
            {
                decimal unit;
                StockUnits.Dec(Text(raw, "iunitcost"), out unit);
                copy["iUnitPrice"] = fx.PriceText(fx.ToForeign(unit));
                copy["_localUnitCost"] = fx.PriceText(unit);
                copy["_priceMode"] = "net";
            }
            return copy;
        }

        static void CheckPrice(Dictionary<string, object> raw, string key)
        {
            if (!Sent(raw, key))
            {
                return;
            }
            string text = Text(raw, key);
            decimal value;
            if (text.Length == 0 || !StockUnits.Dec(text, out value) || value < 0m || value > PriceMax)
            {
                throw BridgeException.BadField("lines." + key, "字段 " + key + " 必须是不小于 0 且不超过 1000000000000 的数");
            }
        }

        static void CheckTaxRate(Dictionary<string, object> raw)
        {
            if (!Sent(raw, "itaxrate"))
            {
                return;
            }
            string text = Text(raw, "itaxrate");
            decimal rate;
            if (text.Length == 0 || !StockUnits.Dec(text, out rate) || rate < 0m || rate >= 1000m)
            {
                throw BridgeException.BadField("lines.itaxrate", "税率不正确");
            }
        }

        internal static bool Given(Dictionary<string, object> raw, string key)
        {
            return Text(raw, key).Length > 0;
        }

        // 请求里写了这个键，值可以为空。
        internal static bool Sent(Dictionary<string, object> raw, string key)
        {
            return StockPurIn.Sent(raw, key);
        }

        internal static string Text(Dictionary<string, object> raw, string key)
        {
            if (raw == null)
            {
                return "";
            }
            object value = MfgReq.Raw(raw, key);
            if (value == null || value is DBNull)
            {
                return "";
            }
            if (value is bool)
            {
                throw BridgeException.BadField("lines." + key, "字段 " + key + " 必须是数字");
            }
            return Values.Text(value).Trim();
        }
    }
}
