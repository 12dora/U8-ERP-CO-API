using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // SavePositionByTempTable 的临时表：列与 U8 自己用的相同（USERPCO 保存序列号货位时的建表语句），editprop 1 为要写的记录、
    // -1 为要去掉的记录（autoid 是原记录、数量取反）。货位以外的列取自明细行和表头，规则同 U8 按表体货位写记录时。
    internal static class StockPosTemp
    {
        internal const string Table = "#u8co_positions";

        const string Copied = "cbatch,cfree1,cfree2,cfree3,cfree4,cfree5,cfree6,cfree7,cfree8,cfree9,cfree10,dvdate,cassunit,"
            + "cbvencode,dmadedate,imassdate,cmassunit,iexpiratdatecalcu,cexpirationdate,dexpirationdate";
        const string Ledger = "rdsid,rdid,cwhcode,cposcode,cinvcode,iquantity,inum,cmemo,chandler,ddate,brdflag,csource,"
            + "itrackid,cvouchtype,cinvouchtype,cvmivencode,cverifier,dveridate,dvouchdate," + Copied;

        // 列类型照 InvPosition；先建空表（不带参数的语句才能让临时表留在连接上）。
        const string CreateSql = "SET NOCOUNT ON; IF OBJECT_ID('tempdb.." + Table + "') IS NOT NULL DROP TABLE " + Table + "; "
            + "SELECT identity(int,1,1) AS iId, convert(int,0) AS editprop, convert(int,AutoID) AS autoid," + Ledger
            + " INTO " + Table + " FROM InvPosition WHERE 1=2; SET NOCOUNT OFF;";
        const string OldSql = "INSERT INTO " + Table + "(editprop,autoid," + Ledger + ") SELECT -1,AutoID," + Ledger
            + " FROM InvPosition WHERE RdID=? AND cvouchtype=? AND RdsID=? AND isnull(cSource,N'')=N''";
        const string NegateSql = "UPDATE " + Table + " SET iquantity=-iquantity,inum=-inum WHERE editprop=-1";

        const string CheckSql = "select cPosCode as pos, cWhCode as wh, convert(varchar(40),isnull(iQuantity,0)) as qty,"
            + " convert(varchar(40),iNum) as num, convert(varchar(5),isnull(bRdFlag,0)) as flag"
            + " from InvPosition where RdID=? and cvouchtype=? and RdsID=?";

        // 货位记录里照抄明细行的列（小写列名）。
        internal static bool CopiesLine(string low)
        {
            return Array.IndexOf(Copied.Split(','), low) >= 0;
        }

        internal static string NewSql(VoucherKind kind)
        {
            return "INSERT INTO " + Table + "(editprop,autoid," + Ledger + ") SELECT 1,0,b.AutoID,b.ID,h.cWhCode,?,b.cInvCode,"
                + "convert(decimal(38,6),?),convert(decimal(38,6),?),h.cMemo,?,h.dDate,h.bRdFlag,N'',"
                + "case when isnull(i.bTrack,0)=1 then case when isnull(b.cVouchCode,0)=0 then b.AutoID else b.cVouchCode end else 0 end,"
                + "h.cVouchType,case when i.bTrack=1 and isnull(b.cInVouchType,N'')=N'' then h.cVouchType else b.cInVouchType end,"
                + "case when w.bProxyWh=1 then b.cvmivencode else N'' end,h.cHandler,h.dVeriDate,h.dDate,b."
                + Copied.Replace(",", ",b.") + " FROM " + kind.BodyTable + " b INNER JOIN " + kind.HeadTable + " h ON h.ID=b.ID"
                + " INNER JOIN Inventory i ON i.cInvCode=b.cInvCode INNER JOIN Warehouse w ON w.cWhCode=h.cWhCode"
                + " WHERE b.ID=? AND b.AutoID=?";
        }

        public static void Fill(object conn, VoucherKind kind, int id, List<StockPosTarget> targets, string handler)
        {
            UnwriteoffSql.Run(conn, CreateSql);
            string sql = NewSql(kind);
            for (int i = 0; i < targets.Count; i++)
            {
                StockPosTarget t = targets[i];
                GlSql.Exec(conn, OldSql, new object[] { id, kind.StType, t.Line });
                decimal?[] nums = StockPosLines.Nums(t);
                for (int k = 0; k < t.Recs.Length; k++)
                {
                    GlSql.Exec(conn, sql, new object[]
                    {
                        t.Recs[k].Pos, Text(StockPosLines.Signed(t, t.Recs[k])), nums[k].HasValue ? Text(nums[k].Value) : null,
                        handler ?? "", id, t.Line
                    });
                }
            }
            UnwriteoffSql.Run(conn, NegateSql);
        }

        // 只装一行原有的记录：去掉这一行的全部货位。
        public static void FillOld(object conn, VoucherKind kind, int id, int line)
        {
            UnwriteoffSql.Run(conn, CreateSql);
            GlSql.Exec(conn, OldSql, new object[] { id, kind.StType, line });
            UnwriteoffSql.Run(conn, NegateSql);
        }

        public static void Drop(object conn)
        {
            UnwriteoffSql.Run(conn, "DROP TABLE " + Table);
        }

        // 写后回读：该行的货位记录与请求逐条一致（仓库方向、货位、数量、件数）。
        public static void Confirm(object conn, VoucherKind kind, int id, StockPosTarget target)
        {
            List<Dictionary<string, object>> rows = Rows.Query(conn, CheckSql,
                new object[] { id, kind.StType, target.Line }, StockPosReq.Max + 1);
            if (!Matches(rows, target, StockPosVerify.RdFlagOf(kind)))
            {
                throw new BridgeException(409, "u8_rejected", "U8 保存后的货位记录与请求不一致，已回滚");
            }
        }

        internal static bool Matches(List<Dictionary<string, object>> rows, StockPosTarget target, int flag)
        {
            if (rows == null || rows.Count != target.Recs.Length)
            {
                return false;
            }
            decimal?[] nums = StockPosLines.Nums(target);
            for (int k = 0; k < target.Recs.Length; k++)
            {
                Dictionary<string, object> row = rows.Find(delegate(Dictionary<string, object> r)
                {
                    return string.Equals(CoRows.Col(r, "pos"), target.Recs[k].Pos, StringComparison.OrdinalIgnoreCase);
                });
                if (row == null || CoRows.Col(row, "flag") != flag.ToString(CultureInfo.InvariantCulture)
                    || !Same(row, StockPosLines.Signed(target, target.Recs[k]), nums[k] ?? 0m))
                {
                    return false;
                }
            }
            return true;
        }

        static bool Same(Dictionary<string, object> row, decimal wantQty, decimal wantNum)
        {
            decimal qty;
            decimal num;
            bool read = StockUnits.Dec(CoRows.Col(row, "qty"), out qty);
            StockUnits.Dec(CoRows.Col(row, "num"), out num);
            return read && StockUnits.QtySame(qty, wantQty) && StockUnits.QtySame(num, wantNum);
        }

        // 已保存的行：数量、件数取库里的值。
        public static StockPosTarget Load(object conn, VoucherKind kind, int line, StockPosRec[] recs, string at)
        {
            Dictionary<string, object> row = Rows.One(conn, "select convert(varchar(40),iQuantity) as qty, convert(varchar(40),iNum) as num,"
                + string.Join(",", StockPosRead.LineColumns) + " from "
                + kind.BodyTable + " where " + kind.LineIdColumn + "=?", new object[] { line });
            StockPosTarget target = new StockPosTarget();
            target.At = at;
            target.Line = line;
            target.Recs = recs;
            target.Num = CoRows.Col(row, "num");
            if (!StockUnits.Dec(CoRows.Col(row, "qty"), out target.Qty))
            {
                throw new BridgeException(409, "u8_rejected", "读不到明细行数量，货位没有保存");
            }
            StockPosReq.RequireSum(recs, target.Qty, at);
            StockPosReq.RequireSame(recs, delegate(string name) { return CoRows.Col(row, name); }, at);
            return target;
        }

        public static int LastLine(object conn, VoucherKind kind, int id)
        {
            List<int> all = LinesAfter(conn, kind, id, 0);
            return all.Count == 0 ? 0 : all[all.Count - 1];
        }

        // 行主键大于 after 的明细行，按主键排序（U8 按表体 DOM 的次序分配主键）。
        public static List<int> LinesAfter(object conn, VoucherKind kind, int id, int after)
        {
            string key = kind.LineIdColumn;
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, "select " + key + " as k from " + kind.BodyTable
                + " where " + kind.BodyFk + "=? and " + key + ">? order by " + key, new object[] { id, after });
            List<int> lines = new List<int>();
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                lines.Add(CoRows.AsId(CoRows.Col(rows[i], "k")));
            }
            return lines;
        }

        static string Text(decimal value)
        {
            return value.ToString("0.######", CultureInfo.InvariantCulture);
        }
    }
}
