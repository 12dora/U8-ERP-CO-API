using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 销售出库部分生单（StockGenSaleTrim）整张删除有货位记录的未提交出库单时，在 ClearPosition + Delete 之后、
    // 提交之前的同一事务里核对 InvPositionSum 按删除行数量准确回退，且 CurrentStock（iQuantity / fOutQuantity / fInQuantity）无偏移。
    // 通过 StockAt.Before / After 挂到 DropIn（在 StockPosGuard.ClearOnDelete 之前），因此 After 经 StockCall.AfterCheck 执行：
    // 事务仍在时 409 回滚，U8 已自行提交时 504 outcome_unknown。无货位记录的删除直接跳过。
    internal static partial class StockGen
    {
        static readonly string DropPosSql = BuildDropPosSql();
        static readonly string DropPosSumSql = "select convert(varchar(40), isnull(sum(isnull(iQuantity,0)),0))"
            + " from InvPositionSum where cWhCode=? and cPosCode=? and cInvCode=? and isnull(cBatch,'')=?" + FreeWhere();
        static readonly string DropStockSql = "select convert(varchar(40), isnull(sum(isnull(iQuantity,0)),0)) as qty,"
            + " convert(varchar(40), isnull(sum(isnull(fOutQuantity,0)),0)) as outq,"
            + " convert(varchar(40), isnull(sum(isnull(fInQuantity,0)),0)) as inq"
            + " from CurrentStock where cWhCode=? and cInvCode=? and isnull(cBatch,'')=?" + FreeWhere();

        static string BuildDropPosSql()
        {
            StringBuilder cols = new StringBuilder();
            StringBuilder grp = new StringBuilder();
            cols.Append("select isnull(cWhCode,'') as wh, isnull(cPosCode,'') as pos, isnull(cInvCode,'') as inv, isnull(cBatch,'') as batch");
            grp.Append(" group by isnull(cWhCode,''), isnull(cPosCode,''), isnull(cInvCode,''), isnull(cBatch,'')");
            for (int i = 1; i <= FreeCount; i++)
            {
                string n = i.ToString(CultureInfo.InvariantCulture);
                cols.Append(", isnull(cFree" + n + ",'') as f" + n);
                grp.Append(", isnull(cFree" + n + ",'')");
            }
            cols.Append(", convert(varchar(40), sum(case when isnull(bRdFlag,0)=0 then isnull(iQuantity,0) else -isnull(iQuantity,0) end)) as delta");
            cols.Append(" from InvPosition where RdID=? and cvouchtype=?");
            cols.Append(grp.ToString());
            return cols.ToString();
        }

        internal static bool DropPosOk(decimal before, decimal delta, decimal after)
        {
            return Math.Abs(after - (before + delta)) <= 0.000001m;
        }

        internal static bool DropStockOk(decimal[] before, decimal[] after)
        {
            if (before == null || after == null || before.Length < 3 || after.Length < 3)
            {
                return false;
            }
            return Math.Abs(after[0] - before[0]) <= 0.000001m
                && Math.Abs(after[1] - before[1]) <= 0.000001m
                && Math.Abs(after[2] - before[2]) <= 0.000001m;
        }

        sealed class PosSnap
        {
            public object[] Args;
            public decimal Before;
            public decimal Delta;
        }

        sealed class StockSnap
        {
            public object[] Args;
            public decimal[] Before;
        }

        sealed class BinnedDropCheck
        {
            VoucherKind kind;
            int id;
            StockCheck innerBefore;
            StockCheck innerAfter;
            List<PosSnap> posSnaps;
            List<StockSnap> stockSnaps;

            public static void Attach(StockAt at, VoucherKind kind, int id)
            {
                BinnedDropCheck check = new BinnedDropCheck();
                check.kind = kind;
                check.id = id;
                check.innerBefore = at.Before;
                check.innerAfter = at.After;
                at.Before = check.Before;
                at.After = check.After;
            }

            void Before(object conn)
            {
                if (innerBefore != null)
                {
                    innerBefore(conn);
                }
                List<Dictionary<string, object>> rows = Rows.Query(conn, DropPosSql,
                    new object[] { id, kind.StType }, MadeCap + 1);
                if (rows == null || rows.Count == 0)
                {
                    return;
                }
                if (rows.Count > MadeCap)
                {
                    throw new BridgeException(409, "u8_rejected", "待删除出库单的货位记录超过回读上限，无法核对货位结存");
                }
                posSnaps = new List<PosSnap>();
                stockSnaps = new List<StockSnap>();
                HashSet<string> seenStock = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < rows.Count; i++)
                {
                    SnapRow(conn, rows[i], seenStock);
                }
            }

            void SnapRow(object conn, Dictionary<string, object> row, HashSet<string> seenStock)
            {
                object[] pArgs = PosKeyArgs(row);
                PosSnap ps = new PosSnap();
                ps.Args = pArgs;
                ps.Before = ReadPosSum(conn, pArgs);
                ps.Delta = DecOf(CoRows.Col(row, "delta"));
                posSnaps.Add(ps);
                object[] sArgs = StockKeyArgs(row);
                if (seenStock.Add(KeyText(sArgs)))
                {
                    StockSnap ss = new StockSnap();
                    ss.Args = sArgs;
                    ss.Before = ReadStockSum(conn, sArgs);
                    stockSnaps.Add(ss);
                }
            }

            void After(object conn)
            {
                if (innerAfter != null)
                {
                    innerAfter(conn);
                }
                if (posSnaps == null)
                {
                    return;
                }
                for (int i = 0; i < posSnaps.Count; i++)
                {
                    decimal after = ReadPosSum(conn, posSnaps[i].Args);
                    if (!DropPosOk(posSnaps[i].Before, posSnaps[i].Delta, after))
                    {
                        throw new BridgeException(409, "u8_rejected", "删除有货位记录的销售出库单后货位结存回退不符");
                    }
                }
                for (int i = 0; i < stockSnaps.Count; i++)
                {
                    decimal[] after = ReadStockSum(conn, stockSnaps[i].Args);
                    if (!DropStockOk(stockSnaps[i].Before, after))
                    {
                        throw new BridgeException(409, "u8_rejected", "删除有货位记录的销售出库单后现存量或待出入库数量异常");
                    }
                }
            }

            static object[] PosKeyArgs(Dictionary<string, object> row)
            {
                List<object> args = new List<object>();
                args.Add(CoRows.Col(row, "wh"));
                args.Add(CoRows.Col(row, "pos"));
                args.Add(CoRows.Col(row, "inv"));
                args.Add(CoRows.Col(row, "batch"));
                AddFree(args, row);
                return args.ToArray();
            }

            static object[] StockKeyArgs(Dictionary<string, object> row)
            {
                List<object> args = new List<object>();
                args.Add(CoRows.Col(row, "wh"));
                args.Add(CoRows.Col(row, "inv"));
                args.Add(CoRows.Col(row, "batch"));
                AddFree(args, row);
                return args.ToArray();
            }

            static string KeyText(object[] args)
            {
                string[] parts = new string[args.Length];
                for (int i = 0; i < args.Length; i++)
                {
                    parts[i] = Values.Text(args[i]);
                }
                return string.Join("\u0001", parts);
            }

            static decimal ReadPosSum(object conn, object[] args)
            {
                return DecOf(Rows.Scalar(conn, DropPosSumSql, args));
            }

            static decimal[] ReadStockSum(object conn, object[] args)
            {
                Dictionary<string, object> row = Rows.One(conn, DropStockSql, args);
                if (row == null)
                {
                    return new decimal[] { 0m, 0m, 0m };
                }
                return new decimal[]
                {
                    DecOf(CoRows.Col(row, "qty")),
                    DecOf(CoRows.Col(row, "outq")),
                    DecOf(CoRows.Col(row, "inq"))
                };
            }
        }
    }
}
