using System;
using System.Collections.Generic;

namespace U8Co
{
    // 盘点单（18）新增的账面数量和 U8 的两道新增闸门。
    // 账面数量 iCVQuantity 调用方没给时按现存量 CurrentStock 取：仓库 + 存货 + 批号 + 自由项 1–10 逐项相等（没给的按空串比），
    // 与盘点行的键一致；行上有货位时改取货位结存 InvPositionSum 的同一货位。代管商不分（行上不收）。U8 界面用 VoucherCO.RefCheckInventory* 带出，这里不调（参数未实测）。
    // 盈亏不落列：U8 审核时按「实盘 − 账面调节数量」生成其他出入库单，账面调节数量（视图 checkd.icvjustquantity）
    // = 账面 iCVQuantity + 调整入库 iAdInQuantity − 调整出库 iAdOutQuantity，后两列是账面日期到盘点日期之间的出入库。
    internal static partial class StockDom
    {
        const string BookSql = "select convert(varchar(40), isnull(sum(iQuantity), 0)) from CurrentStock"
            + " where cWhCode=? and cInvCode=? and isnull(cBatch, N'')=?";
        const string BinBookSql = "select convert(varchar(40), isnull(sum(iQuantity), 0)) from InvPositionSum"
            + " where cWhCode=? and cInvCode=? and isnull(cBatch, N'')=?";
        // 与存货一起决定一行盘点对象的列；改了其中任一列就要重取账面数量。
        internal static readonly string[] CheckLotCols = new string[]
        {
            "cCVBatch", "cPosition", "cFree1", "cFree2", "cFree3", "cFree4", "cFree5",
            "cFree6", "cFree7", "cFree8", "cFree9", "cFree10"
        };
        const string OpenCheckSql = "select top 1 convert(varchar(20), ID) from CheckVouch"
            + " where nullif(ltrim(rtrim(cAccounter)), N'') is null and cWhCode=?";

        static void FillBook(object conn, List<string> names, Dictionary<string, string> row, string wh)
        {
            string canon = Canonical(names, "iCVQuantity");
            if (canon == null || CellOf(row, canon).Length > 0)
            {
                return;
            }
            string bin = CellOf(row, "cPosition");
            string sql = bin.Length > 0 ? BinBookSql + " and cPosCode=?" : BookSql;
            List<object> args = new List<object>();
            args.Add(wh ?? "");
            args.Add(CellOf(row, "cInvCode"));
            args.Add(CellOf(row, "cCVBatch"));
            if (bin.Length > 0)
            {
                args.Add(bin);
            }
            for (int i = 1; i <= 10; i++)
            {
                string n = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                sql = sql + " and isnull(cFree" + n + ", N'')=?";
                args.Add(CellOf(row, "cFree" + n));
            }
            string book = Rows.Scalar(conn, sql, args.ToArray());
            row[canon] = book == null || book.Trim().Length == 0 ? "0" : book.Trim();
        }

        // 盘点行的键：存货 + 批号 + 货位 + 自由项 1–10（重复判断和账面数量共用）。
        internal static string CheckKey(Dictionary<string, string> row)
        {
            string key = CellOf(row, "cInvCode");
            for (int i = 0; i < CheckLotCols.Length; i++)
            {
                key = key + "\u0001" + CellOf(row, CheckLotCols[i]);
            }
            return key;
        }

        // 从 DOM 行取出组成键的列。
        static Dictionary<string, string> CheckCells(object row)
        {
            Dictionary<string, string> cells = RowMap();
            cells["cInvCode"] = DomRows.Get(row, "cInvCode").Trim();
            for (int i = 0; i < CheckLotCols.Length; i++)
            {
                cells[CheckLotCols[i]] = DomRows.Get(row, CheckLotCols[i]).Trim();
            }
            return cells;
        }

        // 账面数量按当前现存量，之后没有要调整的出入库，调整入库、调整出库写 0。
        static readonly string[] AdjustCols = new string[] { "iAdInQuantity", "iAdOutQuantity", "iAdInNum", "iAdOutNum" };

        static void ZeroAdjust(List<string> names, Dictionary<string, string> row)
        {
            for (int i = 0; i < AdjustCols.Length; i++)
            {
                Put(names, row, AdjustCols[i], "0");
            }
        }

        // 盘点单修改行：换了盘点对象（moved：新增行，或已有行改了批号 / 货位 / 自由项）时，原对象的调整数量清零，其余情况保留单据上的值；
        // 账面数量为空（调用方没给，已有行由 MiscUpdateLine 先清空）时另按现存量重取。
        internal static void TouchCheckRow(object conn, object dom, object row, List<string> names, string wh, bool moved)
        {
            if (!moved)
            {
                return;
            }
            for (int i = 0; i < AdjustCols.Length; i++)
            {
                SetCell(dom, row, AdjustCols[i], "0", names);
            }
            if (DomRows.Get(row, "iCVQuantity").Trim().Length == 0)
            {
                Dictionary<string, string> tmp = CheckCells(row);
                FillBook(conn, names, tmp, wh);
                string book = CellOf(tmp, "iCVQuantity");
                if (book.Length > 0)
                {
                    SetCell(dom, row, "iCVQuantity", book, names);
                }
            }
        }

        // 修改后的整张表体核对重复键（存货 + 批号 + 货位 + 自由项 1–10，跳过 editprop=D）。
        internal static void CheckDomNoDup(object domB)
        {
            List<object> rows = DomRows.RowsOf(domB);
            try
            {
                List<string[]> pairs = new List<string[]>();
                for (int i = 0; i < rows.Count; i++)
                {
                    if (DomRows.Get(rows[i], "editprop").Trim() == "D")
                    {
                        continue;
                    }
                    pairs.Add(new string[] { CheckKey(CheckCells(rows[i])) });
                }
                CheckNoDup(pairs);
            }
            finally
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    ComUtil.ReleaseOne(rows[i]);
                }
            }
        }

        // U8 的 DMO：同一仓库只能有一张未审核的盘点单。
        internal static void RefuseOpenCheck(object conn, string wh)
        {
            if (Rows.Scalar(conn, OpenCheckSql, new object[] { wh ?? "" }) != null)
            {
                throw new BridgeException(409, "state_mismatch", "该仓库已有未审核的盘点单");
            }
        }

        // U8 的 DMO 也拒绝存货、批号、货位、自由项都相同的行。pairs 的第 0 项是 CheckKey。
        static void CheckNoDup(List<string[]> pairs)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < pairs.Count; i++)
            {
                if (!seen.Add(pairs[i][0]))
                {
                    throw new BridgeException(400, "bad_request", "盘点单不能有存货、批号、货位和自由项都相同的行");
                }
            }
        }
    }
}
