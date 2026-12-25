using System.Collections.Generic;

namespace U8Co
{
    // 把生产订单新增请求填进 MOrderAdd 的扩展实体：表头 → Mom_OrderDetail 行 → Mom_MoAllocate 子件（没给子件就不建，U8 按物料清单展开）。
    internal static class MoCreateFill
    {
        // 建出来的子对象记进 made，由调用方释放。
        public static void Fill(object ext, MoCreateAsk ask, List<object> made)
        {
            object head = New(ext, made);
            if (ask.Code.Length > 0)
            {
                Put(head, "MoCode", ask.Code);
            }
            Cells(head, ask.Cells);
            object body = Sub(head, "Mom_OrderDetail", made);
            for (int i = 0; i < ask.Lines.Count; i++)
            {
                object row = New(body, made);
                Line(row, ask.Lines[i]);
                if (ask.Lines[i].Comps.Count > 0)
                {
                    Comps(Sub(row, "Mom_MoAllocate", made), ask.Lines[i].Comps, made);
                }
            }
        }

        static void Line(object row, MoLine line)
        {
            Put(row, "DSortSeq", line.Seq);
            Put(row, "DMoClass", line.MoClass);
            Put(row, "DInvCode", line.InvCode);
            Put(row, "DQty", line.Qty);
            Put(row, "DStartDate", line.Start);
            Put(row, "DDueDate", line.Due);
            Put(row, "DMDeptCode", line.Dept);
            Optional(row, "DMoTypeCode", line.MoType);
            Optional(row, "DWhCode", line.Wh);
            Optional(row, "DRemark", line.Remark);
            // U8 先看物料清单类型（1 标准按版本、2 替代按标识）再取版本或标识。
            if (line.Cells.Has("bom_version") || line.Cells.Has("bom_ident"))
            {
                Put(row, "DBomType", line.Cells.Has("bom_version") ? 1 : 2);
            }
            Cells(row, line.Cells);
        }

        static void Comps(object body, List<MoCompLine> comps, List<object> made)
        {
            for (int i = 0; i < comps.Count; i++)
            {
                object item = New(body, made);
                Put(item, "DSortSeq", comps[i].Seq);
                Put(item, "DInvCode", comps[i].InvCode);
                if (comps[i].Qty > 0m)
                {
                    Put(item, "DQty", comps[i].Qty);
                }
                object type = comps[i].Cells.Get("product_type");
                if (type != null)
                {
                    Put(item, "DByproductFlag", (int)type > 1 ? 1 : 0);
                }
                Cells(item, comps[i].Cells);
            }
        }

        static void Cells(object item, MoCells cells)
        {
            foreach (KeyValuePair<MoField, object> cell in cells.Items)
            {
                Put(item, cell.Key.Item, cell.Value);
            }
        }

        static object New(object entity, List<object> made)
        {
            return Keep(ComUtil.Call(entity, "NewItem", new object[0]), made);
        }

        static object Sub(object item, string name, List<object> made)
        {
            return Keep(ComUtil.Call(item, "GetSubEntity", new object[] { name }), made);
        }

        static object Keep(object item, List<object> made)
        {
            made.Add(item);
            return item;
        }

        static void Put(object item, string name, object value)
        {
            ComUtil.Call(item, "SetValue", new object[] { name, value });
        }

        static void Optional(object item, string name, string value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                Put(item, name, value);
            }
        }
    }
}
