using System.Collections.Generic;

namespace U8Co
{
    // 物料清单写预演（校验模式）：BomAdd / BomAuditing / BomUnauditing / BomDelete 由 U8API 自己提交，修改和替代 BOM 的新增由 BomU8 提交，
    // 桥查完闸门后在 BomCom.Run、BomU8.Save 调用 U8 之前停（DryRun.Stop）。detail.input 带上要送给 U8 的规整结果。
    internal static class BomDry
    {
        public static void SaveInput(BomAsk ask, bool update)
        {
            if (!DryRun.Active)
            {
                return;
            }
            List<object> lines = new List<object>();
            for (int i = 0; i < ask.Rows.Count; i++)
            {
                lines.Add(RowOf(ask.Rows[i]));
            }
            Dictionary<string, object> input = new Dictionary<string, object>();
            input["update_by_diff"] = update;
            input["inv_code"] = ask.InvCode;
            BomFree.Out(ask.Free, input);
            if (ask.Type == BomAsk.Alternate)
            {
                input["bom_type"] = ask.Type;
                input["ident_code"] = ask.Ident;
                input["ident_desc"] = ask.IdentDesc;
            }
            else
            {
                input["version"] = ask.Version;
                input["version_desc"] = ask.VersionDesc;
                input["eff_date"] = ask.EffDate;
            }
            input["parent_scrap"] = ask.ParentScrap;
            input["lines"] = lines;
            DryRun.Set("input", input);
        }

        public static void TripleInput(BomKey key)
        {
            if (!DryRun.Active)
            {
                return;
            }
            Dictionary<string, object> input = new Dictionary<string, object>();
            input["part_id"] = key.PartId;
            if (key.Type == BomAsk.Alternate)
            {
                input["bom_type"] = key.Type;
            }
            input[key.Type == BomAsk.Alternate ? "ident_code" : "version"] = key.Code;
            DryRun.Set("input", input);
        }

        static Dictionary<string, object> RowOf(BomRow row)
        {
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["sort_seq"] = row.Seq;
            line["op_seq"] = row.OpSeq;
            line["inv_code"] = row.InvCode;
            BomFree.Out(row.Free, line);
            line["base_qty_n"] = row.QtyN;
            line["base_qty_d"] = row.QtyD;
            line["comp_scrap"] = row.Scrap;
            line["wip_type"] = row.Wip;
            line["wh_code"] = row.Wh;
            line["remark"] = row.Remark;
            line["eff_beg"] = row.EffBeg;
            line["eff_end"] = row.EffEnd;
            line[BomSubs.SubsKey] = Subs(row);
            line[BomSubs.LocsKey] = Locs(row);
            return line;
        }

        // 与请求同形：[{"loc": …}]。
        static List<object> Locs(BomRow row)
        {
            List<object> list = new List<object>();
            for (int i = 0; i < row.Locs.Count; i++)
            {
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["loc"] = row.Locs[i];
                list.Add(item);
            }
            return list;
        }

        static List<object> Subs(BomRow row)
        {
            List<object> list = new List<object>();
            for (int i = 0; i < row.Subs.Count; i++)
            {
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["sequence"] = row.Subs[i].Seq;
                item["inv_code"] = row.Subs[i].InvCode;
                BomFree.Out(row.Subs[i].Free, item);
                item["factor"] = row.Subs[i].Factor;
                item["replace_flag"] = row.Subs[i].Replace == 1;
                item["eff_begin"] = row.Subs[i].EffBeg;
                item["eff_end"] = row.Subs[i].EffEnd;
                list.Add(item);
            }
            return list;
        }
    }
}
