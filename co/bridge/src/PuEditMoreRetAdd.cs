using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 采购退货单修改（PuEditMoreRet）：参照本单已有来源（蓝字到货单或采购订单）新增行，以及事务内可退数量核对。
    internal static partial class PuRet
    {
        const string RetSrcArrsSql = "select distinct convert(varchar(20), p.ID) as SrcId from PU_ArrivalVouchs s"
            + " join PU_ArrivalVouchs p on p.Autoid=s.iCorId where s.ID=? and isnull(s.iCorId,0)>0";
        const string RetSrcPosSql = "select distinct convert(varchar(20), d.POID) as SrcId from PU_ArrivalVouchs s"
            + " join PO_Podetails d on d.ID=s.iPOsID where s.ID=? and isnull(s.iCorId,0)=0 and isnull(s.iPOsID,0)>0";
        const string ArrIdOfLineSql = "select convert(varchar(20), ID) from PU_ArrivalVouchs where Autoid=?";
        const string PoIdOfRetLineSql = "select convert(varchar(20), POID) from PO_Podetails where ID=?";

        sealed class RetAddRun
        {
            public WorkContext Ctx;
            public VoucherKind Kind;
            public int RetId;
            public object Head;
            public object Body;
            public PuEditReq Req;
            public List<string> Schema;
            public int StartRowNo;
        }

        // 追加参照本单已有任一来源的新增行，汇率与缺省税率取目标退货单表头。
        static List<RetKey> ApplyRetAdds(RetAddRun run)
        {
            List<RetKey> added = new List<RetKey>();
            List<PuEditLine> adds = PuEditMore.AddOpsOf(run.Req.Lines);
            if (adds.Count == 0)
            {
                return added;
            }
            HashSet<int> arrIds = LoadSrcSet(run.Ctx.Conn, RetSrcArrsSql, run.RetId);
            HashSet<int> poIds = LoadSrcSet(run.Ctx.Conn, RetSrcPosSql, run.RetId);
            if (arrIds.Count == 0 && poIds.Count == 0)
            {
                throw new BridgeException(409, "state_mismatch", "无来源采购退货单修改不支持参照来源新增行");
            }
            CurrencyCalc fx = CurrencyCalc.Of(run.Ctx.Conn, PuEditMore.HeadText(run.Head, "cexch_name"),
                Rate(PuEditMore.HeadText(run.Head, "iexchrate")));
            string headRate = PuEditMore.HeadText(run.Head, "itaxrate");
            Dictionary<string, RetJob> cache = new Dictionary<string, RetJob>(StringComparer.Ordinal);
            int rowNo = run.StartRowNo;
            for (int i = 0; i < adds.Count; i++)
            {
                RetJob job = MatchRetJob(run, adds[i].SourceLineId, arrIds, poIds, cache);
                RetLine line = LoadRetAddLine(run.Ctx.Conn, job, adds[i], fx, headRate);
                StampAddedRet(run, job, line, adds[i], rowNo);
                rowNo++;
                added.Add(KeyOf(job, line));
            }
            return added;
        }

        static HashSet<int> LoadSrcSet(object conn, string sql, int retId)
        {
            HashSet<int> set = new HashSet<int>();
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, sql, new object[] { retId });
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                int id = CoRows.AsId(CoRows.Col(rows[i], "SrcId"));
                if (id > 0)
                {
                    set.Add(id);
                }
            }
            return set;
        }

        static int LookupSrcId(object conn, string sql, int srcLineId, HashSet<int> allowed)
        {
            if (allowed.Count == 0)
            {
                return 0;
            }
            int id = CoRows.AsId(Rows.Scalar(conn, sql, new object[] { srcLineId }));
            return id > 0 && allowed.Contains(id) ? id : 0;
        }

        static RetJob MatchRetJob(RetAddRun run, int srcLineId, HashSet<int> arrIds, HashSet<int> poIds,
            Dictionary<string, RetJob> cache)
        {
            int srcId = LookupSrcId(run.Ctx.Conn, ArrIdOfLineSql, srcLineId, arrIds);
            bool fromPo = srcId <= 0;
            if (fromPo)
            {
                srcId = LookupSrcId(run.Ctx.Conn, PoIdOfRetLineSql, srcLineId, poIds);
            }
            if (srcId <= 0)
            {
                throw BridgeException.BadField("lines.source_line_id", "来源明细行不存在或不属于本单来源单据");
            }
            string key = (fromPo ? "P:" : "A:") + srcId.ToString(CultureInfo.InvariantCulture);
            RetJob job;
            if (!cache.TryGetValue(key, out job))
            {
                job = MakeRetAddJob(run.Ctx, run.Kind, srcId, fromPo);
                cache[key] = job;
            }
            return job;
        }

        static RetJob MakeRetAddJob(WorkContext ctx, VoucherKind kind, int srcId, bool fromPo)
        {
            RetJob job = new RetJob();
            job.Ctx = ctx;
            job.Kind = kind;
            job.SourceId = srcId;
            job.FromPo = fromPo;
            job.Reject = false;
            job.Src = LoadHead(ctx.Conn, job);
            return job;
        }

        static RetLine LoadRetAddLine(object conn, RetJob job, PuEditLine op, CurrencyCalc fx, string headRate)
        {
            RetLine line = new RetLine();
            line.SrcLine = op.SourceLineId;
            line.Qty = op.Qty;
            line.Src = Rows.One(conn, job.FromPo ? PoLineSql : ArrLineSql, new object[] { line.SrcLine, job.SourceId });
            if (line.Src == null)
            {
                throw BridgeException.BadField("lines.source_line_id", "来源明细行不存在或不属于本单来源单据");
            }
            if (CoRows.Col(line.Src, "LineCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
            line.PoLine = CoRows.AsId(CoRows.Col(line.Src, "PoLine"));
            Units(line, false);
            Dictionary<string, object> priced = PuPriceOverride.Apply(line.Src, op.Raw, fx, false);
            if (!PuPriceOverride.HasEffectivePrice(priced, ""))
            {
                throw new BridgeException(409, "state_mismatch", "来源行没有单价");
            }
            line.Amt = StockGen.PoAmounts(priced, -line.Qty, fx, headRate);
            return line;
        }

        static void StampAddedRet(RetAddRun run, RetJob job, RetLine line, PuEditLine op, int rowNo)
        {
            string wh;
            job.Wh = op.Fields.TryGetValue("cwhcode", out wh) ? wh : "";
            object row = DomRows.AddRow(run.Body);
            try
            {
                StampLine(job, line, rowNo, run.Body, row, run.Schema);
                Put(run.Body, row, run.Schema, "id", run.RetId.ToString(CultureInfo.InvariantCulture));
                PuEditMore.WriteLineFields(run.Body, row, PuEditMore.WithoutWh(op.Fields), run.Schema);
            }
            finally
            {
                ComUtil.ReleaseOne(row);
            }
        }

        static RetKey KeyOf(RetJob job, RetLine line)
        {
            RetKey key = new RetKey();
            key.Source = job.FromPo ? "purchase_order" : "arrival";
            key.Src = line.SrcLine;
            key.Po = line.PoLine;
            // drops 口径是减少量为正，新增行是增加量，所以记为负值，与方向 −1 相乘即得 +Qty。
            key.Qty = -line.Qty;
            return key;
        }

        // 事务内加锁检查：退货量净增加的来源行不能超过可退数量（或到货拒收的可拒收数量），订单行不能超过净到货 iArrQTY。
        static void CheckRetCaps(object conn, VoucherKind kind, List<RetKey> keys)
        {
            Dictionary<int, decimal> arrInc = new Dictionary<int, decimal>();
            Dictionary<int, decimal> poInc = new Dictionary<int, decimal>();
            for (int i = 0; i < keys.Count; i++)
            {
                decimal inc = -keys[i].Qty;
                if (keys[i].Source == "arrival" || keys[i].Source == RejectKind)
                {
                    AddTo(arrInc, keys[i].Src, inc);
                }
                if (keys[i].Po > 0 && keys[i].Source != RejectKind)
                {
                    AddTo(poInc, keys[i].Po, inc);
                }
            }
            string arrSql = Reject(kind) ? RejLeftSql : ArrLeftSql;
            string arrMsg = Reject(kind) ? "超过可拒收数量" : "超过可退货数量";
            RequireCap(conn, arrInc, arrSql, arrMsg);
            RequireCap(conn, poInc, PoLeftSql, "超过采购订单行可退货数量");
        }

        static void AddTo(Dictionary<int, decimal> map, int key, decimal delta)
        {
            if (key <= 0)
            {
                return;
            }
            decimal sum;
            map.TryGetValue(key, out sum);
            map[key] = sum + delta;
        }

        static void RequireCap(object conn, Dictionary<int, decimal> inc, string sql, string msg)
        {
            foreach (KeyValuePair<int, decimal> kv in inc)
            {
                if (kv.Value <= 0m)
                {
                    continue;
                }
                decimal left = PuInv.Num(Rows.Scalar(conn, sql, new object[] { kv.Key }));
                if (StockUnits.QtyOver(kv.Value, left))
                {
                    throw new BridgeException(409, "state_mismatch", msg);
                }
            }
        }
    }
}
