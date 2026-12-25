using System;
using System.Collections.Generic;

namespace U8Co
{
    // 物料清单里母件、子件、替代料的自由项（bas_part.Free1–Free10）：键 free1…free10，没有的为空串。
    // U8 用「存货编码 + 十个自由项」认物料（PartIdHelper），所以查物料、送 U8、比对和判断重复都按两者合起来算。
    internal static class BomFree
    {
        public const int Count = 10;
        internal const int TextMax = 20;

        internal static string[] None()
        {
            string[] free = new string[Count];
            for (int i = 0; i < Count; i++)
            {
                free[i] = "";
            }
            return free;
        }

        internal static string[] Names()
        {
            string[] names = new string[Count];
            for (int i = 0; i < Count; i++)
            {
                names[i] = "free" + BomReq.Num(i + 1);
            }
            return names;
        }

        internal static bool Owns(string key)
        {
            return Array.IndexOf(Names(), key) >= 0;
        }

        // 查询列：, nullif(<别名>.Free1,N'') as free1 …
        internal static string Cols(string alias)
        {
            string text = "";
            for (int i = 1; i <= Count; i++)
            {
                text += ", nullif(" + alias + ".Free" + BomReq.Num(i) + ",N'') as free" + BomReq.Num(i);
            }
            return text;
        }

        // 物料条件：十个 ? 依次是 free1…free10。
        internal static string Where(string alias)
        {
            string text = "";
            for (int i = 1; i <= Count; i++)
            {
                text += (i == 1 ? "" : " and ") + "isnull(" + alias + ".Free" + BomReq.Num(i) + ",N'')=?";
            }
            return text;
        }

        // 查询行或替代料对象上的自由项。
        internal static string[] Of(Dictionary<string, object> row)
        {
            string[] names = Names();
            string[] free = None();
            for (int i = 0; i < Count; i++)
            {
                free[i] = CoRows.Col(row, names[i]).Trim();
            }
            return free;
        }

        // 有值的写进对外的对象，没有的不加键。
        internal static void Out(string[] free, Dictionary<string, object> item)
        {
            string[] names = Names();
            for (int i = 0; i < Count; i++)
            {
                if (free[i].Length > 0)
                {
                    item[names[i]] = free[i];
                }
            }
        }

        // 请求对象（字段名不分大小写）上的自由项。
        internal static string[] Parse(Dictionary<string, object> map)
        {
            string[] names = Names();
            string[] free = None();
            for (int i = 0; i < Count; i++)
            {
                free[i] = BomReq.Str(map, names[i], TextMax, false);
            }
            return free;
        }

        internal static bool Any(string[] free)
        {
            return Array.Exists(free, delegate(string text) { return text.Length > 0; });
        }

        // 物料的比较键：不带自由项时就是存货编码，带时接上十个值。比较时不分大小写。
        internal static string Key(string inv, string[] free)
        {
            string code = (inv ?? "").Trim();
            return Any(free) ? code + "\t" + string.Join("\t", free) : code;
        }

        internal static bool Same(string inv, string[] free, string otherInv, string[] otherFree)
        {
            return string.Equals(Key(inv, free), Key(otherInv, otherFree), StringComparison.OrdinalIgnoreCase);
        }

        // 报错用：存货编码，带自由项时附上值。
        internal static string Label(string inv, string[] free)
        {
            return Any(free) ? inv + "（自由项 " + string.Join("、", Array.FindAll(free,
                delegate(string text) { return text.Length > 0; })) + "）" : inv;
        }
    }
}
