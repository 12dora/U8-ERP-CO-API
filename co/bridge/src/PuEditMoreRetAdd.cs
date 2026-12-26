using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 采购退货单修改（PuEditMoreRet）：参照蓝字到货单或采购订单新增行（可以是本单还没有引用的单据），以及生单和修改共用的事务内可退数量核对。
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

        // 追加参照来源的新增行：本单还没引用的来源须与本单来源同类，并与本单表头同供应商、币种、汇率、业务类型（PuGenSame）；汇率与缺省税率取目标退货单表头。
        static void ApplyRetAdds(RetAddRun run)
        {
            List<PuEditLine> adds = PuEditMore.AddOpsOf(run.Req.Lines);
            if (adds.Count == 0)
            {
                return;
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
            }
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

        // source_line_id 是到货行 Autoid 还是订单行 ID：先看属于本单已有来源的哪一类；都不是时按本单来源的类型找另一张单据，
        // 本单两类来源都有时无从判断，不收。
        static RetJob MatchRetJob(RetAddRun run, int srcLineId, HashSet<int> arrIds, HashSet<int> poIds,
            Dictionary<string, RetJob> cache)
        {
            int arr = arrIds.Count == 0 ? 0 : CoRows.AsId(Rows.Scalar(run.Ctx.Conn, ArrIdOfLineSql, new object[] { srcLineId }));
            int po = poIds.Count == 0 ? 0 : CoRows.AsId(Rows.Scalar(run.Ctx.Conn, PoIdOfRetLineSql, new object[] { srcLineId }));
            bool known = arrIds.Contains(arr) || poIds.Contains(po);
            bool fromPo = !arrIds.Contains(arr) && po > 0;
            int srcId = fromPo ? po : arr;
            if (srcId <= 0 || (!known && arrIds.Count > 0 && poIds.Count > 0))
            {
                throw BridgeException.BadField("lines.source_line_id", "来源明细行不存在或不属于本单来源单据");
            }
            return CachedRetJob(run, srcId, fromPo, known, cache);
        }

        // 来源单据的表头每张只取一次；不是本单已有来源的，表头条件须与本单一致。
        static RetJob CachedRetJob(RetAddRun run, int srcId, bool fromPo, bool known, Dictionary<string, RetJob> cache)
        {
            string key = (fromPo ? "P:" : "A:") + srcId.ToString(CultureInfo.InvariantCulture);
            RetJob job;
            if (!cache.TryGetValue(key, out job))
            {
                job = MakeRetAddJob(run.Ctx, run.Kind, srcId, fromPo);
                if (!known)
                {
                    PuArr.HeadOf(run.Head).Require(PuGenSame.Of(job.Src), PuGenSame.ThisDoc);
                }
                DocMark.Source(fromPo ? "purchase_order" : "arrival", srcId);
                cache[key] = job;
            }
            return job;
        }

        static RetJob MakeRetAddJob(WorkContext ctx, VoucherKind kind, int srcId, bool fromPo)
        {
            RetJob job = new RetJob();
            job.Ctx = ctx;
            job.Kind = kind;
            job.Sources = GenSources.Of(null, srcId, null);
            job.FromPo = fromPo;
            job.Reject = false;
            job.Src = LoadHead(ctx.Conn, job, srcId);
            return job;
        }

        static RetLine LoadRetAddLine(object conn, RetJob job, PuEditLine op, CurrencyCalc fx, string headRate)
        {
            RetLine line = new RetLine();
            line.SrcLine = op.SourceLineId;
            line.Qty = op.Qty;
            line.Src = Rows.One(conn, job.FromPo ? PoLineSql : ArrLineSql, new object[] { line.SrcLine, job.Sources[0].Id });
            if (line.Src == null)
            {
                throw BridgeException.BadField("lines.source_line_id", "来源明细行不存在或不属于本单来源单据");
            }
            if (CoRows.Col(line.Src, "LineCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
            line.PoLine = CoRows.AsId(CoRows.Col(line.Src, "PoLine"));
            line.Aux = PuSrcUnit.OfSource(line.Src, line.Qty, op.Raw);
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

        // 生单和修改共用：退货量净增加（回写计划按账套小数位舍入后）的来源行不能超过可退数量（到货单：iQuantity − fRetQuantity；
        // 订单：PoLeftExpr；到货拒收单：可拒收数量 RejLeftExpr），退货单的订单行不能超过净到货 iArrQTY。来源行已由 PuMoves 锁住。
        static void CheckRetCaps(object conn, VoucherKind kind, List<PuMoves.Cell> cells)
        {
            RequireCap(conn, PuMoves.Net(cells, true), Reject(kind) ? RejLeftSql : ArrLeftSql, Reject(kind) ? "超过可拒收数量" : "超过可退货数量");
            if (!Reject(kind))
            {
                RequireCap(conn, PuMoves.Net(cells, false), PoLeftSql, "超过采购订单行可退货数量");
            }
        }

        // net 是单据数量的净增加，红字行为负：多退时小于 0。
        static void RequireCap(object conn, Dictionary<int, decimal> net, string sql, string msg)
        {
            foreach (KeyValuePair<int, decimal> kv in net)
            {
                if (kv.Value >= 0m)
                {
                    continue;
                }
                decimal left = PuInv.Num(Rows.Scalar(conn, sql, new object[] { kv.Key }));
                if (StockUnits.QtyOver(-kv.Value, left))
                {
                    throw new BridgeException(409, "state_mismatch", msg);
                }
            }
        }
    }
}
