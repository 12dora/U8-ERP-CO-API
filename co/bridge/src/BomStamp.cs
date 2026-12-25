using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;

namespace U8Co
{
    // 一张物料清单的行版本：表头、母件、子件、子件选项、定位符、替代料每行一条「表|主键|Ufts」。
    // 修改前在读清单之前先取一份（Read），U8 事务内装载后再从数据集取一份（Of），两份不同说明这期间别处增、删、改过，
    // 按旧清单算出的目标不能写（会删掉别人新加的行），409。装载之后、保存之前的改动由 U8 保存时按 Ufts 拒绝。
    // 表和条件同 U8 装载清单的查询（SQLCBom、SQLCStandardBom）；分段损耗不经桥写，不比。
    internal static class BomStamp
    {
        public const string Stale = "物料清单在处理期间已被修改，未保存，请重新读取后再提交";
        const int Cap = 1000000;
        const string OfBom = " join bom_opcomponent c on c.OpComponentId=x.OpComponentId where c.BomId=?";
        // 数据集表名、主键列、取数范围。
        static readonly string[][] Tables = new string[][]
        {
            new string[] { "StandardBom", "BomId", "bom_bom x where x.BomId=?" },
            new string[] { "BomParent", "BomId", "bom_parent x where x.BomId=? and x.SharingPartId=0" },
            new string[] { "BomComponents", "OpComponentId", "bom_opcomponent x where x.BomId=?" },
            new string[] { "ComponentOption", "OptionsId", "bom_opcomponentopt x join bom_opcomponent c on c.OptionsId=x.OptionsId where c.BomId=?" },
            new string[] { "ComponentLocs", "LocationId", "bom_opcomponentloc x" + OfBom },
            new string[] { "ComponentSubstitutes", "ComponentSubId", "bom_opcomponentsub x" + OfBom }
        };

        internal static List<string> Read(object conn, int bomId)
        {
            string[] parts = Array.ConvertAll(Tables, delegate(string[] t)
            {
                return "select '" + t[0] + "|' + convert(varchar(20), x." + t[1] + ") + '|' + convert(varchar(20), convert(bigint, x.Ufts)) as stamp from " + t[2];
            });
            object[] args = Array.ConvertAll<string[], object>(Tables, delegate(string[] t) { return bomId; });
            List<Dictionary<string, object>> rows = Rows.Query(conn, string.Join(" union all ", parts), args, Cap);
            return Sorted(rows.ConvertAll(delegate(Dictionary<string, object> row) { return CoRows.Col(row, "stamp"); }));
        }

        internal static List<string> Of(DataSet ds)
        {
            List<string> all = new List<string>();
            foreach (string[] t in Tables)
            {
                if (!ds.Tables.Contains(t[0]))
                {
                    throw MoU8Refl.Missing(t[0]);
                }
                foreach (DataRow row in ds.Tables[t[0]].Rows)
                {
                    all.Add(t[0] + "|" + Convert.ToString(row[t[1]], CultureInfo.InvariantCulture) + "|" + Number((byte[])row["Ufts"]));
                }
            }
            return Sorted(all);
        }

        internal static void Require(DataSet ds, List<string> before)
        {
            if (string.Join("\n", Of(ds).ToArray()) != string.Join("\n", before.ToArray()))
            {
                throw new BridgeException(409, "state_mismatch", Stale);
            }
        }

        // timestamp 的 8 个字节（高位在前）→ 与 SQL convert(bigint, …) 相同的十进制。
        static string Number(byte[] ufts)
        {
            long value = 0;
            foreach (byte b in ufts)
            {
                value = (value << 8) | b;
            }
            return value.ToString(CultureInfo.InvariantCulture);
        }

        static List<string> Sorted(List<string> all)
        {
            all.Sort(StringComparer.Ordinal);
            return all;
        }
    }
}
