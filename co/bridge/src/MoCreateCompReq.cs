using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // 生产订单新增行上的 components（子件）：字段名与修改时的 components（MoCompReq）相同，没有 op、allocate_id。
    // 每项 inv_code 必填，数量给 qty，或给 base_qty_n / base_qty_d 由 U8 计算（两种都给时子件数量以 qty 为准）；
    // 只给 qty 时用量为 qty / 行数量（固定用量为 qty / 1）。给了 aux_unit_code 时 U8 会重算数量，不收 qty。
    // sort_seq 缺省按 10、20… 排。其余字段见 MoCreateFields.Comp。
    // 订单里只要有一行给了子件，U8 对整张订单都不展开物料清单。
    internal static class MoCreateCompReq
    {
        const int SeqMax = 99999;
        const int SeqStep = 10;
        // MoCreateFields.Comp 里 start_dem_date 的位置：没给时取行的开工日期（同 U8 展开物料清单）。
        static readonly int StartDem = Array.IndexOf(MoCreateFields.Names(MoCreateFields.Comp), "start_dem_date");
        const string AuxText = "给了 aux_unit_code 时 U8 按用量和损耗率（或 aux_qty × 换算率）计算子件数量，不收 qty，请给 base_qty_n、base_qty_d";
        public const string MixText = "订单里有行给了 components 时 U8 不展开其他行的物料清单，标准订单行也须给 components，或分成两张订单";

        internal static string[] ItemNames()
        {
            List<string> all = new List<string>(new string[] { "inv_code", "qty", "sort_seq" });
            all.AddRange(MoCreateFields.Names(MoCreateFields.Comp));
            return all.ToArray();
        }

        internal static List<MoCompLine> Parse(object value, MoLine line)
        {
            IList items = value as IList;
            if (items == null)
            {
                throw BridgeException.BadField(MoCompReq.Key, "components 必须是数组");
            }
            if (items.Count == 0 || items.Count > MoCompReq.CompsMax)
            {
                throw BridgeException.BadField(MoCompReq.Key, "components 必须是 1 到 " + BomReq.Num(MoCompReq.CompsMax) + " 项");
            }
            List<MoCompLine> list = new List<MoCompLine>();
            HashSet<int> seqs = new HashSet<int>();
            for (int i = 0; i < items.Count; i++)
            {
                try
                {
                    MoCompLine comp = Item(items[i] as Dictionary<string, object>, line, i);
                    if (!seqs.Add(comp.Seq))
                    {
                        throw BridgeException.BadField("sort_seq", "sort_seq 重复：" + BomReq.Num(comp.Seq));
                    }
                    list.Add(comp);
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, MoCompReq.Key, i);
                }
            }
            return list;
        }

        static MoCompLine Item(Dictionary<string, object> item, MoLine line, int index)
        {
            if (item == null)
            {
                throw new BridgeException(400, "bad_request", "components 的每一项必须是对象");
            }
            BomReq.Only(item, ItemNames());
            MoCompLine comp = new MoCompLine();
            comp.InvCode = BomReq.Str(item, "inv_code", 60, true);
            object seq = MfgReq.Raw(item, "sort_seq");
            comp.Seq = seq == null ? (index + 1) * SeqStep : BomReq.Int(seq, "sort_seq", 1, SeqMax);
            comp.Cells = MoCreateFields.Read(item, MoCreateFields.Comp);
            object qty = MfgReq.Raw(item, "qty");
            comp.Qty = qty == null ? 0m : BomReq.Qty(qty, "qty");
            MoCreateReq.CheckAux(comp.Cells);
            if (comp.Qty > 0m && comp.Cells.Has("aux_unit_code"))
            {
                throw BridgeException.BadField("qty", AuxText);
            }
            Usage(comp, line);
            if (!comp.Cells.Has("start_dem_date"))
            {
                comp.Cells.Add(MoCreateFields.Comp[StartDem], line.Start);
            }
            return comp;
        }

        // 用量：分子、分母要么都给，要么都不给（此时按 qty 推算，不做除法）。
        static void Usage(MoCompLine comp, MoLine line)
        {
            bool n = comp.Cells.Has("base_qty_n");
            if (n != comp.Cells.Has("base_qty_d"))
            {
                throw BridgeException.BadField(n ? "base_qty_d" : "base_qty_n", "base_qty_n、base_qty_d 要么都给，要么都不给");
            }
            if (n)
            {
                return;
            }
            if (comp.Qty <= 0m)
            {
                throw BridgeException.BadField("qty", "子件须给 qty，或 base_qty_n 和 base_qty_d");
            }
            bool isFixed = 0.Equals(comp.Cells.Get("fv_flag"));
            MoField[] all = MoCreateFields.Comp;
            comp.Cells.Items.Insert(0, new KeyValuePair<MoField, object>(all[1], isFixed ? 1m : line.Qty));
            comp.Cells.Items.Insert(0, new KeyValuePair<MoField, object>(all[0], comp.Qty));
        }

        // 有行给了子件时，没给子件的标准订单行会被存成没有用料，指定了物料清单的行同样；这两种都拒绝。
        internal static void CheckMix(MoCreateAsk ask)
        {
            if (!ask.HasComps)
            {
                return;
            }
            for (int i = 0; i < ask.Lines.Count; i++)
            {
                MoLine line = ask.Lines[i];
                bool bom = line.Cells.Has("bom_version") || line.Cells.Has("bom_ident");
                if (line.Comps.Count == 0 && (bom || line.MoClass == MoLine.Standard))
                {
                    throw BridgeException.BadField(FieldPath.Item("lines", i) + "." + MoCompReq.Key, MixText);
                }
            }
        }
    }
}
