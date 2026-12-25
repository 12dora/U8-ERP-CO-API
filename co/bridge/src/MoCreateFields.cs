using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 生产订单新增里原样交给 U8（MOrderAdd 扩展实体）的可选字段：请求字段名、实体字段名、表列名、类型和长度只在这里登记。
    // 表头（mom_order）define1–define16；行（mom_orderdetail）和子件（mom_moallocate）各一份，自由项、自定义项、辅计量两边相同。
    // 给了才送；没给的由 U8 取缺省值。类型：t 文本、i 整数、q 数量（大于 0、最多 6 位小数）、r 损耗率、f 数、d 日期、dt 日期时间。
    internal static class MoCreateFields
    {
        internal static readonly MoField[] Head = BuildHead();
        internal static readonly MoField[] Line = BuildLine();
        internal static readonly MoField[] Comp = BuildComp();

        static MoField[] BuildHead()
        {
            List<MoField> all = new List<MoField>();
            string[] kinds = new string[]
            {
                "t20", "t20", "t20", "dt", "i", "dt", "f", "t4", "t8", "t60", "t120", "t120", "t120", "t120", "i", "f"
            };
            for (int i = 0; i < kinds.Length; i++)
            {
                all.Add(Define(i + 1, kinds[i], ""));
            }
            return all.ToArray();
        }

        static MoField[] BuildLine()
        {
            List<MoField> all = new List<MoField>();
            all.Add(MoField.Of("mo_lot", "DMoLotCode", "MoLotCode", "t60"));
            all.Add(MoField.Of("reason_code", "DReasonCode", "ReasonCode", "t10"));
            all.Add(MoField.Of("supply_wh_code", "DSupplyWhCode", "SupplyWhCode", "t10"));
            all.Add(MoField.Of("order_type", "DOrderType", "OrderType", "i").Range(1, 8));
            all.Add(MoField.Of("order_code", "DOrderCode", "OrderCode", "t30"));
            all.Add(MoField.Of("order_line", "DOrderSeq", "OrderSeq", "i").Range(1, int.MaxValue));
            all.Add(MoField.Of("bom_version", "DBomVersion", "", "i").Range(1, int.MaxValue));
            all.Add(MoField.Of("bom_ident", "DBomIdentCode", "", "t20"));
            Common(all);
            return all.ToArray();
        }

        static MoField[] BuildComp()
        {
            List<MoField> all = new List<MoField>();
            all.Add(MoField.Of("base_qty_n", "DBaseQtyN", "BaseQtyN", "q"));
            all.Add(MoField.Of("base_qty_d", "DBaseQtyD", "BaseQtyD", "q"));
            all.Add(MoField.Of("comp_scrap", "DCompScrap", "CompScrap", "r"));
            all.Add(MoField.Of("fv_flag", "DFVFlag", "FVFlag", "i").Range(0, 1));
            all.Add(MoField.Of("product_type", "DProductType", "ProductType", "i").Range(1, 3));
            all.Add(MoField.Of("wip_type", "DWIPType", "WIPType", "i").Range(1, 4));
            all.Add(MoField.Of("wh_code", "DWhCode", "WhCode", "t10"));
            all.Add(MoField.Of("remark", "DRemark", "Remark", "t255"));
            all.Add(MoField.Of("start_dem_date", "DStartDemDate", "StartDemDate", "d"));
            Common(all);
            return all.ToArray();
        }

        static void Common(List<MoField> all)
        {
            all.Add(MoField.Of("aux_unit_code", "DAuxUnitCode", "AuxUnitCode", "t35"));
            all.Add(MoField.Of("change_rate", "DChangeRate", "ChangeRate", "q"));
            all.Add(MoField.Of("aux_qty", "DAuxQty", "AuxQty", "q"));
            for (int i = 1; i <= 10; i++)
            {
                string n = BomReq.Num(i);
                all.Add(MoField.Of("free" + n, "DInvFree_" + n, "Free" + n, "t20"));
            }
            for (int i = 0; i < SubstituteRows.Defines.Length; i++)
            {
                int n = int.Parse(SubstituteRows.Defines[i][0], CultureInfo.InvariantCulture);
                string type = SubstituteRows.Defines[i][1];
                string kind = type == "s" ? (n < 28 ? "t60" : "t120") : type == "d" ? "dt" : type;
                all.Add(Define(n, kind, "D"));
            }
        }

        static MoField Define(int n, string kind, string prefix)
        {
            string no = BomReq.Num(n);
            return MoField.Of("define" + no, prefix + "Define_" + no, "Define" + no, kind);
        }

        internal static string[] Names(MoField[] fields)
        {
            return Array.ConvertAll<MoField, string>(fields, delegate(MoField f) { return f.Key; });
        }

        // 给了的字段按登记顺序解析；null 不算给，文本去首尾空白后为空也不算给（U8 不写空值）。
        internal static MoCells Read(Dictionary<string, object> map, MoField[] fields)
        {
            MoCells cells = new MoCells();
            for (int i = 0; i < fields.Length; i++)
            {
                object value = MfgReq.Raw(map, fields[i].Key);
                object cell = value == null ? null : Cell(map, fields[i], value);
                if (cell != null)
                {
                    cells.Add(fields[i], cell);
                }
            }
            return cells;
        }

        static object Cell(Dictionary<string, object> map, MoField f, object value)
        {
            switch (f.Kind)
            {
                case "i":
                    return BomReq.Int(value, f.Key, f.Min, f.Max);
                case "q":
                    return BomReq.Qty(value, f.Key);
                case "r":
                    return MoCompReq.Rate(value, f.Key);
                case "f":
                    return SubstituteReq.Float(value, f.Key);
                case "d":
                    return BomReq.Date(map, f.Key);
                case "dt":
                    return SubstituteReq.DateTimeCell(map, f.Key);
            }
            string text = BomReq.Str(map, f.Key, f.Max, false);
            return text.Length == 0 ? null : text;
        }
    }

    internal sealed class MoField
    {
        public string Key;
        public string Item;
        // 对应的表列；空串表示没有同名列（找回时核对不了）。
        public string Column;
        public string Kind;
        public int Min = int.MinValue;
        // 文本为最大长度，整数为最大值。
        public int Max = int.MaxValue;

        public bool IsText
        {
            get { return Kind == "t"; }
        }

        public bool IsDate
        {
            get { return Kind == "d" || Kind == "dt"; }
        }

        internal static MoField Of(string key, string item, string column, string kind)
        {
            MoField f = new MoField();
            f.Key = key;
            f.Item = item;
            f.Column = column;
            bool text = kind[0] == 't';
            f.Kind = text ? "t" : kind;
            f.Max = text ? int.Parse(kind.Substring(1), CultureInfo.InvariantCulture) : int.MaxValue;
            return f;
        }

        internal MoField Range(int min, int max)
        {
            Min = min;
            Max = max;
            return this;
        }
    }

    // 一行（或表头、子件）给了的可选字段，按登记顺序。
    internal sealed class MoCells
    {
        public readonly List<KeyValuePair<MoField, object>> Items = new List<KeyValuePair<MoField, object>>();

        public void Add(MoField field, object value)
        {
            Items.Add(new KeyValuePair<MoField, object>(field, value));
        }

        public object Get(string key)
        {
            for (int i = 0; i < Items.Count; i++)
            {
                if (Items[i].Key.Key == key)
                {
                    return Items[i].Value;
                }
            }
            return null;
        }

        public bool Has(string key)
        {
            return Get(key) != null;
        }

        public string Text(string key)
        {
            return Get(key) as string ?? "";
        }
    }
}
