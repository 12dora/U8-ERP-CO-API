using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    internal static partial class SaleEdit
    {
        static Dictionary<string, string> HeadVals(object headDom)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            List<object> rows = DomRows.RowsOf(headDom);
            if (rows.Count < 1)
            {
                return map;
            }
            Put(map, rows[0], "dDate");
            Put(map, rows[0], "dPreDateBT");
            Put(map, rows[0], "dPreMoDateBT");
            return map;
        }

        static void Put(Dictionary<string, string> map, object row, string name)
        {
            string value = DomRows.Get(row, name);
            if (value.Length > 0)
            {
                map[name] = value;
            }
        }

        static Dictionary<string, string> Names(object dom)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            List<string> names = DomRows.Schema(dom);
            if (names == null)
            {
                return map;
            }
            for (int i = 0; i < names.Count; i++)
            {
                string name = names[i] == null ? "" : names[i].Trim();
                if (name.Length > 0 && !map.ContainsKey(name))
                {
                    map[name] = name;
                }
            }
            return map;
        }

        static int MaxRowNo(object body)
        {
            List<object> rows = DomRows.RowsOf(body);
            int max = rows.Count;
            for (int i = 0; i < rows.Count; i++)
            {
                int n = CoRows.AsId(DomRows.Get(rows[i], "irowno"));
                if (n > max)
                {
                    max = n;
                }
            }
            return max;
        }

        static object FindLine(object body, int lineId)
        {
            List<object> rows = DomRows.RowsOf(body);
            for (int i = 0; i < rows.Count; i++)
            {
                if (CoRows.AsId(DomRows.Get(rows[i], "isosid")) == lineId)
                {
                    return rows[i];
                }
            }
            return null;
        }

        static object At(object body, int index)
        {
            List<object> rows = DomRows.RowsOf(body);
            if (index < 0 || index >= rows.Count)
            {
                throw new BridgeException(500, "internal", "模板行数不符");
            }
            return rows[index];
        }

        static string User(WorkContext ctx)
        {
            string user = ctx.Session.OperatorName ?? "";
            if (user.Length == 0)
            {
                user = ctx.Item.Operator ?? "";
            }
            return user;
        }

        static string LoginDate(WorkContext ctx)
        {
            string date = ctx.Item.Date == null ? "" : ctx.Item.Date.Trim();
            if (date.Length > 0)
            {
                return date;
            }
            return DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        static bool HasKey(Dictionary<string, object> map, string name)
        {
            return RawKey(map, name) != null || (map != null && Contains(map, name));
        }

        static bool Contains(Dictionary<string, object> map, string name)
        {
            foreach (KeyValuePair<string, object> pair in map)
            {
                if (Same(pair.Key, name))
                {
                    return true;
                }
            }
            return false;
        }

        static object RawKey(Dictionary<string, object> map, string name)
        {
            if (map == null)
            {
                return null;
            }
            foreach (KeyValuePair<string, object> pair in map)
            {
                if (Same(pair.Key, name) && pair.Value != null && !(pair.Value is DBNull))
                {
                    return pair.Value;
                }
            }
            return null;
        }

        static string TextKey(Dictionary<string, object> map, string name)
        {
            return Values.Text(RawKey(map, name)).Trim();
        }

        static bool Same(string key, string name)
        {
            return string.Equals(key, name, StringComparison.OrdinalIgnoreCase);
        }

        static void RefuseBlue(Dictionary<string, object> shape)
        {
            if (CoRows.FlagOf(shape, "bReturnFlag"))
            {
                throw new BridgeException(400, "bad_request", "仅支持蓝字发货单");
            }
            if (CoRows.Col(shape, "cVouchType") != "05")
            {
                throw new BridgeException(400, "bad_request", "仅支持发货单类型 05");
            }
            if (CoRows.FlagOf(shape, "bFirst"))
            {
                throw new BridgeException(400, "bad_request", "不支持期初发货单");
            }
        }

        static bool HeadRate(Dictionary<string, object> head)
        {
            return HasKey(head, "iexchrate") || HasKey(head, "cexch_name");
        }

        static void RecalcOpen(object co, object[] doms)
        {
            int count = DomRows.RowsOf(doms[1]).Count;
            for (int i = 0; i < count; i++)
            {
                object row = At(doms[1], i);
                string prop = DomRows.Get(row, "editprop");
                if (prop == "D")
                {
                    continue;
                }
                SaleCalc.RecalcExisting(co, doms[0], doms[1], row);
                MarkOpen(doms, i, prop);
            }
        }

        // 汇率重算改了金额。未改行的 editprop 仍是空，U8 不会保存，所以标成 M。新增行保持 A。
        static void MarkOpen(object[] doms, int index, string prop)
        {
            object row = At(doms[1], index);
            if (prop == "A")
            {
                DomRows.Set(doms[1], row, "editprop", "A");
                return;
            }
            DomRows.Set(doms[1], row, "editprop", "M");
        }
    }
}
