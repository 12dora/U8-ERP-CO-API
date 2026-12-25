using System;
using System.Collections.Generic;

namespace U8Co
{
    // 项目档案可写的列：固定的项目名称、是否结算、所属分类，加上项目结构（fitemstructure，iSubItem=0）里定义的额外栏目。
    // 额外栏目的字段名就是列名（与 archives/get 返回的一致），类型按表列（ArcColType）。新增、修改、回读都只认这里给出的单元。
    internal static class ArcProjectCols
    {
        // 额外栏目：结构里的主表栏目减去固定列。
        const string Source = "fitemstructure s JOIN sys.columns c ON c.object_id = OBJECT_ID(?, N'U') AND c.name = s.cfield_name"
            + " WHERE s.citem_class = ? AND ISNULL(s.iSubItem, 0) = 0 AND c.is_identity = 0 AND c.is_computed = 0"
            + " AND c.system_type_id <> 189"
            + " AND s.cfield_name NOT IN (N'I_id', N'citemcode', N'citemname', N'bclose', N'citemccode', N'iotherused')";
        const int MaxColumns = 500;

        // 调用方给出的字段 → 要写的单元（已校验）。table 是 ArcProjectSql.LockClass 返回的表名。
        internal static List<ArcProjectCell> Resolve(object conn, string table, ArcReq req)
        {
            Dictionary<string, ArcColDef> extra = null;
            List<ArcProjectCell> cells = new List<ArcProjectCell>();
            IList<string> tags = req.Fields.Tags;
            for (int i = 0; i < tags.Count; i++)
            {
                string value = req.Fields.Get(tags[i]);
                string column = req.Map.Column(tags[i]);
                if (column != null)
                {
                    cells.Add(Fixed(column, column == "bclose" ? (value == "1" ? "1" : "0") : value));
                    continue;
                }
                extra = extra ?? Extra(conn, table);
                ArcColDef def;
                if (!extra.TryGetValue(tags[i], out def))
                {
                    string path = FieldPath.Join("fields", tags[i]);
                    throw ArcReq.Bad("该项目大类没有可写的栏目 " + tags[i], path);
                }
                cells.Add(Cell(def, ArcColType.Parse(def, value)));
            }
            return cells;
        }

        // 固定列按文本或布尔写入，长度在登录前已核对（ArcProjectWrite.Check）。
        internal static ArcProjectCell Fixed(string column, string value)
        {
            ArcColDef def = new ArcColDef();
            def.Col = new ArcCusCol();
            def.Col.Column = column;
            def.Col.Kind = column == "bclose" ? ArcCusCol.KBit : ArcCusCol.KText;
            return Cell(def, value);
        }

        internal static ArcProjectCell Cell(ArcColDef def, string value)
        {
            ArcProjectCell cell = new ArcProjectCell();
            cell.Def = def;
            cell.Value = value;
            return cell;
        }

        internal static bool Has(List<ArcProjectCell> cells, string column)
        {
            for (int i = 0; i < cells.Count; i++)
            {
                if (cells[i].Value != null && string.Equals(cells[i].Def.Col.Column, column, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        // 按列名（不分大小写）索引；类型不支持的栏目不在其中。
        static Dictionary<string, ArcColDef> Extra(object conn, string table)
        {
            string sql = string.Format(System.Globalization.CultureInfo.InvariantCulture, ArcColType.Select, Source);
            string cls = table.Substring("fitemss".Length);
            List<Dictionary<string, object>> rows = Rows.Query(conn, sql, new object[] { "dbo." + table, cls }, MaxColumns);
            Dictionary<string, ArcColDef> extra = new Dictionary<string, ArcColDef>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rows.Count; i++)
            {
                string column = CoRows.Col(rows[i], "col");
                ArcColDef def = ArcColType.Of(rows[i], column);
                if (def != null)
                {
                    extra[column] = def;
                }
            }
            return extra;
        }
    }

    // 一个要写的列和值；Value 为 null 写 NULL。
    internal sealed class ArcProjectCell
    {
        public ArcColDef Def;
        public string Value;
    }
}
