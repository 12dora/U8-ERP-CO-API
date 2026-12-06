using System;
using System.Collections.Generic;

namespace U8Co
{
    // 自定义项设置里的一项：U8 的项名（UserDef_Base.cItem，如「自定义项1」「扩展自定义项1」「属性1」）和账套设置的名称（UserDef_Lang zh-CN）。
    internal sealed class ViewUdName
    {
        public string Item;
        public string Name;
    }

    // vouchers/view、meta/view 的模板标签按账套的自定义项设置改名（同 U8 客户端）：模板项是自定义项、模板标题还是 U8 的默认标题、
    // 账套给这一项设了名称时，标签用设置的名称；模板标题被改过（不是默认标题）的照用模板标题。
    // 自定义项按 UserDef_Base 的 cDicDbName（=字段名，不分大小写）找，类别看段：表头项「单据头」、表体项「单据体」，批次属性「批次属性」。
    // 默认标题（按账套模板数据归纳）：项名 cItem 本身，或前面加本类别的前缀——单据头「表头」、单据体「表体」、批次属性「批次」「批号」；
    // 「自定义项」也有写作「自定义」的。标题带的前缀指向另一段时（表体里列出的表头自定义项）按前缀所指的类别找。
    // 设置按账套/年度缓存 10 分钟（VoucherViewCache.UserDefs），在模板项缓存之前套用（VoucherViewSql.LoadItems）。
    internal static class ViewUserDef
    {
        internal const string Head = "单据头";
        internal const string Body = "单据体";
        internal const string Batch = "批次属性";
        const string Locale = "zh-CN";
        const int MaxRows = 2000;
        internal const string NameSql = "SELECT b.cClass AS k, b.cItem AS i, b.cDicDbName AS f, l.cItemName AS n FROM UserDef_Base b "
            + "JOIN UserDef_Lang l ON l.cId=b.cID AND l.LocaleID=? WHERE b.cClass IN (?,?,?)";

        // 账套的自定义项名称（类别|字段名 → 设置），acc 为空时不缓存。名称只是附加的展示信息：
        // 查不到（表缺失、无权、出错）时返回空表、沿用模板原标题，且不缓存，下次再试。
        internal static Dictionary<string, ViewUdName> Names(object conn, string acc)
        {
            string key = ViewMetaCache<Dictionary<string, ViewUdName>>.Key(acc, "userdef");
            Dictionary<string, ViewUdName> map = VoucherViewCache.UserDefs.Get(key);
            if (map != null)
            {
                return map;
            }
            try
            {
                map = Load(conn);
            }
            catch (Exception)
            {
                return new Dictionary<string, ViewUdName>(StringComparer.OrdinalIgnoreCase);
            }
            VoucherViewCache.UserDefs.Put(key, map);
            return map;
        }

        static Dictionary<string, ViewUdName> Load(object conn)
        {
            List<Dictionary<string, object>> raw = Rows.Query(conn, NameSql, new object[] { Locale, Head, Body, Batch }, MaxRows);
            List<string[]> rows = new List<string[]>(raw.Count);
            for (int i = 0; i < raw.Count; i++)
            {
                rows.Add(new string[] { CoRows.Col(raw[i], "k"), CoRows.Col(raw[i], "i"), CoRows.Col(raw[i], "f"), CoRows.Col(raw[i], "n") });
            }
            return Map(rows);
        }

        // { cClass, cItem, cDicDbName, cItemName } 行 → 类别|字段名 → 设置；名称、项名或字段名空白的不收，同键只收第一行。纯函数。
        internal static Dictionary<string, ViewUdName> Map(List<string[]> rows)
        {
            Dictionary<string, ViewUdName> map = new Dictionary<string, ViewUdName>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rows.Count; i++)
            {
                string[] row = rows[i];
                if (row == null || row.Length < 4 || Blank(row[1]) || Blank(row[2]) || Blank(row[3]))
                {
                    continue;
                }
                string key = Key(row[0], row[2]);
                if (!map.ContainsKey(key))
                {
                    ViewUdName d = new ViewUdName();
                    d.Item = row[1].Trim();
                    d.Name = row[3].Trim();
                    map[key] = d;
                }
            }
            return map;
        }

        // 新读出的模板项按设置改标签（缓存之前，原地改）。
        internal static void Apply(List<ViewItem> items, Dictionary<string, ViewUdName> names)
        {
            for (int i = 0; i < items.Count; i++)
            {
                items[i].Label = Label(names, items[i].Body, items[i].Name, items[i].Label);
            }
        }

        // 一项的标签：依次按本段的类别、另一段的类别（标题须带那一段的前缀）、批次属性找设置，标题是该项的默认标题时用设置的名称；
        // 都不是返回原标题。纯函数。
        internal static string Label(Dictionary<string, ViewUdName> names, bool body, string field, string caption)
        {
            if (names == null || names.Count == 0 || Blank(field) || Blank(caption))
            {
                return caption;
            }
            string[] classes = Classes(body);
            for (int i = 0; i < classes.Length; i++)
            {
                ViewUdName d;
                if (names.TryGetValue(Key(classes[i], field), out d) && IsDefault(caption, classes[i], d.Item, i != 1))
                {
                    return d.Name;
                }
            }
            return caption;
        }

        // 标题是不是该项的默认标题：本类别前缀 + 项名；bare 时项名本身也算。纯函数。
        internal static bool IsDefault(string caption, string cls, string item, bool bare)
        {
            if (Blank(caption) || Blank(item))
            {
                return false;
            }
            string text = caption.Trim();
            string[] prefixes = Prefixes(cls);
            for (int i = 0; i < prefixes.Length; i++)
            {
                if (Same(text, prefixes[i] + item.Trim()))
                {
                    return true;
                }
            }
            return bare && Same(text, item.Trim());
        }

        static bool Same(string text, string wanted)
        {
            return string.Equals(text, wanted, StringComparison.Ordinal)
                || string.Equals(text, wanted.Replace("自定义项", "自定义"), StringComparison.Ordinal);
        }

        // 找设置的类别顺序：本段、另一段、批次属性。
        static string[] Classes(bool body)
        {
            return body ? new string[] { Body, Head, Batch } : new string[] { Head, Body, Batch };
        }

        static string[] Prefixes(string cls)
        {
            if (cls == Head)
            {
                return new string[] { "表头" };
            }
            return cls == Body ? new string[] { "表体" } : new string[] { "批次", "批号" };
        }

        static string Key(string cls, string field)
        {
            return (cls ?? "").Trim() + "|" + (field ?? "").Trim();
        }

        static bool Blank(string text)
        {
            return text == null || text.Trim().Length == 0;
        }
    }
}
