using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 生产订单子件的替代料（mom_moallocatesub，按 AllocateId 挂在 mom_moallocate 下；PartId 指 bas_part）。
    // 只有优先级 Sequence、替代存货 PartId、替代系数 Factor（不是数量）、生效 / 失效日期、是否替换 ReplaceFlag、Define22–37，没有数量列。
    // vouchers/load 把每个子件的替代料挂在 substitutes 下（Attach）；生产订单修改读快照、回读核对（MoUpdateSubs），写入在 U8 的订单数据集上（MoSubsDs）。
    // 表名、列名是常量；值都走 ADO 参数。读出一律转成文本（NULL 读成 MoUpdateCols.NullMark，文本不去首尾空白），写入时按列的
    // 类型转回去（ValueOf）：日期是 style 121、float 是 style 3 的 17 位有效数字文本，不受会话的语言和日期格式影响。
    // float 另读一份 style 2 的文本（列名加 _t）只用于对外显示。对外形状由 SubstituteRows 统一（与物料清单替代料相同）。
    internal static class MoSubs
    {
        const int Chunk = 100;
        const int RowsMax = 100000;
        // 列名、类型：n 数值，d 日期时间，f float，b bit，i int，s 文本。
        static readonly string[][] Cols = new string[][]
        {
            new string[] { "Factor", "n" }, new string[] { "EffBegDate", "d" }, new string[] { "EffEndDate", "d" },
            new string[] { "ReplaceFlag", "b" },
            new string[] { "Define22", "s" }, new string[] { "Define23", "s" }, new string[] { "Define24", "s" },
            new string[] { "Define25", "s" }, new string[] { "Define26", "f" }, new string[] { "Define27", "f" },
            new string[] { "Define28", "s" }, new string[] { "Define29", "s" }, new string[] { "Define30", "s" },
            new string[] { "Define31", "s" }, new string[] { "Define32", "s" }, new string[] { "Define33", "s" },
            new string[] { "Define34", "i" }, new string[] { "Define35", "i" }, new string[] { "Define36", "d" },
            new string[] { "Define37", "d" }
        };
        public const string Key = "substitutes";
        // float 列的显示文本别名后缀。
        internal const string ShownSuffix = "_t";
        // 字段权限：子件列被拒绝时替代料的对应键一并置空（PermColumnMap 按生产订单绑定到遮蔽范围）。
        // 替代存货对应子件存货 InvCode，自由项对应同号的 Free1–10；表体自定义项按同号对应 Define22–37。系数、日期、是否替换在子件上没有同类列，不遮。
        internal static readonly string[][] MaskAliases = BuildAliases();

        static string[][] BuildAliases()
        {
            List<string[]> list = new List<string[]>();
            list.Add(new string[] { "InvCode", "inv_code" });
            for (int i = 1; i <= BomFree.Count; i++)
            {
                list.Add(new string[] { "Free" + BomReq.Num(i), "free" + BomReq.Num(i) });
            }
            for (int i = 0; i < SubstituteRows.Defines.Length; i++)
            {
                string n = SubstituteRows.Defines[i][0];
                list.Add(new string[] { "Define" + n, "define" + n });
            }
            return list.ToArray();
        }

        // 这些子件的全部替代料（每批 Chunk 个 AllocateId）。
        public static List<MoSubRow> Read(object conn, List<int> allocateIds)
        {
            List<MoSubRow> all = new List<MoSubRow>();
            for (int start = 0; start < allocateIds.Count; start += Chunk)
            {
                int n = Math.Min(Chunk, allocateIds.Count - start);
                object[] args = new object[n];
                for (int i = 0; i < n; i++)
                {
                    args[i] = allocateIds[start + i];
                }
                List<Dictionary<string, object>> rows = Rows.Query(conn, ReadSql(n), args, RowsMax);
                for (int i = 0; i < rows.Count; i++)
                {
                    all.Add(MoSubRow.Of(rows[i]));
                }
            }
            return all;
        }

        internal static string ReadSql(int n)
        {
            StringBuilder sb = new StringBuilder("select convert(varchar(20), s.AllocateId) as AllocateId,"
                + " convert(varchar(10), s.[Sequence]) as Seq, convert(varchar(20), s.PartId) as PartId,"
                + " isnull(p.InvCode, N'') as InvCode" + BomFree.Cols("p"));
            for (int i = 0; i < Cols.Length; i++)
            {
                sb.Append(", ").Append(SelectExpr(Cols[i][0], Cols[i][1])).Append(" as ").Append(Cols[i][0]);
                if (Cols[i][1] == "f")
                {
                    sb.Append(", isnull(convert(varchar(40), s.").Append(Cols[i][0]).Append(", 2), '").Append(MoUpdateCols.NullMark)
                        .Append("') as ").Append(Cols[i][0]).Append(ShownSuffix);
                }
            }
            sb.Append(" from mom_moallocatesub s left join bas_part p on p.PartId=s.PartId where s.AllocateId in (");
            for (int i = 0; i < n; i++)
            {
                sb.Append(i == 0 ? "?" : ",?");
            }
            return sb.Append(") order by s.AllocateId, s.[Sequence], s.PartId").ToString();
        }

        static string SelectExpr(string col, string type)
        {
            if (type == "d")
            {
                return "isnull(convert(varchar(23), s." + col + ", 121), '" + MoUpdateCols.NullMark + "')";
            }
            if (type == "f")
            {
                return "isnull(convert(varchar(30), s." + col + ", 3), '" + MoUpdateCols.NullMark + "')";
            }
            return "isnull(convert(nvarchar(4000), s." + col + "), N'" + MoUpdateCols.NullMark + "')";
        }

        // 原文 → 数据集列的值：NullMark 为 null，其余按列类型转换。
        internal static object ValueOf(string col, string cell)
        {
            if (cell == MoUpdateCols.NullMark)
            {
                return null;
            }
            switch (TypeOf(col))
            {
                case "n":
                    return decimal.Parse(cell, NumberStyles.Number, CultureInfo.InvariantCulture);
                case "d":
                    return DateTime.Parse(cell, CultureInfo.InvariantCulture);
                case "f":
                    return double.Parse(cell, NumberStyles.Float, CultureInfo.InvariantCulture);
                case "b":
                    return cell == "1";
                case "i":
                    return int.Parse(cell, CultureInfo.InvariantCulture);
                default:
                    return cell;
            }
        }

        // ValueOf 的反向：数据集列的值 → 原文（与 Read 读出的同形，按 KeyOf 比较）。
        internal static string CellOf(string col, object value)
        {
            if (value == null || value is DBNull)
            {
                return MoUpdateCols.NullMark;
            }
            switch (TypeOf(col))
            {
                case "d":
                    return Convert.ToDateTime(value, CultureInfo.InvariantCulture).ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
                case "f":
                    return Convert.ToDouble(value, CultureInfo.InvariantCulture).ToString("G17", CultureInfo.InvariantCulture);
                case "b":
                    return Convert.ToBoolean(value, CultureInfo.InvariantCulture) ? "1" : "0";
                default:
                    return Convert.ToString(value, CultureInfo.InvariantCulture);
            }
        }

        static string TypeOf(string col)
        {
            for (int i = 0; i < Cols.Length; i++)
            {
                if (Cols[i][0] == col)
                {
                    return Cols[i][1];
                }
            }
            return "";
        }

        internal static bool IsFloat(string col)
        {
            return TypeOf(col) == "f";
        }

        // 比较用的键：优先级、替代存货、各列原文（NULL 也算一种值）。数值列按值比（系数的小数位、float 的写法不同不算不同）。
        internal static string KeyOf(MoSubRow sub)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(sub.Sequence.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(sub.PartId.ToString(CultureInfo.InvariantCulture));
            for (int i = 0; i < Cols.Length; i++)
            {
                sb.Append('|').Append(Canon(sub.Cell(Cols[i][0]), Cols[i][1]));
            }
            return sb.ToString();
        }

        // n：decimal 去掉末尾的 0；f：double 的 64 位原样（十六进制）。解析不了的保持原文。
        internal static string Canon(string cell, string type)
        {
            if (type == "n")
            {
                decimal d;
                if (decimal.TryParse(cell, NumberStyles.Number, CultureInfo.InvariantCulture, out d))
                {
                    return (d / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);
                }
            }
            if (type == "f")
            {
                double f;
                if (double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out f))
                {
                    return BitConverter.DoubleToInt64Bits(f).ToString("X16", CultureInfo.InvariantCulture);
                }
            }
            return cell;
        }

        // 一组替代料的键，排好序（多重集合比较用）。
        internal static List<string> Keys(List<MoSubRow> subs)
        {
            List<string> keys = new List<string>();
            for (int i = 0; subs != null && i < subs.Count; i++)
            {
                keys.Add(KeyOf(subs[i]));
            }
            keys.Sort(StringComparer.Ordinal);
            return keys;
        }

        internal static bool SameSet(List<MoSubRow> a, List<MoSubRow> b)
        {
            List<string> x = Keys(a);
            List<string> y = Keys(b);
            if (x.Count != y.Count)
            {
                return false;
            }
            for (int i = 0; i < x.Count; i++)
            {
                if (x[i] != y[i])
                {
                    return false;
                }
            }
            return true;
        }

        // AllocateId → 该子件的替代料（顺序同读出）。
        internal static Dictionary<int, List<MoSubRow>> ByAlloc(List<MoSubRow> subs)
        {
            Dictionary<int, List<MoSubRow>> map = new Dictionary<int, List<MoSubRow>>();
            for (int i = 0; i < subs.Count; i++)
            {
                List<MoSubRow> list;
                if (!map.TryGetValue(subs[i].AllocateId, out list))
                {
                    list = new List<MoSubRow>();
                    map[subs[i].AllocateId] = list;
                }
                list.Add(subs[i]);
            }
            return map;
        }

        // vouchers/load：每个子件行（SELECT * FROM mom_moallocate）加 substitutes（没有替代料为空数组）。
        public static void Attach(object conn, List<Dictionary<string, object>> allocs)
        {
            List<int> ids = new List<int>();
            for (int i = 0; i < allocs.Count; i++)
            {
                int id = CoRows.AsId(CoRows.Col(allocs[i], "AllocateId"));
                if (id > 0)
                {
                    ids.Add(id);
                }
            }
            Dictionary<int, List<MoSubRow>> map = ByAlloc(ids.Count == 0 ? new List<MoSubRow>() : Read(conn, ids));
            for (int i = 0; i < allocs.Count; i++)
            {
                List<MoSubRow> subs;
                map.TryGetValue(CoRows.AsId(CoRows.Col(allocs[i], "AllocateId")), out subs);
                List<object> items = new List<object>();
                for (int k = 0; subs != null && k < subs.Count; k++)
                {
                    items.Add(Output(subs[k]));
                }
                allocs[i][Key] = items;
            }
        }

        // 对外的一项（SubstituteRows：与物料清单替代料同一形状）。
        internal static Dictionary<string, object> Output(MoSubRow sub)
        {
            Dictionary<string, object> item = SubstituteRows.Item(sub.Sequence, sub.InvCode, new string[]
            {
                sub.Cell("Factor"), sub.Cell("ReplaceFlag"), sub.Cell("EffBegDate"), sub.Cell("EffEndDate")
            });
            BomFree.Out(sub.Free, item);
            SubstituteRows.AddDefines(item, n => sub.Shown("Define" + n));
            return item;
        }

        internal static string[] Names()
        {
            string[] names = new string[Cols.Length];
            for (int i = 0; i < Cols.Length; i++)
            {
                names[i] = Cols[i][0];
            }
            return names;
        }
    }

    // 一行替代料（原文）。
    internal sealed class MoSubRow
    {
        public int AllocateId;
        public int Sequence;
        public int PartId;
        public string InvCode = "";
        // 物料的自由项（bas_part）。
        public string[] Free = BomFree.None();
        // 列名 → 原文（NULL 为 MoUpdateCols.NullMark；float 列是 style 3 的 17 位文本，另有 <列>_t 的显示文本）。
        public Dictionary<string, string> Cells = new Dictionary<string, string>(StringComparer.Ordinal);

        public static MoSubRow Of(Dictionary<string, object> row)
        {
            MoSubRow sub = new MoSubRow();
            sub.AllocateId = CoRows.AsId(CoRows.Col(row, "AllocateId"));
            sub.Sequence = MoUpdateSql.Int(CoRows.Col(row, "Seq"));
            sub.PartId = CoRows.AsId(CoRows.Col(row, "PartId"));
            sub.InvCode = CoRows.Col(row, "InvCode");
            sub.Free = BomFree.Of(row);
            string[] names = MoSubs.Names();
            for (int i = 0; i < names.Length; i++)
            {
                sub.Cells[names[i]] = Untrimmed(row, names[i]);
                if (MoSubs.IsFloat(names[i]))
                {
                    sub.Cells[names[i] + MoSubs.ShownSuffix] = Untrimmed(row, names[i] + MoSubs.ShownSuffix);
                }
            }
            return sub;
        }

        // 不去首尾空白：文本型自定义项原样写回。
        static string Untrimmed(Dictionary<string, object> row, string name)
        {
            object value;
            return row.TryGetValue(name, out value) ? Values.Text(value) : "";
        }

        // 对外显示的原文：float 列取 style 2 的文本，其余同 Cell。
        public string Shown(string col)
        {
            string value;
            if (MoSubs.IsFloat(col) && Cells.TryGetValue(col + MoSubs.ShownSuffix, out value) && value != null)
            {
                return value;
            }
            return Cell(col);
        }

        public string Cell(string col)
        {
            string value;
            return Cells.TryGetValue(col, out value) && value != null ? value : MoUpdateCols.NullMark;
        }
    }
}
