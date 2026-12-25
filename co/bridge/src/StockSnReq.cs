using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 库存单据明细行上的 serials（序列号字符串数组）：vouchers/create、generate（含 sources）、update 的行都收，解析时从行里取走，
    // 存进 WorkItem.Serials。这里只做不查库的检查（形状、个数等于数量、行内不重复）；账套选项、存货档案、各行之间不重复在
    // StockSnCheck 查，写入在 StockSnSave。数组由 NestedFields 放行，只登记 StockSn 的七类单据。
    // 修改的行给保存后的全部序列号，空数组为清空，没带为不改（StockSnEdit）。
    internal sealed class StockSnPlan
    {
        // 与请求明细行一一对应（多来源时按来源顺序相接）；没带 serials 的行为 null。
        public string[][] Lines;
        // 各行 serials 的字段路径：lines.<i>.serials，多张来源时 sources.<i>.lines.<j>.serials。
        public string[] Paths;
    }

    internal static class StockSnReq
    {
        const string CreatePath = "/u8co/v1/vouchers/create";
        const string GeneratePath = "/u8co/v1/vouchers/generate";
        internal const string UpdatePath = "/u8co/v1/vouchers/update";

        // 没有任何一行带 serials 时返回 null，请求原样。
        public static StockSnPlan Take(WorkItem item)
        {
            object[] rows = GenSources.AllLines(item);
            StockSnPlan plan = new StockSnPlan();
            plan.Lines = new string[rows.Length][];
            plan.Paths = new string[rows.Length];
            bool any = false;
            for (int i = 0; i < rows.Length; i++)
            {
                Dictionary<string, object> row = rows[i] as Dictionary<string, object>;
                string key = StockSn.KeyOf(row);
                if (key == null)
                {
                    continue;
                }
                object raw = row[key];
                row.Remove(key);
                string at = FieldPath.Join(GenSources.RowPath(item, i), StockSn.Key);
                if (StockSn.Find(item.Type) == null || (item.Path != CreatePath && item.Path != GeneratePath && item.Path != UpdatePath))
                {
                    throw BridgeException.BadField(at, "serials 只用于库存单据的新增、生单和修改");
                }
                plan.Lines[i] = item.Path == UpdatePath ? OneEdit(item, row, raw, at) : One(item, row, raw, at);
                plan.Paths[i] = at;
                any = true;
            }
            return any ? plan : null;
        }

        static string[] One(WorkItem item, Dictionary<string, object> row, object raw, string at)
        {
            string[] list = Parse(raw, at);
            CheckQty(QtyName(item), row, list.Length, at);
            Unique(new HashSet<string>(StringComparer.OrdinalIgnoreCase), "", list, at);
            return list;
        }

        // 修改：空数组为清空；已有的行没送数量时个数由 StockSnEditPlan 按保存后的数量核对。
        static string[] OneEdit(WorkItem item, Dictionary<string, object> row, object raw, string at)
        {
            string op = OpOf(row);
            if (op == "delete")
            {
                throw BridgeException.BadField(at, "删除的行不能填 serials");
            }
            IList items = raw as IList;
            if (items != null && items.Count == 0)
            {
                return new string[0];
            }
            if (op == "add" || MfgReq.Raw(row, QtyName(item)) != null)
            {
                return One(item, row, raw, at);
            }
            string[] list = Parse(raw, at);
            Unique(new HashSet<string>(StringComparer.OrdinalIgnoreCase), "", list, at);
            return list;
        }

        // 修改的行操作，小写。
        internal static string OpOf(Dictionary<string, object> row)
        {
            return row == null ? "" : Values.Text(MfgReq.Raw(row, "op")).Trim().ToLowerInvariant();
        }

        static string QtyName(WorkItem item)
        {
            return item.Path == GeneratePath ? "quantity" : item.Type.StType == "12" ? "itvquantity" : "iquantity";
        }

        // meta：登记了序列号明细表的单据，表体 exact 名单加上 serials（MetaFields 的字段全集里没有这个键）。返回 spec 本身。
        internal static Dictionary<string, object> Meta(VoucherKind kind, Dictionary<string, object> spec)
        {
            if (StockSn.Find(kind) == null || spec == null)
            {
                return spec;
            }
            Dictionary<string, object> lines = spec.ContainsKey("lines") ? spec["lines"] as Dictionary<string, object> : null;
            string[] exact = lines == null ? null : lines["exact"] as string[];
            if (exact != null && Array.IndexOf(exact, StockSn.Key) < 0)
            {
                List<string> all = new List<string>(exact);
                all.Add(StockSn.Key);
                lines["exact"] = all.ToArray();
            }
            return spec;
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

        // 序列号一个一件：个数等于该行主计量数量的绝对值（其他出入库、参照生单的红字行数量是负数），数量须是非 0 整数。
        internal static void CheckQty(string name, Dictionary<string, object> row, int count, string at)
        {
            decimal qty;
            bool ok = StockUnits.Dec(Values.Text(MfgReq.Raw(row, name)), out qty);
            qty = Math.Abs(qty);
            if (!ok || qty == 0m || qty > QtyMax || qty != decimal.Truncate(qty))
            {
                throw BridgeException.BadField(at, "填 serials 的行数量 " + name + " 必须是 1 到 "
                    + QtyMax.ToString(CultureInfo.InvariantCulture) + " 的整数（红字按绝对值）");
            }
            if (qty != count)
            {
                throw BridgeException.BadField(at, "序列号个数 " + count.ToString(CultureInfo.InvariantCulture)
                    + " 与数量 " + qty.ToString("0", CultureInfo.InvariantCulture) + " 不一致");
            }
        }

        // 一个序列号的键：存货加序列号（比较时不分大小写）。
        internal static string Mark(string inv, string sn)
        {
            return inv + "\u0001" + sn;
        }

        // 只登记，不检查：单据上原有的序列号。
        internal static void Seen(HashSet<string> seen, string inv, string[] list)
        {
            for (int k = 0; k < list.Length; k++)
            {
                seen.Add(Mark(inv, list[k]));
            }
        }

        // 同一存货的序列号不能重复（从严，不分大小写）。
        internal static void Unique(HashSet<string> seen, string inv, string[] list, string at)
        {
            for (int k = 0; k < list.Length; k++)
            {
                if (!seen.Add(Mark(inv, list[k])))
                {
                    throw BridgeException.BadField(at, "序列号重复：" + list[k]);
                }
            }
        }
    }
}
