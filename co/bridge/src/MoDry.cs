using System.Collections.Generic;

namespace U8Co
{
    // 生产订单写预演（校验模式）：U8 的组件自己提交，桥查完闸门、U8 检查完赋值后在保存前停（DryRun.Stop），
    // detail.input 带上规整后的请求（新增：行；修改：要改的行、是否有改动、替代料是否要换）。
    internal static class MoDry
    {
        public static void CreateInput(MoCreateAsk ask)
        {
            if (!DryRun.Active)
            {
                return;
            }
            List<object> lines = new List<object>();
            for (int i = 0; i < ask.Lines.Count; i++)
            {
                MoLine one = ask.Lines[i];
                Dictionary<string, object> line = new Dictionary<string, object>();
                line["sort_seq"] = one.Seq;
                line["inv_code"] = one.InvCode;
                line["qty"] = one.Qty;
                line["start_date"] = one.Start;
                line["due_date"] = one.Due;
                line["mo_class"] = one.MoClass;
                line["mo_type"] = one.MoType;
                line["dept_code"] = one.Dept;
                line["wh_code"] = one.Wh;
                line["remark"] = one.Remark;
                Cells(line, one.Cells);
                if (one.Comps.Count > 0)
                {
                    line[MoCompReq.Key] = Comps(one.Comps);
                }
                lines.Add(line);
            }
            Dictionary<string, object> input = new Dictionary<string, object>();
            input["code"] = ask.Code;
            Cells(input, ask.Cells);
            input["lines"] = lines;
            DryRun.Set("input", input);
        }

        static List<object> Comps(List<MoCompLine> comps)
        {
            List<object> items = new List<object>();
            foreach (MoCompLine comp in comps)
            {
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["sort_seq"] = comp.Seq;
                item["inv_code"] = comp.InvCode;
                if (comp.Qty > 0m)
                {
                    item["qty"] = comp.Qty;
                }
                Cells(item, comp.Cells);
                items.Add(item);
            }
            return items;
        }

        static void Cells(Dictionary<string, object> into, MoCells cells)
        {
            foreach (KeyValuePair<MoField, object> cell in cells.Items)
            {
                into[cell.Key.Key] = cell.Value;
            }
        }

        public static void UpdateInput(MoPlan plan)
        {
            if (!DryRun.Active)
            {
                return;
            }
            List<object> lines = new List<object>();
            for (int i = 0; i < plan.Lines.Count; i++)
            {
                MoTarget one = plan.Lines[i];
                if (!one.Touched)
                {
                    continue;
                }
                Dictionary<string, object> line = new Dictionary<string, object>();
                line["line_id"] = one.Row.MoDId;
                line["sort_seq"] = one.Row.SortSeq;
                line["inv_code"] = one.Row.InvCode;
                line["qty"] = one.Qty;
                line["deleted"] = one.Deleted;
                line["qty_changed"] = one.QtyChanged;
                line["start_date"] = one.Start;
                line["due_date"] = one.Due;
                line["mo_type"] = one.MoType;
                line["dept_code"] = one.Dept;
                line["wh_code"] = one.Wh;
                line["remark"] = one.Remark;
                lines.Add(line);
            }
            Dictionary<string, object> input = new Dictionary<string, object>();
            input["changed"] = plan.Changed;
            input["substitutes_changed"] = plan.SubsChanged;
            input["lines"] = lines;
            input["added"] = plan.Added.ConvertAll<object>(delegate(MoLine line) { return line.Seq; });
            foreach (MoField f in plan.HeadChanges)
            {
                input[f.Key] = plan.HeadDefines[f.Key];
            }
            DryRun.Set("input", input);
        }
    }
}
