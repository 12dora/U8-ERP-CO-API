using System;
using System.Collections.Generic;

namespace U8Co
{
    // 盘点单（18）新增的账面数量和 U8 的两道新增闸门。
    // 账面数量 iCVQuantity 调用方没给时按现存量 CurrentStock 取：仓库 + 存货 + 批号 + 自由项 1–10 逐项相等（没给的按空串比），
    // 与盘点行的键一致；货位、代管商不分（行上不收）。U8 界面用 VoucherCO.RefCheckInventory* 带出，这里不调（参数未实测）。
    // 盈亏由 U8 按实盘减账面计算，审核时生成其他出入库单。
    internal static partial class StockDom
    {
        const string BookSql = "select convert(varchar(40), isnull(sum(iQuantity), 0)) from CurrentStock"
            + " where cWhCode=? and cInvCode=? and isnull(cBatch, N'')=?";
        const string OpenCheckSql = "select top 1 convert(varchar(20), ID) from CheckVouch"
            + " where nullif(ltrim(rtrim(cAccounter)), N'') is null and cWhCode=?";

        static void FillBook(object conn, List<string> names, Dictionary<string, string> row, string wh)
        {
            string canon = Canonical(names, "iCVQuantity");
            if (canon == null || CellOf(row, canon).Length > 0)
            {
                return;
            }
            string sql = BookSql;
            List<object> args = new List<object>();
            args.Add(wh ?? "");
            args.Add(CellOf(row, "cInvCode"));
            args.Add(CellOf(row, "cCVBatch"));
            for (int i = 1; i <= 10; i++)
            {
                string n = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                sql = sql + " and isnull(cFree" + n + ", N'')=?";
                args.Add(CellOf(row, "cFree" + n));
            }
            string book = Rows.Scalar(conn, sql, args.ToArray());
            row[canon] = book == null || book.Trim().Length == 0 ? "0" : book.Trim();
        }

