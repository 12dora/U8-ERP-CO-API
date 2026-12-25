using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 生产订单新增里原样交给 U8（MOrderAdd 扩展实体）的可选字段：请求字段名、实体字段名、表列名、类型和长度只在这里登记。
    // 表头（mom_order）define1–define16；行（mom_orderdetail）和子件（mom_moallocate）各一份，自由项、自定义项、辅计量两边相同。
    // 修改（MoUpdateReq、MoCompReq）收其中一部分：Head、LineDefines、CompEdit。
    // 给了才送；没给的由 U8 取缺省值。类型：t 文本、i 整数、q 数量（大于 0、最多 6 位小数）、r 损耗率、f 数、d 日期、dt 日期时间。
    internal static class MoCreateFields
    {
        internal static readonly MoField[] Head = BuildHead();
        internal static readonly MoField[] Line = BuildLine();
        internal static readonly MoField[] Comp = BuildComp();
        // 修改订单行时收的自定义项 define22–define37。
        internal static readonly MoField[] LineDefines = Array.FindAll<MoField>(Line, delegate(MoField f)
        {
            return f.Key.StartsWith("define", StringComparison.Ordinal);
        });
        // 修改子件（MoCompReq）时按登记表收的字段：批号、辅计量、自由项。
        internal static readonly MoField[] CompEdit = Array.FindAll<MoField>(Comp, delegate(MoField f)
        {
            return f.IsFree || Array.IndexOf(new string[] { "lot_no", "aux_unit_code", "change_rate", "aux_qty" }, f.Key) >= 0;
        });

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
            all.Add(MoField.Of("mrp_qty", "DMrpQty", "MrpQty", "q"));
            all.Add(MoField.Of("lead_time", "DLeadTime", "LeadTime", "i").Range(0, int.MaxValue));
            // U8 的订单行供应类型没有 4（虚拟件）；5 是按物料清单，也是缺省值。
            all.Add(MoField.Of("wip_type", "DWIPType", "WIPType", "i").Range(1, 5).Except(4));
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
            all.Add(MoField.Of("lot_no", "DLotNo", "LotNo", "t60"));
            all.Add(MoField.Of("remark", "DRemark", "Remark", "t255"));
            all.Add(MoField.Of("start_dem_date", "DStartDemDate", "StartDemDate", "d"));
            Common(all);
            return all.ToArray();
        }

        static void Common(List<MoField> all)
        {
            all.Add(MoField.Of("factory_code", "DFactoryCode", "FactoryCode", "t50"));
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

        // 登记字段的 select 列表（以逗号开头，别名是列名），文本形状与 MoField.Canon 一致。
        internal static string Columns(string table, MoField[] fields)
        {
            StringBuilder sql = new StringBuilder();
            foreach (MoField f in fields)
            {
                if (f.Column.Length > 0)
                {
                    string col = table + "." + f.Column;
                    sql.Append(", ").Append(f.IsDate ? "convert(varchar(23), " + col + ", 121)"
                        : f.Kind == "f" ? "convert(varchar(30), " + col + ", 3)" : "convert(nvarchar(255), " + col + ")")
                        .Append(" as ").Append(f.Column);
                }
            }
            return sql.ToString();
        }

        // 两组值（字段名 → 文本，缺的算空）里不相同的字段。
        internal static List<MoField> Changed(MoField[] fields, Dictionary<string, string> old, Dictionary<string, string> now)
        {
            List<MoField> all = new List<MoField>();
            foreach (MoField f in fields)
            {
                string a;
                string b;
                old.TryGetValue(f.Key, out a);
                now.TryGetValue(f.Key, out b);
                if (f.Canon(a) != f.Canon(b))
                {
                    all.Add(f);
                }
            }
            return all;
        }

        // 查询结果的一行里登记字段的文本（列由 Columns 选出）。
        internal static Dictionary<string, string> Texts(Dictionary<string, object> row, MoField[] fields)
        {
            Dictionary<string, string> all = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (MoField f in fields)
            {
                all[f.Key] = CoRows.Col(row, f.Column);
            }
            return all;
        }

        // 新增：给了的字段按登记顺序解析；null 不算给，文本去首尾空白后为空也不算给（U8 不写空值）。
        internal static MoCells Read(Dictionary<string, object> map, MoField[] fields)
        {
            return Read(map, fields, false);
        }

        // clear（修改用）：空串算给了，表示清空；数量类（q）不能清空。
        internal static MoCells Read(Dictionary<string, object> map, MoField[] fields, bool clear)
        {
            MoCells cells = new MoCells();
            for (int i = 0; i < fields.Length; i++)
            {
                object value = MfgReq.Raw(map, fields[i].Key);
                string text = value as string;
                bool empty = clear && fields[i].Kind != "q" && text != null && text.Trim().Length == 0;
                object cell = value == null ? null : empty ? "" : Cell(map, fields[i], value);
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
                    return f.Allowed(BomReq.Int(value, f.Key, f.Min, f.Max));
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

        // 范围内不收的整数。
        int? _except;

        public bool IsFree
        {
            get { return Key.StartsWith("free", StringComparison.Ordinal); }
        }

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

        internal MoField Except(int value)
        {
            _except = value;
            return this;
        }

        internal int Allowed(int value)
        {
            if (_except == value)
            {
                throw BridgeException.BadField(Key, Key + " 不能是 " + BomReq.Num(value));
            }
            return value;
        }

        // 比较用：库里读出的文本（MoCreateFields.Columns）和请求里解析出的值统一成同一形状，空串表示空值。
        // 数按值，日期按 style 121（只有日期的补零点），文本、整数按原文。
        internal string Canon(object value)
        {
            string text = Convert.ToString(value, CultureInfo.InvariantCulture);
            if (text.Length == 0)
            {
                return "";
            }
            if (IsDate)
            {
                return text.Length == 10 ? text + " 00:00:00.000" : text;
            }
            string number = Kind == "f" ? "f" : Kind == "q" || Kind == "r" ? "n" : "";
            return number.Length == 0 ? text : MoSubs.Canon(text, number);
        }

        // 写进 U8 业务对象的值：日期、数、整数带类型，空串表示清空。
        internal object Typed(string text)
        {
            if (text.Length == 0 || IsText)
            {
                return text;
            }
            if (IsDate)
            {
                return DateTime.Parse(text, CultureInfo.InvariantCulture);
            }
            if (Kind == "i")
            {
                return int.Parse(text, CultureInfo.InvariantCulture);
            }
            return double.Parse(text, CultureInfo.InvariantCulture);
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

        // 字段名 → 文本，空串表示清空。
        public Dictionary<string, string> Texts()
        {
            Dictionary<string, string> all = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<MoField, object> cell in Items)
            {
                all[cell.Key.Key] = Convert.ToString(cell.Value, CultureInfo.InvariantCulture);
            }
            return all;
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
