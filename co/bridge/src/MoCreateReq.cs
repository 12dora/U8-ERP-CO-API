using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 生产订单新增（vouchers/create，type=production_order）的登录前校验。字段名不分大小写。
    // 表头只收 mo_code（省略则 U8 按 MO21 规则自动编号）、remark；「code」在全局禁写名单里，所以单号用 mo_code。
    // 明细 1 到 50 行：inv_code、qty、start_date、due_date、dept_code 必填；mo_class（1 标准，缺省；2 非标准）、mo_type、wh_code、
    // remark、components（子件，MoCreateCompReq）和 MoCreateFields.Line 的字段可省。
    // 表头 remark 是各行备注的缺省（mom_order 没有备注列，备注在行上 DRemark）。行号按下标 +1。
    internal static class MoCreateReq
    {
        public const int LinesMax = 50;
        const decimal QtyMax = 1000000000000m;
        static readonly string[] HeadKeys = Join(new string[] { "mo_code", "remark" }, MoCreateFields.Names(MoCreateFields.Head));
        static readonly string[] LineKeys = Join(new string[]
        {
            "inv_code", "qty", "start_date", "due_date", "mo_class", "mo_type", "dept_code", "wh_code", "remark", MoCompReq.Key
        }, MoCreateFields.Names(MoCreateFields.Line));

        // meta 用：表头、表体可写字段和表体必填字段。
        internal static readonly string[] RequiredLine = new string[]
        {
            "inv_code", "qty", "start_date", "due_date", "dept_code"
        };

        static string[] Join(string[] first, string[] rest)
        {
            List<string> all = new List<string>(first);
            all.AddRange(rest);
            return all.ToArray();
        }

        internal static string[] HeadNames()
        {
            return (string[])HeadKeys.Clone();
        }

        internal static string[] LineNames()
        {
            return (string[])LineKeys.Clone();
        }

        public static MoCreateAsk Parse(Dictionary<string, object> head, object[] lines)
        {
            MoCreateAsk ask = new MoCreateAsk();
            string remark;
            try
            {
                Only(head, HeadKeys);
                ask.Code = Str(head, "mo_code", 30, false);
                remark = Str(head, "remark", 255, false);
                ask.Cells = MoCreateFields.Read(head, MoCreateFields.Head);
            }
            catch (BridgeException ex)
            {
                throw FieldPath.Under(ex, "head");
            }
            if (lines == null || lines.Length < 1 || lines.Length > LinesMax)
            {
                throw BridgeException.BadField("lines", "lines 必须是 1 到 50 行");
            }
            for (int i = 0; i < lines.Length; i++)
            {
                try
                {
                    ask.Lines.Add(Line(lines[i], i + 1, remark));
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
            }
            MoCreateCompReq.CheckMix(ask);
            return ask;
        }

        internal static MoLine Line(object raw, int seq, string remark)
        {
            Dictionary<string, object> row = raw as Dictionary<string, object>;
            if (row == null)
            {
                throw new BridgeException(400, "bad_request", "lines 的每一行必须是对象");
            }
            Only(row, LineKeys);
            MoLine line = new MoLine();
            line.Seq = seq;
            line.InvCode = Str(row, "inv_code", 60, true);
            line.Qty = Qty(MfgReq.Raw(row, "qty"));
            line.Start = Date(row, "start_date");
            line.Due = Date(row, "due_date");
            if (string.CompareOrdinal(line.Due, line.Start) < 0)
            {
                throw BridgeException.BadField("due_date", "due_date 不能早于 start_date");
            }
            line.MoType = Str(row, "mo_type", 20, false);
            object cls = MfgReq.Raw(row, "mo_class");
            line.MoClass = cls == null ? MoLine.Standard : BomReq.Int(cls, "mo_class", MoLine.Standard, MoLine.NonStandard);
            line.Dept = Str(row, "dept_code", 12, true);
            line.Wh = Str(row, "wh_code", 10, false);
            string own = Str(row, "remark", 255, false);
            line.Remark = own.Length > 0 ? own : remark;
            line.Cells = MoCreateFields.Read(row, MoCreateFields.Line);
            CheckGroups(line.Cells);
            object comps = MfgReq.Raw(row, MoCompReq.Key);
            if (comps != null)
            {
                line.Comps = MoCreateCompReq.Parse(comps, line);
            }
            return line;
        }

        // U8 只在同组的主字段给了时才读其余字段，单独给会被忽略，所以在这里拒绝。
        static void CheckGroups(MoCells cells)
        {
            Need(cells, "order_type", "order_code");
            Need(cells, "order_code", "order_type");
            Need(cells, "order_line", "order_code");
            CheckAux(cells);
            if (cells.Has("bom_version") && cells.Has("bom_ident"))
            {
                throw BridgeException.BadField("bom_ident", "bom_version、bom_ident 只能给一个");
            }
        }

        internal static void CheckAux(MoCells cells)
        {
            Need(cells, "change_rate", "aux_unit_code");
            Need(cells, "aux_qty", "aux_unit_code");
        }

        static void Need(MoCells cells, string key, string other)
        {
            if (cells.Has(key) && (!cells.Has(other) || "".Equals(cells.Get(other))))
            {
                throw BridgeException.BadField(key, key + " 须与 " + other + " 同时给出");
            }
        }

        internal static void Only(Dictionary<string, object> map, string[] keys)
        {
            if (map == null)
            {
                return;
            }
            foreach (string key in map.Keys)
            {
                string low = key == null ? "" : key.ToLowerInvariant();
                if (Array.IndexOf(keys, low) < 0)
                {
                    throw BridgeException.BadField(key, "不能设置字段 " + key).WithHint(FieldPath.WritableHint);
                }
            }
        }

        // 编码类字段只收字符串；去掉首尾空白后不能含控制字符。
        internal static string Str(Dictionary<string, object> map, string key, int max, bool required)
        {
            object value = MfgReq.Raw(map, key);
            if (value == null)
            {
                if (required)
                {
                    throw BridgeException.BadField(key, "缺少字段 " + key);
                }
                return "";
            }
            string text = value as string;
            if (text == null)
            {
                throw BridgeException.BadField(key, key + " 必须是字符串");
            }
            text = text.Trim();
            if (required && text.Length == 0)
            {
                throw BridgeException.BadField(key, "缺少字段 " + key);
            }
            if (text.Length > max)
            {
                throw BridgeException.BadField(key, key + " 不能超过 " + max.ToString(CultureInfo.InvariantCulture) + " 个字符");
            }
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsControl(text[i]))
                {
                    throw BridgeException.BadField(key, key + " 含控制字符");
                }
            }
            return text;
        }

        // 开工、完工日期写 datetime 列：同 BomReq.Date（yyyy-MM-dd，不早于 1753-01-01）。
        internal static string Date(Dictionary<string, object> map, string key)
        {
            return BomReq.Date(map, key);
        }

        internal static bool InRange(decimal qty)
        {
            return qty > 0m && qty <= QtyMax;
        }

        // 数量是大于 0、不超过 1000000000000、最多 6 位小数的 JSON 数（mom_orderdetail.Qty 是 6 位小数）。
        internal static decimal Qty(object value)
        {
            decimal qty;
            if (!TryNum(value, out qty) || !InRange(qty))
            {
                throw BridgeException.BadField("qty", "qty 必须是大于 0 且不超过 1000000000000 的数");
            }
            if (decimal.Round(qty, 6) != qty)
            {
                throw BridgeException.BadField("qty", "qty 最多 6 位小数");
            }
            return qty;
        }

        static bool TryNum(object value, out decimal qty)
        {
            qty = 0m;
            try
            {
                if (value is int || value is long || value is decimal)
                {
                    qty = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                    return true;
                }
                if (value is double && !double.IsNaN((double)value) && !double.IsInfinity((double)value))
                {
                    qty = (decimal)(double)value;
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

    internal sealed class MoCreateAsk
    {
        public string Code = "";
        public MoCells Cells = new MoCells();
        public List<MoLine> Lines = new List<MoLine>();
        // 调用前 mom_order 的最大 MoId 和同一查询取的数据库时间（style 121）：拿不到新 MoId 时按它们找本次新建的订单。
        public int MaxBefore;
        public string Since = "";
        // 账套的存货数量小数位（AccInformation AA iStrsQuanDecDgt），每个请求读一次；读不到按 6。
        public int QtyDigits = 6;

        public bool HasComps
        {
            get { return Lines.Exists(delegate(MoLine line) { return line.Comps.Count > 0; }); }
        }
    }

    internal sealed class MoLine
    {
        // mom_orderdetail.MoClass：1 标准，2 非标准。3 是重复计划，U8 的这个组件不处理。
        public const int Standard = 1;
        public const int NonStandard = 2;
        public int Seq;
        public int MoClass = Standard;
        public string InvCode;
        public decimal Qty;
        public string Start;
        public string Due;
        public string MoType;
        public string Dept;
        public string Wh;
        public string Remark;
        public MoCells Cells = new MoCells();
        public List<MoCompLine> Comps = new List<MoCompLine>();

        public string QtyText
        {
            get { return Qty.ToString("0.######", CultureInfo.InvariantCulture); }
        }
    }

    // 新增时一行上的一个子件：Cells 是 MoCreateFields.Comp 里给了的字段。
    internal sealed class MoCompLine
    {
        public int Seq;
        public string InvCode;
        // 0 表示没给，由 U8 按用量计算。
        public decimal Qty;
        public MoCells Cells = new MoCells();
    }
}
