using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 单据的一行：来源到货单行、采购订单行（没有的为 0），保存前后的数量、件数（带符号，红字为负；新行的 Was、删除行的 Now 为 0）。
    // Touched=false 是本次没有改动的行。
    internal sealed class PuMoveLine
    {
        public int Arr;
        public int Po;
        public decimal QtyWas;
        public decimal QtyNow;
        public decimal NumWas;
        public decimal NumNow;
        public bool Touched;
    }

    // 到货单、采购退货单、到货拒收单生单、修改、删除共用的来源累计数量、件数回写计划：应变数取自请求（写进 DOM 的行）和保存前的单据行，
    // 按（累计列，来源行）合计，保存后的累计数须与算出的完全相等。单据行存 6 位小数，U8 的算法（实测）：
    // 到货单、退货单的生单和修改：每行新旧数各按账套小数位（AccInformation AA 的 iStrsQuanDecDgt、iNumDecDgt）四舍五入后加减，结果再舍入到该小数位；
    // 删除整单，以及拒收单的生单、修改、删除：按 6 位加减，不舍入。
    internal sealed partial class PuMoves
    {
        const string LineSql = "select convert(varchar(20), Autoid) as Autoid, convert(varchar(20), isnull(iCorId,0)) as CorId,"
            + " convert(varchar(20), isnull(iPOsID,0)) as PoLine, convert(varchar(40), isnull(iQuantity,0)) as Qty,"
            + " convert(varchar(40), isnull(iNum,0)) as Num, convert(varchar(40), isnull(iOriSum,0)) as OriSum"
            + " from PU_ArrivalVouchs where ID=?";
        const string DigitsSql = "select cValue from AccInformation where cSysID='AA' and cName=?";

        // 拒收后 U8 对固定换算的存货按「累计拒收数量 ÷ 换算率」重算 fRefuseNum，不看单据行的件数；其他存货没有结果行。
        const string FixedRefuseNumSql = "select convert(varchar(40), convert(decimal(28,6), isnull(s.fRefuseQuantity,0) / u.iChangRate))"
            + " from PU_ArrivalVouchs s join Inventory i on i.cInvCode=s.cInvCode join ComputationUnit u on u.cComunitCode=s.cUnitID"
            + " where s.Autoid=? and i.iGroupType=1 and isnull(u.iChangRate,0)<>0";

        // Sign：单据行带符号的数增加 1 时累计列变化多少。
        static readonly Col[] Cols = new Col[]
        {
            new Col("arrival", false, false, "iArrQTY", "采购订单行累计到货数量", 1),
            new Col("arrival", false, false, "fPoArrQuantity", "采购订单行到货数量", 1),
            new Col("arrival", false, true, "iArrNum", "采购订单行累计到货件数", 1),
            new Col("arrival", false, true, "fPoArrNum", "采购订单行到货件数", 1),
            new Col("purchase_return", true, false, "fRetQuantity", "原到货单行累计退货数量", -1),
            new Col("purchase_return", false, false, "fPoRetQuantity", "采购订单行累计退货数量", -1),
            new Col("purchase_return", false, false, "iArrQTY", "采购订单行累计到货数量", 1),
            new Col("purchase_return", true, true, "fRetNum", "原到货单行累计退货件数", -1),
            new Col("purchase_return", false, true, "fPoRetNum", "采购订单行累计退货件数", -1),
            new Col("purchase_return", false, true, "iArrNum", "采购订单行累计到货件数", 1),
            new Col("arrival_reject", true, false, "fRefuseQuantity", "原到货单行累计拒收数量", -1),
            new Col("arrival_reject", false, false, "fPoRefuseQuantity", "采购订单行累计拒收数量", -1),
            new Col("arrival_reject", false, false, "iArrQTY", "采购订单行累计到货数量", 1),
            new Col("arrival_reject", true, true, "fRefuseNum", "原到货单行累计拒收件数", -1),
            new Col("arrival_reject", false, true, "fPoRefuseNum", "采购订单行累计拒收件数", -1),
            new Col("arrival_reject", false, true, "iArrNum", "采购订单行累计到货件数", 1)
        };

        readonly string kind;
        // 按 6 位加减，不舍入。
        readonly bool exact;
        internal readonly List<PuMoveLine> Lines;

        internal PuMoves(string kind, List<PuMoveLine> lines, bool delete)
        {
            this.kind = kind;
            exact = delete || kind == "arrival_reject";
            Lines = lines;
        }

        // 保存前的单据行（生单不读）。
        internal static List<Dictionary<string, object>> Saved(object conn, int doc)
        {
            return LineCap.QueryLines(conn, LineSql, new object[] { doc }) ?? new List<Dictionary<string, object>>();
        }

        // saved 是保存前的单据行（生单为 null）；body 是要保存的表体（删除整单为 null）。
        internal static PuMoves Of(VoucherKind kind, List<Dictionary<string, object>> saved, object body)
        {
            List<PuMoveLine> lines = new List<PuMoveLine>();
            Dictionary<int, PuMoveLine> byId = new Dictionary<int, PuMoveLine>();
            for (int i = 0; saved != null && i < saved.Count; i++)
            {
                PuMoveLine line = new PuMoveLine();
                line.Arr = CoRows.AsId(CoRows.Col(saved[i], "CorId"));
                line.Po = CoRows.AsId(CoRows.Col(saved[i], "PoLine"));
                line.QtyWas = PuInv.Num(CoRows.Col(saved[i], "Qty"));
                line.NumWas = PuInv.Num(CoRows.Col(saved[i], "Num"));
                line.Touched = body == null;
                byId[CoRows.AsId(CoRows.Col(saved[i], "Autoid"))] = line;
                lines.Add(line);
            }
            if (body != null)
            {
                ReadBody(lines, byId, body);
            }
            return new PuMoves(kind.Name, lines, body == null);
        }

        static void ReadBody(List<PuMoveLine> lines, Dictionary<int, PuMoveLine> byId, object body)
        {
            List<object> rows = DomRows.RowsOf(body);
            try
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    string prop = DomRows.Get(rows[i], "editprop").Trim();
                    PuMoveLine line;
                    if (!byId.TryGetValue(CoRows.AsId(DomRows.Get(rows[i], "autoid")), out line))
                    {
                        line = new PuMoveLine();
                        line.Arr = CoRows.AsId(DomRows.Get(rows[i], "icorid"));
                        line.Po = CoRows.AsId(DomRows.Get(rows[i], "iposid"));
                        lines.Add(line);
                    }
                    else if (prop.Length == 0)
                    {
                        continue;
                    }
                    line.Touched = true;
                    line.QtyNow = prop == "D" ? 0m : PuInv.Num(DomRows.Get(rows[i], "iquantity"));
                    line.NumNow = prop == "D" ? 0m : PuInv.Num(DomRows.Get(rows[i], "inum"));
                }
            }
            finally
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    ComUtil.ReleaseOne(rows[i]);
                }
            }
        }

        // 各来源行（arrival：到货单行，否则订单行）上单据数量的净增加（带符号）。
        internal Dictionary<int, decimal> NetQty(bool arrival)
        {
            Dictionary<int, decimal> net = new Dictionary<int, decimal>();
            foreach (PuMoveLine line in Lines)
            {
                int id = arrival ? line.Arr : line.Po;
                if (id > 0 && line.Touched)
                {
                    decimal sum;
                    net.TryGetValue(id, out sum);
                    net[id] = sum + line.QtyNow - line.QtyWas;
                }
            }
            return net;
        }

        // 保存前：先锁住全部来源行（PuSrcLock 的顺序），再核对上限（caps，可为 null），最后读基准；保存后逐项核对。
        internal PuEditCheck Check(WorkItem item, string label, Action<object> caps)
        {
            List<Cell> cells = null;
            PuEditCheck check = new PuEditCheck();
            check.Label = label;
            check.Before = delegate(object conn)
            {
                Locks().Take(conn);
                if (caps != null)
                {
                    caps(conn);
                }
                cells = Plan(Digits(conn, "iStrsQuanDecDgt"), Digits(conn, "iNumDecDgt"));
                foreach (Cell cell in cells)
                {
                    cell.Before = Read(conn, cell);
                }
            };
            check.After = delegate(object conn) { Require(conn, item, cells); };
            return check;
        }

        internal SrcLock Locks()
        {
            PuSrcLock locks = new PuSrcLock();
            foreach (PuMoveLine line in Lines)
            {
                locks.Add(PuSrcLock.Order, line.Po);
                if (kind != "arrival")
                {
                    locks.Add(PuSrcLock.Arrival, line.Arr);
                }
            }
            return locks;
        }

        // 先把前后值都记进审计，再报第一项不符的。
        static void Require(object conn, WorkItem item, List<Cell> cells)
        {
            string miss = null;
            foreach (Cell cell in cells)
            {
                decimal now = Read(conn, cell);
                decimal want = Want(conn, cell);
                CoRows.Note(item, "回写 " + cell.Col.Label + " " + cell.Col.Name + " " + cell.Line.ToString(CultureInfo.InvariantCulture)
                    + " " + Text(cell.Before) + "→" + Text(now) + " 应为 " + Text(want));
                if (miss == null && now != want)
                {
                    miss = cell.Col.Label + " " + cell.Col.Name;
                }
            }
            if (miss != null)
            {
                throw new BridgeException(409, "u8_rejected", "U8 没有按预期回写" + miss);
            }
        }

        static decimal Want(object conn, Cell cell)
        {
            string text = cell.Touched && cell.Col.Name == "fRefuseNum" ? Rows.Scalar(conn, FixedRefuseNumSql, new object[] { cell.Line }) : null;
            return string.IsNullOrEmpty(text) ? cell.After() : PuInv.Num(text);
        }

        static int Digits(object conn, string name)
        {
            return QmRejUnits.Digits(Rows.Scalar(conn, DigitsSql, new object[] { name }));
        }

        static decimal Read(object conn, Cell cell)
        {
            return PuInv.Num(Rows.Scalar(conn, "select convert(varchar(40), isnull(" + cell.Col.Name + ",0)) from "
                + (cell.Col.Arrival ? "PU_ArrivalVouchs where Autoid=?" : "PO_Podetails where ID=?"), new object[] { cell.Line }));
        }

        static string Text(decimal value)
        {
            return value.ToString("0.######", CultureInfo.InvariantCulture);
        }
    }
}
