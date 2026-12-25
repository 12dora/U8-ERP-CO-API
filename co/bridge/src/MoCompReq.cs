using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 生产订单修改里的子件增删改（lines[i].components，每项 op = add / update / delete）的登录前校验，字段名不分大小写。
    // 子件按 allocate_id（mom_moallocate.AllocateId）定位：这条路径走 U8 生产订单卡片同一套 BF 保存，没动的子件保留 AllocateId。
    // update：allocate_id 必填，inv_code 可作核对值（与子件当前存货不同 409），另至少改 qty（> 0）、wh_code、comp_scrap、wip_type、
    //         base_qty_n、base_qty_d、remark、start_dem_date、end_dem_date、批号、自由项、辅计量（MoCreateFields.CompEdit）中的一项
    //         （不给的保留）；lot_no、free1–free10、aux_unit_code 送空串表示清空，清空计量单位时件数、换算率一起清空。
    // add：inv_code、qty 必填；sort_seq（缺省为该行子件最大行号 + 10）、wh_code、comp_scrap（0）、wip_type（3 领用）、
    //      base_qty_n / base_qty_d（要么都给，要么都不给；缺省为子件数量 / 行数量）、remark、批号、自由项、辅计量可省。
    // delete：allocate_id 必填，inv_code 可作核对值。
    // 带 components 的行只能有 op（update）、line_id、components；同一请求里不能再改行字段、表头字段或替代料（分两次提交）。
    // wip_type 只收 1–4：5 在 U8 保存时会生成 / 删除集合生产订单，不在本接口范围。
    // 替代料不在这里（allocations 仍按原路径）。
    internal static class MoCompReq
    {
        public const string Key = "components";
        public const int CompsMax = 200;
        public const string MixText = "子件增删改（components）不能与行字段、表头字段、替代料在同一请求中修改，请分两次提交";
        const int SeqMax = 99999;
        static readonly string[] LineKeys = new string[] { "op", "line_id", Key };
        static readonly string[] UpdateKeys = new string[]
        {
            "op", "allocate_id", "inv_code", "qty", "wh_code", "comp_scrap", "wip_type", "base_qty_n", "base_qty_d", "remark",
            "start_dem_date", "end_dem_date"
        };
        static readonly string[] AddKeys = new string[]
        {
            "op", "inv_code", "qty", "sort_seq", "wh_code", "comp_scrap", "wip_type", "base_qty_n", "base_qty_d", "remark"
        };
        static readonly string[] Extra = MoCreateFields.Names(MoCreateFields.CompEdit);
        static readonly string[] DeleteKeys = new string[] { "op", "allocate_id", "inv_code" };

        // meta 用：子件项可写字段（不含 op）。
        internal static string[] ItemNames()
        {
            List<string> all = new List<string>(UpdateKeys);
            all.Remove("op");
            all.Add("sort_seq");
            all.AddRange(Extra);
            return all.ToArray();
        }

        // 带 components 的一行（MoUpdateReq.Line 已查过 op = update、已取 line_id）。
        internal static MoEdit Line(Dictionary<string, object> row, int lineId)
        {
            MoCreateReq.Only(row, LineKeys);
            MoEdit edit = new MoEdit();
            edit.LineId = lineId;
            edit.Comps = Parse(MfgReq.Raw(row, Key));
            return edit;
        }

        internal static List<MoCompEdit> Parse(object value)
        {
            IList items = value as IList;
            if (items == null)
            {
                throw BridgeException.BadField(Key, "components 必须是数组");
            }
            if (items.Count == 0 || items.Count > CompsMax)
            {
                throw BridgeException.BadField(Key, "components 必须是 1 到 " + BomReq.Num(CompsMax) + " 项");
            }
            List<MoCompEdit> list = new List<MoCompEdit>();
            for (int i = 0; i < items.Count; i++)
            {
                try
                {
                    list.Add(Item(items[i]));
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, Key, i);
                }
            }
            return list;
        }

        // 整个请求：带 components 时不能混改，allocate_id 不能重复（跨行也不行）。
        internal static void CheckMix(MoUpdateAsk ask)
        {
            if (!ask.HasComps)
            {
                return;
            }
            if (ask.HasHead || ask.Adds.Count > 0)
            {
                throw new BridgeException(400, "bad_request", MixText);
            }
            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < ask.Edits.Count; i++)
            {
                MoEdit edit = ask.Edits[i];
                if (edit.Comps == null)
                {
                    throw BridgeException.BadField(FieldPath.Item("lines", i), MixText);
                }
                for (int k = 0; k < edit.Comps.Count; k++)
                {
                    int id = edit.Comps[k].AllocateId;
                    if (id > 0 && !seen.Add(id))
                    {
                        throw BridgeException.BadField(FieldPath.Item("lines", i) + "." + Key, "allocate_id 重复：" + BomReq.Num(id));
                    }
                }
            }
        }

        static MoCompEdit Item(object raw)
        {
            Dictionary<string, object> item = raw as Dictionary<string, object>;
            if (item == null)
            {
                throw new BridgeException(400, "bad_request", "components 的每一项必须是对象");
            }
            string op = MfgReq.Raw(item, "op") as string;
            MoCompEdit edit = new MoCompEdit();
            edit.Op = op ?? "";
            if (op == MoCompEdit.Add)
            {
                BomReq.Only(item, With(AddKeys));
                Add(item, edit);
            }
            else if (op == MoCompEdit.Update)
            {
                BomReq.Only(item, With(UpdateKeys));
                edit.AllocateId = Id(item);
                edit.InvCode = Opt(item, "inv_code", 60);
                if (Fields(item, edit) == 0)
                {
                    throw new BridgeException(400, "bad_request", "修改子件至少要改一个字段");
                }
            }
            else if (op == MoCompEdit.Delete)
            {
                BomReq.Only(item, DeleteKeys);
                edit.AllocateId = Id(item);
                edit.InvCode = Opt(item, "inv_code", 60);
            }
            else
            {
                throw BridgeException.BadField("op", "op 只能是 add、update 或 delete");
            }
            return edit;
        }

        static string[] With(string[] keys)
        {
            List<string> all = new List<string>(keys);
            all.AddRange(Extra);
            return all.ToArray();
        }

        // 批号、自由项、辅计量；新增时空串不算给，换算率、件数须带计量单位。
        static int Cells(Dictionary<string, object> item, MoCompEdit edit)
        {
            bool add = edit.Op == MoCompEdit.Add;
            edit.Cells = MoCreateFields.Read(item, MoCreateFields.CompEdit, !add);
            if (add || (edit.Cells.Has("aux_unit_code") && edit.Cells.Text("aux_unit_code").Length == 0))
            {
                MoCreateReq.CheckAux(edit.Cells);
            }
            return edit.Cells.Items.Count;
        }

        static void Add(Dictionary<string, object> item, MoCompEdit edit)
        {
            edit.InvCode = BomReq.Str(item, "inv_code", 60, true);
            if (MfgReq.Raw(item, "qty") == null)
            {
                throw BridgeException.BadField("qty", "缺少字段 qty");
            }
            object seq = MfgReq.Raw(item, "sort_seq");
            if (seq != null)
            {
                edit.SortSeq = BomReq.Int(seq, "sort_seq", 1, SeqMax);
            }
            Fields(item, edit);
            if (edit.HasBaseN != edit.HasBaseD)
            {
                throw BridgeException.BadField(edit.HasBaseN ? "base_qty_d" : "base_qty_n", "base_qty_n、base_qty_d 要么都给，要么都不给");
            }
        }

        // 可改字段：返回给了几项（null 不算）。
        static int Fields(Dictionary<string, object> item, MoCompEdit edit)
        {
            int n = 0;
            if (MfgReq.Raw(item, "qty") != null)
            {
                edit.HasQty = true;
                edit.Qty = BomReq.Qty(MfgReq.Raw(item, "qty"), "qty");
                n++;
            }
            if (MfgReq.Raw(item, "base_qty_n") != null)
            {
                edit.HasBaseN = true;
                edit.BaseN = BomReq.Qty(MfgReq.Raw(item, "base_qty_n"), "base_qty_n");
                n++;
            }
            if (MfgReq.Raw(item, "base_qty_d") != null)
            {
                edit.HasBaseD = true;
                edit.BaseD = BomReq.Qty(MfgReq.Raw(item, "base_qty_d"), "base_qty_d");
                n++;
            }
            return n + Others(item, edit) + Cells(item, edit);
        }

        static int Others(Dictionary<string, object> item, MoCompEdit edit)
        {
            int n = 0;
            if (MfgReq.Raw(item, "comp_scrap") != null)
            {
                edit.HasScrap = true;
                edit.Scrap = Rate(MfgReq.Raw(item, "comp_scrap"), "comp_scrap");
                n++;
            }
            if (MfgReq.Raw(item, "wip_type") != null)
            {
                edit.Wip = BomReq.Int(MfgReq.Raw(item, "wip_type"), "wip_type", 1, 4);
                n++;
            }
            edit.Wh = Opt(item, "wh_code", 10);
            edit.Remark = MfgReq.Raw(item, "remark") == null ? null : BomReq.Str(item, "remark", 255, false);
            Dates(item, edit);
            return n + Given(edit.Wh, edit.Remark, edit.StartDem, edit.EndDem);
        }

        static void Dates(Dictionary<string, object> item, MoCompEdit edit)
        {
            edit.StartDem = MfgReq.Raw(item, "start_dem_date") == null ? null : BomReq.Date(item, "start_dem_date");
            edit.EndDem = MfgReq.Raw(item, "end_dem_date") == null ? null : BomReq.Date(item, "end_dem_date");
            if (edit.StartDem != null && edit.EndDem != null && string.CompareOrdinal(edit.StartDem, edit.EndDem) > 0)
            {
                throw BridgeException.BadField("start_dem_date", "start_dem_date 不能晚于 end_dem_date");
            }
        }

        static int Given(params string[] values)
        {
            int n = 0;
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i] != null)
                {
                    n++;
                }
            }
            return n;
        }

        // 给了就必须是非空字符串；没给返回 null。
        static string Opt(Dictionary<string, object> item, string key, int max)
        {
            return MfgReq.Raw(item, key) == null ? null : BomReq.Str(item, key, max, true);
        }

        static int Id(Dictionary<string, object> item)
        {
            object value = MfgReq.Raw(item, "allocate_id");
            if (value == null)
            {
                throw BridgeException.BadField("allocate_id", "缺少字段 allocate_id");
            }
            return BomReq.Int(value, "allocate_id", 1, int.MaxValue);
        }

        // 损耗率（%）：0 到小于 100，最多 3 位小数（Udt_Rate），同物料清单。
        internal static decimal Rate(object value, string key)
        {
            decimal rate;
            if (!Num(value, out rate) || rate < 0m || rate >= 100m)
            {
                throw BridgeException.BadField(key, key + " 必须是 0 到小于 100 的数");
            }
            if (decimal.Round(rate, 3) != rate)
            {
                throw BridgeException.BadField(key, key + " 最多 3 位小数");
            }
            return rate;
        }

        static bool Num(object value, out decimal number)
        {
            number = 0m;
            try
            {
                if (value is int || value is long || value is decimal)
                {
                    number = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                    return true;
                }
                if (value is double && !double.IsNaN((double)value) && !double.IsInfinity((double)value))
                {
                    number = (decimal)(double)value;
                    return true;
                }
            }
            catch (OverflowException)
            {
                return false;
            }
            return false;
        }
    }

    // 一项子件改动。没给的字段：引用为 null、Has* 为 false、Wip / SortSeq 为 0。
    internal sealed class MoCompEdit
    {
        public const string Add = "add";
        public const string Update = "update";
        public const string Delete = "delete";
        public string Op;
        public int AllocateId;
        // add：要新增的存货；update / delete：核对值（null 不核对）。
        public string InvCode;
        public int SortSeq;
        public bool HasQty;
        public decimal Qty;
        public bool HasBaseN;
        public decimal BaseN;
        public bool HasBaseD;
        public decimal BaseD;
        public bool HasScrap;
        public decimal Scrap;
        public int Wip;
        public string Wh;
        public string Remark;
        public string StartDem;
        public string EndDem;
        // 批号、自由项、辅计量（MoCreateFields.CompEdit）里给了的字段；修改时空串表示清空。
        public MoCells Cells = new MoCells();
    }
}
