using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 组装单（13）、拆卸单（14）的行结构：每行 bavtype 是「套件」或「散件」，整单恰好一行套件（组装时入库、拆卸时出库）、
    // 至少一行散件（组装时出库、拆卸时入库）。表头配套件 caccpcode 是套件的存货编码：不给时取套件行，给了要与套件行一致。
    internal static partial class StockDom
    {
        // 数量给布尔值时拒绝（写进单元格后会变成 1 / 0，要在写之前查）。其余规则见 MiscQtyOk。
        internal static void RefuseBoolQty(VoucherKind kind, Dictionary<string, object> line)
        {
            foreach (KeyValuePair<string, object> pair in line)
            {
                if (pair.Value is bool && (Same(pair.Key, MiscQty(kind)) || Same(pair.Key, "iCVQuantity")
                    || Same(pair.Key, "iTvChkQuantity")))
                {
                    MiscQtyOk("", kind.StType == "18");
                }
            }
        }

        static bool Same(string key, string column)
        {
            return string.Equals(key, column, StringComparison.OrdinalIgnoreCase);
        }

        // 形态转换按组（CheckGroups），组装、拆卸按套件 / 散件（CheckKits）。每项：bavtype、igroupno、cinvcode。
        internal static void CheckAssem(string st, List<string[]> pairs)
        {
            if (StockMisc.Kit(st))
            {
                CheckKits(pairs);
                return;
            }
            CheckGroups(pairs);
        }

        // 组装、拆卸：bavtype 只能是「套件」「散件」；整单恰好一行套件、至少一行散件，散件不能是套件本身。
        internal static void CheckKits(List<string[]> pairs)
        {
            string kit = SingleKit(pairs);
            if (kit == null || pairs.Count < 2)
            {
                throw new BridgeException(400, "bad_request", "要有一行套件和至少一行散件");
            }
            for (int i = 0; i < pairs.Count; i++)
            {
                if (pairs[i][0] == AvPart && string.Equals(pairs[i][2], kit, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BridgeException(400, "bad_request", "散件不能与套件是同一存货");
                }
            }
        }

        // 核对每行的 bavtype，返回唯一一行套件的存货（没有套件时 null）；两行以上套件 400。
        static string SingleKit(List<string[]> pairs)
        {
            string kit = null;
            for (int i = 0; i < pairs.Count; i++)
            {
                string type = pairs[i][0];
                if (type != AvKit && type != AvPart)
                {
                    throw new BridgeException(400, "bad_request", "bavtype 只能是「套件」或「散件」");
                }
                if (type == AvKit && kit != null)
                {
                    throw new BridgeException(400, "bad_request", "一张单据只能有一行套件");
                }
                if (type == AvKit)
                {
                    kit = pairs[i][2];
                }
            }
            return kit;
        }

        // 新增前：按请求的行（键不分大小写）定配套件，返回补好 caccpcode 的表头副本；形态转换等其他类型原样返回。
        internal static Dictionary<string, object> KitHead(VoucherKind kind, Dictionary<string, object> head, object[] lines)
        {
            if (kind == null || !StockMisc.Kit(kind.StType) || head == null)
            {
                return head;
            }
            string kit = KitOfLines(lines);
            Dictionary<string, object> copy = new Dictionary<string, object>(head, StringComparer.Ordinal);
            string key = KitKey(head);
            string given = key == null || head[key] == null ? "" : Convert.ToString(head[key], CultureInfo.InvariantCulture).Trim();
            KitMatch(given, kit);
            if (given.Length == 0 && kit.Length > 0)
            {
                copy.Remove(key ?? "caccpcode");
                copy["caccpcode"] = kit;
            }
            return copy;
        }

        // 表头里 caccpcode 的实际键名（不分大小写）；大小写不同的重复键 400，没有返回 null。
        static string KitKey(Dictionary<string, object> head)
        {
            string key = null;
            foreach (string name in head.Keys)
            {
                if (!string.Equals(name, "caccpcode", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (key != null)
                {
                    throw BridgeException.BadField(FieldPath.Join("head", name), "字段重复 " + name);
                }
                key = name;
            }
            return key;
        }

        // 配套件给了就要与套件行的存货一致（不分大小写）；套件行还没定（行有误）时交给行校验报错。
        internal static void KitMatch(string given, string kit)
        {
            if (given.Length > 0 && kit.Length > 0 && !string.Equals(given, kit, StringComparison.OrdinalIgnoreCase))
            {
                throw new BridgeException(400, "bad_request", "配套件 caccpcode 要与套件行的存货一致");
            }
        }

        static string KitOfLines(object[] lines)
        {
            if (lines == null)
            {
                return "";
            }
            for (int i = 0; i < lines.Length; i++)
            {
                Dictionary<string, object> line = lines[i] as Dictionary<string, object>;
                if (line != null && KitField(line, "bavtype") == AvKit)
                {
                    return KitField(line, "cinvcode");
                }
            }
            return "";
        }

        static string KitField(Dictionary<string, object> line, string low)
        {
            foreach (KeyValuePair<string, object> kv in line)
            {
                if (string.Equals(kv.Key, low, StringComparison.OrdinalIgnoreCase))
                {
                    return kv.Value == null ? "" : Convert.ToString(kv.Value, CultureInfo.InvariantCulture).Trim();
                }
            }
            return "";
        }
    }
}
