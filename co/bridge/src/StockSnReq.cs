using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // vouchers/create 明细行上的 serials（序列号字符串数组）：解析前从行里取走，按行下标存进 WorkItem.Serials，
    // 其余字段照常校验。只做不查库的检查（形状、个数等于数量、请求内不重复）；账套选项、存货档案、在库状态在
    // StockSnSave 的事务里查。修改、生单的行带 serials 仍由 Json.CheckMap 按「值只能是字符串、数字或布尔」拒绝。
    internal sealed class StockSnPlan
    {
        // 与请求明细行一一对应；没带 serials 的行为 null。
        public string[][] Lines;
        public int Count;
    }

    internal static class StockSnReq
    {
        public static StockSnPlan Strip(Dictionary<string, object> body, VoucherKind kind)
        {
            IList rows = body == null || !body.ContainsKey("lines") ? null : body["lines"] as IList;
            if (rows == null)
            {
                return null;
            }
            StockSnPlan plan = new StockSnPlan();
            plan.Lines = new string[rows.Count][];
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rows.Count; i++)
            {
                Dictionary<string, object> row = rows[i] as Dictionary<string, object>;
                string key = StockSn.KeyOf(row);
                if (key == null)
                {
                    continue;
                }
                object raw = row[key];
                row.Remove(key);
                string at = FieldPath.Join(FieldPath.Item("lines", i), StockSn.Key);
                Refuse(kind, body, at);
                string[] list = Parse(raw, at);
                CheckQty(kind, row, list.Length, at);
                Unique(seen, MfgReq.Text(row, "cinvcode"), list, at);
                plan.Lines[i] = list;
                plan.Count += list.Length;
            }
            return plan.Count == 0 ? null : plan;
        }

        // 能新增且登记了序列号明细表的六类（产成品入库单只能生单）；红字采购入库（表头 red=true）不收序列号。
        static readonly string[] Creatable = new string[] { "01", "08", "09", "11", "12", "32" };

        static void Refuse(VoucherKind kind, Dictionary<string, object> body, string at)
        {
            if (StockSn.Find(kind) == null || Array.IndexOf(Creatable, kind.StType) < 0)
            {
                throw BridgeException.BadField(at, "该单据类型新增时不能填 serials");
            }
            Dictionary<string, object> head = body.ContainsKey("head") ? body["head"] as Dictionary<string, object> : null;
            if ((kind.StType == "01" || kind.StType == "11") && head != null && StockCo.RedHead(head))
            {
                throw BridgeException.BadField(at, "红字" + kind.Title + "不能填 serials");
            }
        }

        // meta：六类可带序列号的库存单据，新增的表体 exact 名单加上 serials（MetaFields 的字段全集里没有这个键）。
        internal static void Meta(VoucherKind kind, Dictionary<string, object> spec)
        {
            if (StockSn.Find(kind) == null || Array.IndexOf(Creatable, kind.StType) < 0 || spec == null)
            {
                return;
            }
            Dictionary<string, object> lines = spec.ContainsKey("lines") ? spec["lines"] as Dictionary<string, object> : null;
            string[] exact = lines == null ? null : lines["exact"] as string[];
            if (exact == null || Array.IndexOf(exact, StockSn.Key) >= 0)
            {
                return;
            }
            List<string> all = new List<string>(exact);
            all.Add(StockSn.Key);
            lines["exact"] = all.ToArray();
        }

        // 纯函数（--selftest 用）：非空字符串数组，每项去首尾空白后 1 到 MaxLength 个字符、不含控制字符。
        internal static string[] Parse(object raw, string at)
        {
            IList items = raw as IList;
            if (items == null || items.Count == 0)
            {
                throw BridgeException.BadField(at, "serials 必须是非空的字符串数组");
            }
            string[] list = new string[items.Count];
            for (int k = 0; k < items.Count; k++)
            {
                string text = items[k] as string;
                text = text == null ? "" : text.Trim();
                if (text.Length == 0 || text.Length > StockSn.MaxLength)
                {
                    throw BridgeException.BadField(at, "序列号必须是 1 到 " + StockSn.MaxLength.ToString(CultureInfo.InvariantCulture)
                        + " 个字符的字符串");
                }
                if (HasControl(text))
                {
                    throw BridgeException.BadField(at, "序列号含控制字符");
                }
                list[k] = text;
            }
            return list;
        }

        // 与 API 一致：控制、格式、代理、私用、未分配字符（Unicode 类别 C*）不收（XML 1.0 也不允许其中的控制字符）。
        static bool HasControl(string text)
        {
            for (int k = 0; k < text.Length; k++)
            {
                UnicodeCategory cat = char.GetUnicodeCategory(text[k]);
                if (cat == UnicodeCategory.Control || cat == UnicodeCategory.Format || cat == UnicodeCategory.Surrogate
                    || cat == UnicodeCategory.PrivateUse || cat == UnicodeCategory.OtherNotAssigned)
                {
                    return true;
                }
            }
            return false;
        }

        // 一行序列号个数上限（与 API QTY_MAX 一致）。
        internal const int QtyMax = 100000;

        // 序列号一个一件：个数等于该行主计量数量（调拨单 iTVQuantity，其余 iQuantity），数量须是正整数。
        internal static void CheckQty(VoucherKind kind, Dictionary<string, object> row, int count, string at)
        {
            string name = kind != null && kind.StType == "12" ? "itvquantity" : "iquantity";
            decimal qty;
            if (!StockUnits.Dec(Values.Text(MfgReq.Raw(row, name)), out qty) || qty <= 0m || qty > QtyMax
                || qty != decimal.Truncate(qty))
            {
                throw BridgeException.BadField(at, "填 serials 的行数量 " + name + " 必须是 1 到 "
                    + QtyMax.ToString(CultureInfo.InvariantCulture) + " 的整数");
            }
            if (qty != count)
            {
                throw BridgeException.BadField(at, "序列号个数 " + count.ToString(CultureInfo.InvariantCulture)
                    + " 与数量 " + qty.ToString("0", CultureInfo.InvariantCulture) + " 不一致");
            }
        }

        // 同一存货的序列号在整张请求里不能重复（从严，不分大小写）。
        static void Unique(HashSet<string> seen, string inv, string[] list, string at)
        {
            for (int k = 0; k < list.Length; k++)
            {
                if (!seen.Add(inv + "\u0001" + list[k]))
                {
                    throw BridgeException.BadField(at, "序列号重复：" + list[k]);
                }
            }
        }
    }
}
