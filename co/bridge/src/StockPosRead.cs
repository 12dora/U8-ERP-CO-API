using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // vouchers/load 的库存单据：有货位记录（InvPosition）的行并入 positions，一个货位一条；没有记录的行不带这个键。
    // 键沿用 InvPosition 的列名（小写），字段权限遮蔽按列名生效。记录来自组件读出的货位 DOM。
    internal static class StockPosRead
    {
        internal const string Key = "positions";

        // 取自明细行的列。
        internal static readonly string[] LineColumns = new string[]
        {
            "cbatch", "cfree1", "cfree2", "cfree3", "cfree4", "cfree5", "cfree6",
            "cfree7", "cfree8", "cfree9", "cfree10"
        };
        // cposcode、iquantity 总是给出，其余为空时省略。
        static readonly string[] Columns = Join(new string[] { "cposcode", "iquantity", "inum" }, LineColumns);
        const int Required = 2;

        static string[] Join(string[] a, string[] b)
        {
            List<string> all = new List<string>(a);
            all.AddRange(b);
            return all.ToArray();
        }

        // records 按 RdsID 分到 lines（行主键列名 lineKey，不分大小写）。
        internal static void Attach(IList lines, List<Dictionary<string, object>> records, string lineKey)
        {
            Dictionary<int, List<object>> byLine = new Dictionary<int, List<object>>();
            for (int i = 0; records != null && i < records.Count; i++)
            {
                int line = CoRows.AsId(CoRows.Col(records[i], "rdsid"));
                if (line <= 0)
                {
                    continue;
                }
                List<object> list;
                if (!byLine.TryGetValue(line, out list))
                {
                    list = new List<object>();
                    byLine[line] = list;
                }
                list.Add(Item(records[i]));
            }
            for (int i = 0; lines != null && i < lines.Count; i++)
            {
                Dictionary<string, object> row = lines[i] as Dictionary<string, object>;
                List<object> found;
                if (row != null && byLine.TryGetValue(CoRows.AsId(CoRows.Col(row, lineKey)), out found))
                {
                    row[Key] = found;
                }
            }
        }

        static Dictionary<string, object> Item(Dictionary<string, object> record)
        {
            Dictionary<string, object> item = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int i = 0; i < Columns.Length; i++)
            {
                string value = CoRows.Col(record, Columns[i]);
                if (i < Required || value.Length > 0)
                {
                    item[Columns[i]] = value;
                }
            }
            return item;
        }
    }
}