        // 盘点行的键：存货 + 批号 + 自由项 1–10（重复判断和账面数量共用）。
        internal static string CheckKey(Dictionary<string, string> row)
        {
            string key = CellOf(row, "cInvCode") + "\u0001" + CellOf(row, "cCVBatch");
            for (int i = 1; i <= 10; i++)
            {
                key = key + "\u0001" + CellOf(row, "cFree" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            return key;
        }

        // 同 U8 界面：盘盈 = 实盘 − 账面（大于 0 时），盘亏 = 账面 − 实盘（大于 0 时），另一边写 0。数量、件数各算一次；
        // 实盘或账面缺一个（例如没有辅计量时的件数）就不写。
        static void FillGainLoss(List<string> names, Dictionary<string, string> row, string real, string book,
            string gain, string loss)
        {
            decimal actual;
            decimal booked;
            if (!StockUnits.Dec(CellOf(row, real), out actual) || !StockUnits.Dec(CellOf(row, book), out booked))
            {
                return;
            }
            decimal diff = actual - booked;
            Put(names, row, gain, StockUnits.Price(diff > 0m ? diff : 0m));
            Put(names, row, loss, StockUnits.Price(diff < 0m ? -diff : 0m));
        }

        const string CheckMaxIdSql = "select convert(varchar(20), isnull(max(AutoID), 0)) from CheckVouchs where ID=?";
        const string CheckCountSql = "select convert(varchar(20), count(*)) from CheckVouchs where ID=?";
        // 单行盘盈盘亏核对：实盘非空时核对盘盈、盘亏均 >= 0 且 (盘盈 - 盘亏) = (实盘 - 账面)；
        // 实盘为空（iCVCQuantity IS NULL，U8 客户端盘点进行中未录入实盘的常见状态）时按 U8 语义跳过实盘减账面，只要求盘盈/盘亏为 0 或空。
        const string CheckBadExpr = "case when iCVCQuantity is null"
            + " then (case when abs(isnull(iAdInQuantity, 0)) > 0.000001 or abs(isnull(iAdOutQuantity, 0)) > 0.000001 then 1 else 0 end)"
            + " else (case when isnull(iAdInQuantity, 0) < 0 or isnull(iAdOutQuantity, 0) < 0"
            + " or abs((isnull(iAdInQuantity, 0) - isnull(iAdOutQuantity, 0)) - (iCVCQuantity - isnull(iCVQuantity, 0))) > 0.000001"
            + " then 1 else 0 end) end";
        const string CheckAggSelect = "select convert(varchar(20), count(*)) as cnt,"
            + " convert(varchar(20), isnull(sum(" + CheckBadExpr + "), 0)) as bad from CheckVouchs where ID=?";
        const int CheckChunk = 100;

        // 盘点单修改后按实盘与账面重算盘盈盘亏（实测 U8 Update 不会自动重算 iAdInQuantity / iAdOutQuantity）。
        // needBook 为 true（新增行且未填账面数量，或已有行改了批号 / 自由项且未显式给账面数量）时按 CurrentStock 重取账面数量。
        internal static void TouchCheckRow(object conn, object dom, object row, List<string> names, string wh, bool needBook)
        {
            if (needBook && DomRows.Get(row, "iCVQuantity").Trim().Length == 0)
            {
                Dictionary<string, string> tmp = RowMap();
                tmp["cInvCode"] = DomRows.Get(row, "cInvCode").Trim();
                tmp["cCVBatch"] = DomRows.Get(row, "cCVBatch").Trim();
                for (int i = 1; i <= 10; i++)
                {
                    string k = "cFree" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    tmp[k] = DomRows.Get(row, k).Trim();
                }
                FillBook(conn, names, tmp, wh);
                string book = CellOf(tmp, "iCVQuantity");
                if (book.Length > 0)
                {
                    SetCell(dom, row, "iCVQuantity", book, names);
                }
            }
            UpdateGainLoss(dom, row, names, new string[] { "iCVCQuantity", "iCVQuantity", "iAdInQuantity", "iAdOutQuantity" });
            UpdateGainLoss(dom, row, names, new string[] { "iCVCNum", "iCVNum", "iAdInNum", "iAdOutNum" });
        }

        // 修改后的整张表体核对重复键（存货 + 批号 + 自由项 1–10，跳过 editprop=D）。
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
                    Dictionary<string, string> map = RowMap();
                    map["cInvCode"] = DomRows.Get(rows[i], "cInvCode").Trim();
                    map["cCVBatch"] = DomRows.Get(rows[i], "cCVBatch").Trim();
                    for (int f = 1; f <= 10; f++)
                    {
                        string k = "cFree" + f.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        map[k] = DomRows.Get(rows[i], k).Trim();
                    }
                    pairs.Add(new string[] { CheckKey(map) });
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

        // 挂载盘点单提交前核对：只核对本次修改（editedIds）与新增（addedCount）的行，以 SQL 聚合执行、无行数截断；
        // 未触及的行及实盘为空（盘点进行中）的行不误报。
        internal static void WrapCheckVerify(StockAt at, int id, List<int> editedIds, int addedCount)
        {
            int maxBefore = 0;
            StockCheck innerBefore = at.Before;
            StockCheck innerAfter = at.After;
            at.Before = delegate(object conn)
            {
                if (innerBefore != null)
                {
                    innerBefore(conn);
                }
                if (addedCount > 0)
                {
                    maxBefore = CoRows.AsId(Rows.Scalar(conn, CheckMaxIdSql, new object[] { id }));
                }
            };
            at.After = delegate(object conn)
            {
                if (innerAfter != null)
                {
                    innerAfter(conn);
                }
                VerifyCheckTouched(conn, id, editedIds, addedCount, maxBefore);
            };
        }

        static void VerifyCheckTouched(object conn, int id, List<int> editedIds, int addedCount, int maxBefore)
        {
            int total = CoRows.AsId(Rows.Scalar(conn, CheckCountSql, new object[] { id }));
            if (total <= 0)
            {
                throw new BridgeException(409, "u8_rejected", "盘点单保存后读不到明细行，已回滚");
            }
            VerifyEditedChunks(conn, id, editedIds);
            if (addedCount > 0)
            {
                Dictionary<string, object> row = Rows.One(conn, CheckAggSelect + " and AutoID>?", new object[] { id, maxBefore });
                CheckAggResult(row, addedCount);
            }
        }

        static void VerifyEditedChunks(object conn, int id, List<int> editedIds)
        {
            if (editedIds == null || editedIds.Count == 0)
            {
                return;
            }
            int pos = 0;
            while (pos < editedIds.Count)
            {
                int take = Math.Min(CheckChunk, editedIds.Count - pos);
                object[] args = new object[take + 1];
                args[0] = id;
                string[] qs = new string[take];
                for (int i = 0; i < take; i++)
                {
                    args[i + 1] = editedIds[pos + i];
                    qs[i] = "?";
                }
                string sql = CheckAggSelect + " and AutoID in (" + string.Join(",", qs) + ")";
                CheckAggResult(Rows.One(conn, sql, args), take);
                pos += take;
            }
        }

        static void CheckAggResult(Dictionary<string, object> row, int expectedCount)
        {
            int cnt = row == null ? 0 : CoRows.AsId(CoRows.Col(row, "cnt"));
            int bad = row == null ? 1 : CoRows.AsId(CoRows.Col(row, "bad"));
            if (cnt != expectedCount || bad != 0)
            {
                throw new BridgeException(409, "u8_rejected", "盘点单保存后盘盈盘亏数量与账面、实盘不一致，已回滚");
            }
        }

        static void UpdateGainLoss(object dom, object row, List<string> names, string[] cols)
        {
            decimal actual;
            decimal booked;
            if (!StockUnits.Dec(DomRows.Get(row, cols[0]), out actual) || !StockUnits.Dec(DomRows.Get(row, cols[1]), out booked))
            {
                return;
            }
            decimal diff = actual - booked;
            SetCell(dom, row, cols[2], StockUnits.Price(diff > 0m ? diff : 0m), names);
            SetCell(dom, row, cols[3], StockUnits.Price(diff < 0m ? -diff : 0m), names);
        }

        // U8 的 DMO：同一仓库只能有一张未审核的盘点单。
        internal static void RefuseOpenCheck(object conn, string wh)
        {
            if (Rows.Scalar(conn, OpenCheckSql, new object[] { wh ?? "" }) != null)
            {
                throw new BridgeException(409, "state_mismatch", "该仓库已有未审核的盘点单");
            }
        }

        // U8 的 DMO 也拒绝存货、批号、自由项都相同的行。pairs 的第 0 项是 CheckKey。
        static void CheckNoDup(List<string[]> pairs)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < pairs.Count; i++)
            {
                if (!seen.Add(pairs[i][0]))
                {
                    throw new BridgeException(400, "bad_request", "盘点单不能有存货、批号和自由项都相同的行");
                }
            }
        }
    }
}
