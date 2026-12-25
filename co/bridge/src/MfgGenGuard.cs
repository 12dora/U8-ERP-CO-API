using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 材料出库、产成品入库的来源累计数核对，都在保存 / 删除的同一事务里：保存前按固定顺序锁来源行（MfgSrcLock）、读累计数（按来源行汇总本单各行），
    // 保存后重读，变化不等于本次数量就回滚（409）。红字行数量为负，累计数相应减少。
    // 超量规则（唯一一处）：产成品入库只在库存选项 ST.bOverMPIn（允许超生产订单入库）关闭时按来源剩余拦，
    // 打开时交给 U8 按存货的入库超额上限查；产品检验单、合并来源、生产订单三种来源同一口径，修改（StockEditSrc）也用它。
    internal static partial class MfgGen
    {
        const string OverText = "超过可生单数量";
        // 检验单、合并检验来源的可入库数量：合格 + 让步接收。生单、修改共用。
        internal const string CheckCap = "isnull(FREGQUANTITY,0)+isnull(FCONQUANTIY,0)";
        const string LevelIss = "select convert(varchar(40), isnull(IssQty,0)) as Now, convert(varchar(40), isnull(Qty,0)) as Cap"
            + " from mom_moallocate with (updlock, holdlock) where AllocateId=?";
        const string LevelRep = "select convert(varchar(40), isnull(ReplenishQty,0)) as Now, '0' as Cap"
            + " from mom_moallocate with (updlock, holdlock) where AllocateId=?";
        const string LevelMo = "select convert(varchar(40), isnull(QualifiedInQty,0)) as Now, convert(varchar(40), isnull(Qty,0)) as Cap"
            + " from mom_orderdetail with (updlock, holdlock) where MoDId=?";
        const string LevelCheck = "select convert(varchar(40), isnull(FsumQuantity,0)) as Now,"
            + " convert(varchar(40), " + CheckCap + ") as Cap"
            + " from QMCHECKVOUCHER with (updlock, holdlock) where ID=?";
        const string LevelMerge = "select convert(varchar(40), isnull(FSUMQUANTITY,0)) as Now,"
            + " convert(varchar(40), " + CheckCap + ") as Cap"
            + " from QMMergeCheckDetail with (updlock, holdlock) where AUTOID=?";
        // 删除：本单各行的来源行。合并来源只认确实属于该检验单的 imergecheckautoid（非合并行是 -1 或 0）。
        const string InRowSql = "select convert(varchar(20), b.iMPoIds) as MoDId, convert(varchar(20), b.iCheckIdBaks) as CheckId,"
            + " convert(varchar(20), m.AUTOID) as MergeId, convert(varchar(40), isnull(b.iQuantity,0)) as Qty from rdrecords10 b"
            + " left join QMMergeCheckDetail m on m.AUTOID=b.imergecheckautoid and m.ID=b.iCheckIdBaks and b.imergecheckautoid>0"
            + " where b.ID=?";
        const string OutRowSql = "select convert(varchar(20), b.iMPoIds) as AllocateId, convert(varchar(40), isnull(b.iQuantity,0)) as Qty,"
            + " convert(varchar(5), isnull(h.bIsComplement,0)) as Supplement"
            + " from rdrecords11 b join rdrecord11 h on h.ID=b.ID join mom_moallocate a on a.AllocateId=b.iMPoIds where b.ID=?";

        // true：产成品入库不按来源剩余拦，由 U8 判断。
        internal static bool OverAllowed(object conn)
        {
            return AccOption.Bool(conn, "ST", "bOverMPIn", false);
        }

        internal static void RequireLeft(bool capped, decimal qty, decimal left)
        {
            if (capped && StockUnits.QtyOver(qty, left))
            {
                throw new BridgeException(409, "state_mismatch", OverText);
            }
        }

        static void GuardOut(MfgJob job)
        {
            LevelGuard guard = new LevelGuard();
            MfgLevel iss = guard.Level(MfgSrcLock.Component, LevelIss, "生产订单子件已领数量", false);
            MfgLevel rep = guard.Level(MfgSrcLock.Component, LevelRep, "生产订单子件补料数量", false);
            SubGuard subs = new SubGuard(job);
            for (int i = 0; i < job.Lines.Count; i++)
            {
                MfgLine line = job.Lines[i];
                if (line.Sub == null)
                {
                    iss.Plus(line.Id, job.Sign * line.Qty);
                    rep.Plus(job.Supplement ? line.Id : 0, job.Sign * line.Qty);
                    continue;
                }
                guard.Locks.Add(MfgSrcLock.Component, line.Id);
                subs.Lines.Add(line);
            }
            guard.Install(job);
            job.Before += subs.Before;
            job.After += subs.After;
        }

        static void GuardIn(MfgJob job, bool capped)
        {
            LevelGuard guard = new LevelGuard();
            bool check = job.Source.Name == CheckSource;
            MfgLevel merge = guard.Level(MfgSrcLock.Merge, LevelMerge, "合并来源累计入库数量", capped);
            MfgLevel sum = guard.Level(MfgSrcLock.Check, LevelCheck, "检验单累计入库数量", capped);
            MfgLevel mo = guard.Level(MfgSrcLock.Order, LevelMo, "生产订单合格入库数量", capped && job.Source.Name == MoSource);
            for (int i = 0; i < job.Lines.Count; i++)
            {
                MfgLine line = job.Lines[i];
                decimal qty = job.Sign * line.Qty;
                mo.Plus(CoRows.AsId(CoRows.Col(line.Src, "MoDId")), qty);
                if (check)
                {
                    merge.Plus(line.Merged ? line.Id : 0, qty);
                    sum.Plus(line.SourceId, qty);
                }
                else if (job.Source.Name == RejSrc.Product.Source)
                {
                    guard.Locks.Add(MfgSrcLock.Reject, line.Id);
                    guard.Rejects.Add(new RejLineGuard(RejSrc.Product, line.Id, line.Qty, Num(line.Src, "BaseQty")));
                }
            }
            guard.Install(job);
        }

        // 删除：按本单每一行的来源汇总，核对各累计数都减回去；source 是表头 cSource。
        static void GuardUndo(StockAt at, VoucherKind kind, int rdId, string source)
        {
            UndoGuard undo = new UndoGuard();
            undo.RdId = rdId;
            undo.Outbound = kind.Name == "material_out";
            undo.Check = source == NeedKind(CheckSource).Title;
            undo.Reject = !undo.Outbound && IsRejectSource(source) ? new RejReverse(RejSrc.Product, rdId) : null;
            at.Before = undo.Before;
            at.After = undo.After;
        }

        // 一类来源累计数：来源行主键 → 本次变化量。
        sealed class MfgLevel
        {
            // 来源行所在的表（MfgSrcLock 的常量）。
            public int Table;
            public string Sql;
            public string Title;
            public bool Capped;
            readonly Dictionary<int, decimal> _add = new Dictionary<int, decimal>();
            readonly Dictionary<int, decimal> _expect = new Dictionary<int, decimal>();

            public void Plus(int key, decimal qty)
            {
                if (key <= 0)
                {
                    return;
                }
                decimal sum;
                _add.TryGetValue(key, out sum);
                _add[key] = sum + qty;
            }

            public IEnumerable<int> Keys
            {
                get { return _add.Keys; }
            }

            // must 为 false（删除）时来源行已不存在就不核对。
            public void Before(object conn, bool must)
            {
                foreach (KeyValuePair<int, decimal> kv in _add)
                {
                    Dictionary<string, object> row = SrcLock.SourceRow(conn, Sql, kv.Key, must);
                    if (row == null)
                    {
                        continue;
                    }
                    decimal now = Num(row, "Now");
                    RequireLeft(Capped && kv.Value > 0m, kv.Value, Num(row, "Cap") - now);
                    _expect[kv.Key] = now + kv.Value;
                }
            }

            public void After(object conn, string what)
            {
                foreach (KeyValuePair<int, decimal> kv in _expect)
                {
                    decimal now = Num(Rows.One(conn, Sql, new object[] { kv.Key }) ?? new Dictionary<string, object>(), "Now");
                    if (!StockUnits.QtySame(now, kv.Value))
                    {
                        throw new BridgeException(409, "u8_rejected", what + Title + "（应为 " + Dec(kv.Value) + "，实为 " + Dec(now)
                            + "，标识 " + kv.Key.ToString(CultureInfo.InvariantCulture) + "）");
                    }
                }
            }
        }

        sealed class LevelGuard
        {
            public readonly List<RejLineGuard> Rejects = new List<RejLineGuard>();
            // 各累计数的来源行由 Before 自己加进来；另有要锁的行由调用方加。
            public readonly SrcLock Locks = new MfgSrcLock();
            readonly List<MfgLevel> _levels = new List<MfgLevel>();

            public MfgLevel Level(int table, string sql, string title, bool capped)
            {
                MfgLevel level = new MfgLevel();
                level.Table = table;
                level.Sql = sql;
                level.Title = title;
                level.Capped = capped;
                _levels.Add(level);
                return level;
            }

            public void Install(MfgJob job)
            {
                job.Before = delegate(object conn) { Before(conn, true); };
                job.After = delegate(object conn) { After(conn, "U8 没有回写"); };
            }

            // 先锁全部来源行，再读基准。
            public void Before(object conn, bool must)
            {
                for (int i = 0; i < _levels.Count; i++)
                {
                    Locks.Add(_levels[i].Table, _levels[i].Keys);
                }
                Locks.Take(conn);
                for (int i = 0; i < Rejects.Count; i++)
                {
                    Rejects[i].Before(conn);
                }
                for (int i = 0; i < _levels.Count; i++)
                {
                    _levels[i].Before(conn, must);
                }
            }

            public void After(object conn, string what)
            {
                for (int i = 0; i < _levels.Count; i++)
                {
                    _levels[i].After(conn, what);
                }
                for (int i = 0; i < Rejects.Count; i++)
                {
                    Rejects[i].After(conn);
                }
            }
        }

        sealed class UndoGuard
        {
            public int RdId;
            public bool Outbound;
            public bool Check;
            public RejReverse Reject;
            readonly LevelGuard _guard = new LevelGuard();
            MfgLevel _iss;
            MfgLevel _rep;
            MfgLevel _mo;
            MfgLevel _sum;
            MfgLevel _merge;

            public void Before(object conn)
            {
                _iss = _guard.Level(MfgSrcLock.Component, LevelIss, "生产订单子件已领数量", false);
                _rep = _guard.Level(MfgSrcLock.Component, LevelRep, "生产订单子件补料数量", false);
                _mo = _guard.Level(MfgSrcLock.Order, LevelMo, "生产订单合格入库数量", false);
                _sum = _guard.Level(MfgSrcLock.Check, LevelCheck, "检验单累计入库数量", false);
                _merge = _guard.Level(MfgSrcLock.Merge, LevelMerge, "合并来源累计入库数量", false);
                if (Reject != null)
                {
                    Reject.Before(conn);
                    _guard.Locks.Add(MfgSrcLock.Reject, Reject.Lines);
                }
                List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, Outbound ? OutRowSql : InRowSql, new object[] { RdId });
                for (int i = 0; rows != null && i < rows.Count; i++)
                {
                    Add(rows[i], -Num(rows[i], "Qty"));
                }
                _guard.Before(conn, false);
            }

            void Add(Dictionary<string, object> row, decimal qty)
            {
                if (Outbound)
                {
                    int alloc = CoRows.AsId(CoRows.Col(row, "AllocateId"));
                    _iss.Plus(alloc, qty);
                    _rep.Plus(CoRows.FlagOf(row, "Supplement") ? alloc : 0, qty);
                    return;
                }
                _mo.Plus(CoRows.AsId(CoRows.Col(row, "MoDId")), qty);
                if (Check)
                {
                    _sum.Plus(CoRows.AsId(CoRows.Col(row, "CheckId")), qty);
                    _merge.Plus(CoRows.AsId(CoRows.Col(row, "MergeId")), qty);
                }
            }

            public void After(object conn)
            {
                _guard.After(conn, "U8 没有回退");
                if (Reject != null)
                {
                    Reject.After(conn);
                }
            }
        }
    }
}
