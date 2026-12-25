using System.Collections.Generic;

namespace U8Co
{
    // 材料出库参照领料申请单的事务内核对（同调拨单参照调拨申请单 StockGenTrGuard）：
    // 保存前加锁重读申请单表头、各行（未审核、已关闭、可生单数量）与子件订单行状态；保存后核对新单据的行都带 iMaIDs、
    // 申请单行 fOutQuantity 加了本次数量，来自子件的行另核对 mom_moallocate.IssQty 加了本次数量。
    // 删除这类材料出库单时核对 fOutQuantity 退回（AppUndo，MfgGen.Delete 经 GuardDel 调用）。核对失败回滚并 409。
    internal static partial class MfgGen
    {
        const string AppLockHeadSql = "select cHandler, cCloser from MaterialAppVouch with (updlock, holdlock) where ID=?";
        const string AppLockLineSql = "select b.cBCloser, convert(varchar(40), b.iQuantity) as Qty,"
            + " convert(varchar(40), isnull(b.fOutQuantity,0)) as OutQty"
            + " from MaterialAppVouchs b with (updlock, holdlock) where b.AutoID=?";
        const string AppOutSql = "select convert(varchar(40), isnull(fOutQuantity,0)) from MaterialAppVouchs where AutoID=?";
        const string AllocLockSql = "select convert(varchar(40), isnull(a.IssQty,0)) as Iss, convert(varchar(10), d.Status) as Status"
            + " from mom_moallocate a with (updlock, holdlock) join mom_orderdetail d on d.MoDId=a.MoDId where a.AllocateId=?";
        const string AllocIssSql = "select convert(varchar(40), isnull(IssQty,0)) from mom_moallocate where AllocateId=?";
        const string OutLinkedSql = "select count(*) from rdrecords11 where ID=? and iMaIDs=?";
        const string OutUsedSql = "select convert(varchar(20), iMaIDs) as Line, convert(varchar(40), sum(isnull(iQuantity,0))) as Qty"
            + " from rdrecords11 where ID=? and isnull(iMaIDs,0)<>0 group by iMaIDs";

        // 删除参照领料申请单的材料出库单：核对申请单行累计出库数量退回。
        static void GuardAppUndo(StockAt at, int rdId)
        {
            AppUndo undo = new AppUndo();
            undo.RdId = rdId;
            at.Before = undo.Before;
            at.After = undo.After;
        }

        sealed class AppGuard
        {
            readonly MfgJob _job;
            readonly int _appId;
            readonly bool _over;
            readonly List<decimal> _out = new List<decimal>();
            readonly Dictionary<int, decimal> _iss = new Dictionary<int, decimal>();

            public AppGuard(MfgJob job, int appId, bool over)
            {
                _job = job;
                _appId = appId;
                _over = over;
            }

            // 来源行先按固定顺序加锁（MfgSrcLock），再读。
            void Lock(object conn)
            {
                SrcLock locks = new MfgSrcLock().Add(MfgSrcLock.App, _appId);
                for (int i = 0; i < _job.Lines.Count; i++)
                {
                    locks.Add(MfgSrcLock.AppLine, _job.Lines[i].Id)
                        .Add(MfgSrcLock.Component, CoRows.AsId(CoRows.Col(_job.Lines[i].Src, "AllocateId")));
                }
                locks.Take(conn);
            }

            public void Before(object conn)
            {
                Lock(conn);
                Dictionary<string, object> head = Rows.One(conn, AppLockHeadSql, new object[] { _appId });
                if (head == null || CoRows.Col(head, "cHandler").Length == 0)
                {
                    throw new BridgeException(409, "state_mismatch", "领料申请单未审核");
                }
                if (CoRows.Col(head, "cCloser").Length > 0)
                {
                    throw new BridgeException(409, "state_mismatch", "领料申请单已关闭");
                }
                for (int i = 0; i < _job.Lines.Count; i++)
                {
                    MfgLine line = _job.Lines[i];
                    Dictionary<string, object> row = Rows.One(conn, AppLockLineSql, new object[] { line.Id });
                    if (row == null)
                    {
                        throw new BridgeException(409, "state_mismatch", "领料申请单行不存在");
                    }
                    RequireAppLeft(row, line.Qty, _over);
                    _out.Add(Num(row, "OutQty"));
                    LockAlloc(conn, line);
                }
            }

            void LockAlloc(object conn, MfgLine line)
            {
                int alloc = CoRows.AsId(CoRows.Col(line.Src, "AllocateId"));
                if (alloc <= 0)
                {
                    return;
                }
                Dictionary<string, object> row = Rows.One(conn, AllocLockSql, new object[] { alloc });
                if (row == null)
                {
                    throw new BridgeException(409, "state_mismatch", "生产订单子件不存在");
                }
                RequireReleased(CoRows.Col(row, "Status"));
                decimal sum;
                if (!_iss.TryGetValue(alloc, out sum))
                {
                    sum = Num(row, "Iss");
                }
                _iss[alloc] = sum + line.Qty;
            }

            public void After(object conn)
            {
                int rdId = _job.NewId;
                for (int i = 0; i < _job.Lines.Count; i++)
                {
                    MfgLine line = _job.Lines[i];
                    if (Num(Rows.Scalar(conn, OutLinkedSql, new object[] { rdId, line.Id })) < 1m)
                    {
                        throw new BridgeException(409, "u8_rejected", "新材料出库单的行没有指向领料申请单行（iMaIDs）");
                    }
                    decimal now = Num(Rows.Scalar(conn, AppOutSql, new object[] { line.Id }));
                    if (!StockUnits.QtySame(now, _out[i] + line.Qty))
                    {
                        throw Mismatch("U8 没有回写领料申请单累计出库数量", _out[i], now);
                    }
                }
                foreach (KeyValuePair<int, decimal> kv in _iss)
                {
                    decimal iss = Num(Rows.Scalar(conn, AllocIssSql, new object[] { kv.Key }));
                    if (!StockUnits.QtySame(iss, kv.Value))
                    {
                        throw Mismatch("U8 没有回写生产订单子件已领数量", kv.Value, iss);
                    }
                }
            }
        }

        sealed class AppUndo
        {
            public int RdId;
            readonly List<int> _ids = new List<int>();
            readonly List<decimal> _expect = new List<decimal>();

            public void Before(object conn)
            {
                List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, OutUsedSql, new object[] { RdId });
                SrcLock locks = new MfgSrcLock();
                for (int i = 0; rows != null && i < rows.Count; i++)
                {
                    locks.Add(MfgSrcLock.AppLine, CoRows.AsId(CoRows.Col(rows[i], "Line")));
                }
                locks.Take(conn);
                for (int i = 0; rows != null && i < rows.Count; i++)
                {
                    int id = CoRows.AsId(CoRows.Col(rows[i], "Line"));
                    Dictionary<string, object> row = Rows.One(conn, AppLockLineSql, new object[] { id });
                    if (row == null)
                    {
                        continue;
                    }
                    _ids.Add(id);
                    _expect.Add(Num(row, "OutQty") - Num(CoRows.Col(rows[i], "Qty")));
                }
            }

            public void After(object conn)
            {
                for (int i = 0; i < _ids.Count; i++)
                {
                    decimal now = Num(Rows.Scalar(conn, AppOutSql, new object[] { _ids[i] }));
                    if (!StockUnits.QtySame(now, _expect[i]))
                    {
                        throw Mismatch("U8 没有回退领料申请单累计出库数量", _expect[i], now);
                    }
                }
            }
        }
    }
}
