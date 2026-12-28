using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 批次日期一行的处理：不动；行上的日期是请求指明的；行上的日期是别处带来的（退货行、换仓库之前的结存）。
    internal enum LotFill
    {
        Skip,
        Stated,
        Carried,
        // 同 Carried，操作员读不了来源单据：报错不带存货、批号。
        CarriedHidden
    }

    // 保质期存货批次日期列的唯一属主。
    // 出库方向（材料出库、销售出库、其他出库、调拨、红字采购入库、货位调整、发货单生单）按结存记录（键见 StockLotKey）带
    // 生产日期、失效日期、保质期及单位、有效期各列：请求给了生产日期或失效日期时按它在结存里挑；有多条记录日期不同而没指明时 409；
    // 结存记录带日期但没有请求的那组时 409（出库单上写别的日期，U8 会把结存记录的日期改掉）；
    // 结存里没有记录或记录不带日期时按请求原样写，缺生产日期或失效日期 400。修改时哪些行要重新带见 StockLotEdit。
    // 入库方向日期由请求给（StockInvSwap.CheckLot），保质期和单位缺省取存货档案（StockDom.ShelfDefaults；期初结存新增走
    // EAI 导入，见 StockOpeningEntries.ShelfDefaults）。
    internal static class StockLotDates
    {
        // 调拨单、货位调整单上失效日期列叫 dDisDate，其余单据叫 dVDate。
        const string DisDate = "dDisDate";
        // 由生产日期、失效日期算出的列：换成另一组日期时一起清掉。
        static readonly string[] ExpiryCols = new string[] { "cExpirationdate", "dExpirationdate" };
        // 发货单上生产日期列叫 dMDate，其余单据叫 dMadeDate。
        const string ShipMade = "dMDate";

        // 蓝字来源（采购订单、到货单、来料检验单、来料不良品处理单）生成入库行时请求可给的批次列：仓库收货时录入。
        static readonly string[] ReceivedCols = new string[] { "dmadedate", "dvdate", "imassdate", "cmassunit" };

        // 结存记录依次是 c0..c6，单据行上的列名同序。
        static readonly string[] DocCols = new string[]
        {
            "dMadeDate", "dVDate", "iMassDate", "cMassUnit", "cExpirationdate", "dExpirationdate", "iExpiratDateCalcu"
        };

        sealed class LotDoc
        {
            public object Conn;
            public object Body;
            public List<string> Schema;
            public string Wh;
            public bool ByPos;
            // 行上的日期不是请求指明的：只作优先，没有结存记录时保留。
            public bool Carried;
            // 行的存货、批号来自操作员读不了的来源单据：报错不写。
            public bool Hidden;
        }

        internal static string[] Columns()
        {
            return (string[])DocCols.Clone();
        }

        internal static string[] ReceivedColumns()
        {
            return (string[])ReceivedCols.Clone();
        }

        internal static bool ReceivedKey(string low)
        {
            return Array.IndexOf(ReceivedCols, low) >= 0;
        }

        // 蓝字来源生成的入库行（行上已带来源行的列）：请求给了的用请求的，保质期和单位仍缺时取存货档案。
        // 请求给了生产或失效日期时，来源行算出的有效期列一起清掉。
        internal static void Received(object conn, object dom, object row, List<string> schema, Dictionary<string, object> fields)
        {
            bool dated = false;
            for (int i = 0; i < ReceivedCols.Length; i++)
            {
                string value = CoRows.Col(fields, ReceivedCols[i]);
                if (value.Length > 0)
                {
                    Put(dom, row, schema, ReceivedCols[i], value);
                    dated = dated || StatedKey(ReceivedCols[i]);
                }
            }
            for (int i = 0; dated && i < ExpiryCols.Length; i++)
            {
                Put(dom, row, schema, ExpiryCols[i], null);
            }
            StockDom.PurShelfDefaults(conn, dom, row, schema);
        }

        // 按结存带批次日期的单据：其他出库、材料出库、销售出库、调拨、货位调整，以及红字采购入库。
        internal static bool Outbound(VoucherKind kind, bool red)
        {
            string st = kind == null ? "" : kind.StType;
            return st == "09" || st == "11" || st == "32" || st == "12" || st == "19" || (st == "01" && red);
        }

        // 保质期天数和单位缺省取存货档案的入库单据；蓝字采购入库在自己的写行里处理（StockDom）。
        internal static bool Inbound(VoucherKind kind)
        {
            string st = kind == null ? "" : kind.StType;
            return st == "08" || st == "10" || st == StockOpening.StType;
        }

        // 新单据：行上的日期就是请求指明的。
        internal static void Body(object conn, VoucherKind kind, bool red, object domH, object domB)
        {
            Rows(conn, kind, red, domH, domB, delegate(object row) { return LotFill.Stated; });
        }

        // 参照退货单的红字采购入库：行上的日期是从退货行抄来的；hidden 见 LotDoc.Hidden。
        internal static void Carried(object conn, VoucherKind kind, object domH, object domB, bool hidden)
        {
            Rows(conn, kind, true, domH, domB, delegate(object row) { return hidden ? LotFill.CarriedHidden : LotFill.Carried; });
        }

        internal static void Rows(object conn, VoucherKind kind, bool red, object domH, object domB, Func<object, LotFill> mode)
        {
            if (!Outbound(kind, red) && !Inbound(kind))
            {
                return;
            }
            string wh = HeadWh(domH, kind);
            List<object> rows = DomRows.RowsOf(domB);
            try
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    LotFill how = mode(rows[i]);
                    if (how != LotFill.Skip)
                    {
                        Line(DocOf(conn, kind, domB, wh, how), kind, red, rows[i]);
                    }
                }
            }
            finally
            {
                Release(rows);
            }
        }

        // 修改有来源单据时新增的一行（领料、产成品入库）。
        internal static void Added(object conn, VoucherKind kind, object domB, object row, string wh)
        {
            Line(DocOf(conn, kind, domB, wh, LotFill.Stated), kind, false, row);
        }

        // 采购入库单修改时参照采购退货单新增的红字行；how 见 LotFill，hidden 见 LotDoc.Hidden。
        internal static void AddedRed(object conn, object domB, object row, string wh, LotFill how, bool hidden)
        {
            VoucherKind kind = Kinds.Find("purchase_in");
            LotDoc doc = DocOf(conn, kind, domB, wh, how);
            doc.Hidden = hidden;
            Line(doc, kind, true, row);
        }

        // 报错开头：哪个存货、批号、仓库。hidden 时不写存货和批号。
        internal static string What(string inv, string batch, string wh, bool hidden)
        {
            return StockInvSwap.NameOf(hidden ? "" : inv) + (hidden ? "" : " 批号 " + batch) + " 在仓库 " + wh;
        }

        // 随批号走的日期列；保质期天数、单位和有效期推算方式不随批号。
        internal static bool LotDate(string name)
        {
            return StatedKey(name) || string.Equals(name, "cexpirationdate", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "dexpirationdate", StringComparison.OrdinalIgnoreCase);
        }

        // 请求的批号（可空）是否仍是来源行的批号；换了批号时来源行的日期不能沿用。
        internal static bool SameLot(string source, string asked)
        {
            return asked.Length == 0 || string.Equals(source, asked, StringComparison.OrdinalIgnoreCase);
        }

        static LotDoc DocOf(object conn, VoucherKind kind, object domB, string wh, LotFill how)
        {
            LotDoc doc = new LotDoc();
            doc.Conn = conn;
            doc.Body = domB;
            doc.Schema = DomRows.Schema(domB);
            doc.Wh = wh;
            doc.ByPos = kind.StType == "19";
            doc.Carried = how == LotFill.Carried || how == LotFill.CarriedHidden;
            doc.Hidden = how == LotFill.CarriedHidden;
            return doc;
        }

        static void Line(LotDoc doc, VoucherKind kind, bool red, object row)
        {
            if (Outbound(kind, red))
            {
                Fill(doc, row);
            }
            else if (Inbound(kind) && !doc.Carried)
            {
                StockDom.PurShelfDefaults(doc.Conn, doc.Body, row, doc.Schema);
            }
        }

        internal static Func<string, string> Reader(object row)
        {
            return delegate(string name) { return DomRows.Get(row, name); };
        }

        // 发货单、退货单参照订单生单的行：仓库在行上；请求的 dmadedate、dvdate 用来在结存里挑。没有批号的行交 U8 提示。
        internal static void Shipment(object conn, object dom, object row, string wh, Dictionary<string, object> fields)
        {
            LotDoc doc = new LotDoc();
            doc.Conn = conn;
            doc.Body = dom;
            doc.Schema = DomRows.Schema(dom);
            doc.Wh = wh;
            string made = CoRows.Col(fields, "dmadedate");
            string valid = CoRows.Col(fields, "dvdate");
            if (made.Length > 0)
            {
                Set(doc, row, "dMadeDate", made);
            }
            if (valid.Length > 0)
            {
                Set(doc, row, "dVDate", valid);
            }
            if (StockLotKey.Batch(Reader(row)).Length > 0)
            {
                Fill(doc, row);
            }
        }

        // 请求里只用来挑批次日期、不直接写进 DOM 的字段。
        internal static bool StatedKey(string key)
        {
            return string.Equals(key, "dmadedate", StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, "dvdate", StringComparison.OrdinalIgnoreCase);
        }

        internal static void Clear(object dom, object row, List<string> schema)
        {
            for (int i = 0; i < DocCols.Length; i++)
            {
                Put(dom, row, schema, DocCols[i], null);
            }
            Put(dom, row, schema, ShipMade, null);
            Put(dom, row, schema, DisDate, null);
        }

        static void Fill(LotDoc doc, object row)
        {
            Func<string, string> get = Reader(row);
            string inv = get("cInvCode").Trim();
            Dictionary<string, object> info = StockLotKey.InvOf(doc.Conn, inv);
            if (info == null || !CoRows.FlagOf(info, "quality"))
            {
                return;
            }
            string batch = StockLotKey.Batch(get);
            if (batch.Length == 0 && !doc.Carried)
            {
                throw BridgeException.BadField("lines.cbatch", StockInvSwap.NameOf(doc.Hidden ? "" : inv) + " 启用保质期管理，必须填批号");
            }
            string made = StockLotKey.First(get, "dMadeDate", ShipMade);
            string valid = StockLotKey.First(get, "dVDate", DisDate);
            string what = What(inv, batch, doc.Wh, doc.Hidden);
            List<Dictionary<string, object>> records = StockLotKey.Records(doc.Conn, get, doc.Wh, doc.ByPos,
                CoRows.FlagOf(info, "tracked"));
            bool replaced = false;
            Dictionary<string, object> found = doc.Carried ? Inherit(records, made, valid, what, out replaced)
                : Settle(records, made, valid, what);
            if (replaced)
            {
                DropDates(doc, row);
            }
            if (found != null)
            {
                Write(doc, row, found);
            }
        }

        static void DropDates(LotDoc doc, object row)
        {
            Set(doc, row, "dMadeDate", null);
            Set(doc, row, "dVDate", null);
            for (int i = 0; i < ExpiryCols.Length; i++)
            {
                Put(doc.Body, row, doc.Schema, ExpiryCols[i], null);
            }
        }

        static void Write(LotDoc doc, object row, Dictionary<string, object> found)
        {
            if (DomRows.Get(row, "editprop").Trim().Length == 0)
            {
                Put(doc.Body, row, doc.Schema, "editprop", "M");
            }
            for (int i = 0; i < DocCols.Length; i++)
            {
                // 结存没有的列保留行上的值：行上没有保质期天数时，改批号会让 U8 清掉原批号结存的生产日期。
                string value = CoRows.Col(found, "c" + i.ToString(CultureInfo.InvariantCulture));
                if (value.Length > 0)
                {
                    Set(doc, row, DocCols[i], value);
                }
            }
        }

        // 请求指明（可空）的日期对应的结存记录；没有可用记录时返回 null，按请求原样写。记录和请求合起来仍缺日期时 400。
        internal static Dictionary<string, object> Settle(List<Dictionary<string, object>> records, string made, string valid,
            string what)
        {
            Dictionary<string, object> found = Pick(records, made, valid, what);
            if (found == null)
            {
                Unmatched(records, made, valid, what);
                return null;
            }
            RequireDates(CoRows.Col(found, "c0") + made, CoRows.Col(found, "c1") + valid, what);
            return found;
        }

        // 行上的日期是别处带来的：与结存记录对得上时补记录缺的日期；对不上时全部不用（replaced），日期只取记录的。
        // 仍缺日期时 400；没有结存记录时返回 null，行上的日期保留。
        internal static Dictionary<string, object> Inherit(List<Dictionary<string, object>> records, string made, string valid,
            string what, out bool replaced)
        {
            Dictionary<string, object> found = Pick(records, made, valid, what);
            replaced = false;
            if (found == null)
            {
                found = Pick(records, "", "", what);
                replaced = found != null;
            }
            if (found != null)
            {
                RequireDates(CoRows.Col(found, "c0") + (replaced ? "" : made), CoRows.Col(found, "c1") + (replaced ? "" : valid), what);
            }
            return found;
        }

        // 日期列在不同单据上的别名一起写（模板里只有其中一个）。
        static void Set(LotDoc doc, object row, string name, string value)
        {
            Put(doc.Body, row, doc.Schema, name, value);
            if (name == "dMadeDate")
            {
                Put(doc.Body, row, doc.Schema, ShipMade, value);
            }
            else if (name == "dVDate")
            {
                Put(doc.Body, row, doc.Schema, DisDate, value);
            }
        }

        // 结存记录里挑一组日期：made、valid 是行上已有的日期（可空）。优先有结存数量的记录；没有匹配返回 null；
        // 匹配到不止一组（生产日期、失效日期）时 409。
        internal static Dictionary<string, object> Pick(List<Dictionary<string, object>> records, string made, string valid,
            string what)
        {
            List<Dictionary<string, object>> pool = Candidates(records, made, valid, false);
            if (pool.Count == 0)
            {
                pool = Candidates(records, made, valid, true);
            }
            Dictionary<string, object> best = null;
            for (int i = 0; i < pool.Count; i++)
            {
                if (best != null && Dates(pool[i]) != Dates(best))
                {
                    throw new BridgeException(409, "state_mismatch",
                        what + " 有多组生产日期和失效日期，必须指定生产日期和失效日期", "lines.dmadedate");
                }
                if (best == null || Qty(pool[i]) > Qty(best))
                {
                    best = pool[i];
                }
            }
            return best;
        }

        // 日期对得上的记录，其中有结存数量的优先；blanks 为真时，记录上空着的日期不算对不上。
        static List<Dictionary<string, object>> Candidates(List<Dictionary<string, object>> records, string made, string valid,
            bool blanks)
        {
            List<Dictionary<string, object>> match = new List<Dictionary<string, object>>();
            List<Dictionary<string, object>> stocked = new List<Dictionary<string, object>>();
            for (int i = 0; records != null && i < records.Count; i++)
            {
                if (Same(made, CoRows.Col(records[i], "c0"), blanks) && Same(valid, CoRows.Col(records[i], "c1"), blanks))
                {
                    match.Add(records[i]);
                    if (Qty(records[i]) > 0m)
                    {
                        stocked.Add(records[i]);
                    }
                }
            }
            return stocked.Count > 0 ? stocked : match;
        }

        // 挑不到记录：结存带日期时拒绝（409）；没有带日期的记录时请求须给全两个日期（400），按请求原样写。
        internal static void Unmatched(List<Dictionary<string, object>> records, string made, string valid, string what)
        {
            for (int i = 0; records != null && i < records.Count; i++)
            {
                if (Dates(records[i]) != "|")
                {
                    throw new BridgeException(409, "state_mismatch", what + " 的结存里没有这组生产日期和失效日期",
                        "lines.dmadedate");
                }
            }
            RequireDates(made, valid, what);
        }

        static void RequireDates(string made, string valid, string what)
        {
            if (made.Length == 0 || valid.Length == 0)
            {
                throw BridgeException.BadField("lines.dmadedate", what + " 的结存记录缺日期或不存在，必须填生产日期和失效日期");
            }
        }

        static bool Same(string stated, string have, bool blanks)
        {
            return stated.Length == 0 || (blanks && have.Length == 0) || StockLotKey.Day(stated) == StockLotKey.Day(have);
        }

        static string Dates(Dictionary<string, object> record)
        {
            return CoRows.Col(record, "c0") + "|" + CoRows.Col(record, "c1");
        }

        static decimal Qty(Dictionary<string, object> record)
        {
            decimal qty;
            return StockUnits.Dec(CoRows.Col(record, "qty"), out qty) ? qty : 0m;
        }

        // 出库仓库：调拨单是表头的调出仓库。
        internal static string HeadWh(object domH, VoucherKind kind)
        {
            List<object> heads = DomRows.RowsOf(domH);
            try
            {
                return heads.Count == 0 ? "" : DomRows.Get(heads[0], kind.StType == "12" ? "cOWhCode" : "cWhCode").Trim();
            }
            finally
            {
                Release(heads);
            }
        }

        // 模板里有这一列才写。
        static void Put(object dom, object row, List<string> schema, string name, string value)
        {
            for (int i = 0; schema != null && i < schema.Count; i++)
            {
                if (string.Equals(schema[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    StockDom.SetCell(dom, row, schema[i], value, schema);
                    return;
                }
            }
        }

        static void Release(List<object> nodes)
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                ComUtil.ReleaseOne(nodes[i]);
            }
        }
    }
}
