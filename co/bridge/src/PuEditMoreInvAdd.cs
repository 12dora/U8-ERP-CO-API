using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 采购发票修改（PuEditMoreInv）：参照本发票已有来源入库单新增行，以及事务内可开票数量与回写核对。
    internal static partial class PuInv
    {
        const string RdIdsByInvSql = "select distinct convert(varchar(20), r.ID) as RdId from PurBillVouchs b"
            + " join rdrecords01 r on r.AutoID=b.RdsId where b.PBVID=? and isnull(b.RdsId,0)>0";
        const string RdIdByCodeSql = "select top 1 convert(varchar(20), ID) from RdRecord01 where cCode=?";
        const string RdIdOfLineSql = "select convert(varchar(20), ID) from rdrecords01 where AutoID=?";
        const string RdQtyLockSql = "select convert(varchar(40), isnull(iQuantity,0)) as Qty,"
            + " convert(varchar(40), isnull(iSumBillQuantity,0)) as Billed from rdrecords01 with (updlock, holdlock) where AutoID=?";

        // 校验普通发票税率（不能改非 0 税率）。
        static void CheckPlainEditTax(PuEditReq req, string billType)
        {
            if (billType != "02")
            {
                return;
            }
            for (int i = 0; i < req.Lines.Count; i++)
            {
                if (req.Lines[i].Op == "update" || req.Lines[i].Op == "add")
                {
                    PuPriceOverride.RequirePlainTax(req.Lines[i].Raw, billType);
                }
            }
        }

        sealed class InvAddRun
        {
            public WorkContext Ctx;
            public int InvId;
            public string BillType;
            public int Sign;
            public object Head;
            public object Body;
            public PuEditReq Req;
            public List<string> Schema;
            public int StartRowNo;
        }

        // 追加参照本发票已有任一来源入库单的新增行；汇率与缺省税率取目标发票表头。
        // 返回每个 RdsId 本次新增的（正）开票数量，同时把订单行（iPOsID > 0）的新增数量写入 addedPo。
        static Dictionary<int, decimal> ApplyInvAdds(InvAddRun run, Dictionary<int, decimal> addedPo)
        {
            Dictionary<int, decimal> added = new Dictionary<int, decimal>();
            List<PuEditLine> adds = PuEditMore.AddOpsOf(run.Req.Lines);
            if (adds.Count == 0)
            {
                return added;
            }
            HashSet<int> rdIds = FindInvRdIds(run.Ctx.Conn, run.InvId, run.Head);
            if (rdIds.Count == 0)
            {
                throw new BridgeException(409, "state_mismatch", "发票没有来源入库单，不能新增参照行");
            }
            CurrencyCalc fx = CurrencyCalc.Of(run.Ctx.Conn, PuEditMore.HeadText(run.Head, "cexch_name"),
                Rate(PuEditMore.HeadText(run.Head, "cexchrate")));
            string headRate = PuEditMore.HeadText(run.Head, "ipbvtaxrate");
            Dictionary<int, InvJob> jobs = new Dictionary<int, InvJob>();
            int rowNo = run.StartRowNo;
            for (int i = 0; i < adds.Count; i++)
            {
                int rdId = MatchInvRdId(run.Ctx.Conn, adds[i].SourceLineId, rdIds);
                InvJob job = CachedInvJob(run, rdId, jobs);
                InvLine line = LoadInvAddLine(run.Ctx.Conn, job, adds[i], fx, headRate, run.Sign);
                StampAddedInv(run, job, line, adds[i], rowNo);
                rowNo++;
                AddPos(added, line.RdsId, adds[i].Qty);
                int poLine = CoRows.AsId(CoRows.Col(line.Src, "PoLine"));
                if (poLine > 0)
                {
                    AddPos(addedPo, poLine, adds[i].Qty);
                }
            }
            return added;
        }

        static HashSet<int> FindInvRdIds(object conn, int invId, object head)
        {
            HashSet<int> ids = new HashSet<int>();
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, RdIdsByInvSql, new object[] { invId });
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                int id = CoRows.AsId(CoRows.Col(rows[i], "RdId"));
                if (id > 0)
                {
                    ids.Add(id);
                }
            }
            if (ids.Count > 0)
            {
                return ids;
            }
            string code = PuEditMore.HeadText(head, "cincode");
            int byCode = code.Length == 0 ? 0 : CoRows.AsId(Rows.Scalar(conn, RdIdByCodeSql, new object[] { code }));
            if (byCode > 0)
            {
                ids.Add(byCode);
            }
            return ids;
        }

        static int MatchInvRdId(object conn, int rdsId, HashSet<int> rdIds)
        {
            int rdId = CoRows.AsId(Rows.Scalar(conn, RdIdOfLineSql, new object[] { rdsId }));
            if (rdId <= 0 || !rdIds.Contains(rdId))
            {
                throw BridgeException.BadField("lines.source_line_id", "来源入库行不存在或不属于本发票来源入库单");
            }
            return rdId;
        }

        static InvJob CachedInvJob(InvAddRun run, int rdId, Dictionary<int, InvJob> cache)
        {
            InvJob job;
            if (!cache.TryGetValue(rdId, out job))
            {
                Dictionary<string, object> rd = run.Sign < 0 ? LoadRedRd(run.Ctx.Conn, rdId) : LoadRd(run.Ctx.Conn, rdId);
                job = MakeInvAddJob(run.Ctx, rdId, run.BillType, run.Sign < 0, rd);
                cache[rdId] = job;
            }
            return job;
        }

        static InvJob MakeInvAddJob(WorkContext ctx, int rdId, string billType, bool red, Dictionary<string, object> rd)
        {
            InvJob job = new InvJob();
            job.Ctx = ctx;
            job.RdId = rdId;
            job.BillType = billType;
            job.Red = red;
            job.Rd = rd;
            return job;
        }

        static InvLine LoadInvAddLine(object conn, InvJob job, PuEditLine op, CurrencyCalc fx, string headRate, int sign)
        {
            InvLine line = new InvLine();
            line.RdsId = op.SourceLineId;
            line.Qty = sign * op.Qty;
            line.Src = Rows.One(conn, RdLineSql, new object[] { line.RdsId, job.RdId });
            if (line.Src == null)
            {
                throw BridgeException.BadField("lines.source_line_id", "来源入库行不存在或不属于本发票来源入库单");
            }
            line.RdQty = Num(CoRows.Col(line.Src, "Qty"));
            line.Billed = Num(CoRows.Col(line.Src, "Billed"));
            Dictionary<string, object> priced = PuPriceOverride.Apply(line.Src, op.Raw, fx, false);
            bool hasOverride = PuPriceOverride.HasPrice(op.Raw, false);
            if (sign < 0)
            {
                RequireRedLine(conn, line, priced, job.BillType, hasOverride);
            }
            else
            {
                RequireLine(conn, line, priced, job.BillType, hasOverride);
            }
            line.Amt = StockGen.PoAmounts(PriceSrc(priced, job.BillType), line.Qty, fx, headRate);
            return line;
        }

        static void StampAddedInv(InvAddRun run, InvJob job, InvLine line, PuEditLine op, int rowNo)
        {
            object row = DomRows.AddRow(run.Body);
            try
            {
                StampLine(job, line, rowNo, run.Body, row, run.Schema);
                Put(run.Body, row, run.Schema, "pbvid", run.InvId.ToString(CultureInfo.InvariantCulture));
                PuEditMore.WriteLineFields(run.Body, row, op.Fields, run.Schema);
            }
            finally
            {
                ComUtil.ReleaseOne(row);
            }
        }

        static void AddPos(Dictionary<int, decimal> map, int key, decimal qty)
        {
            decimal sum;
            map.TryGetValue(key, out sum);
            map[key] = sum + qty;
        }

        // 合并已有行变化与新增行，事务内加锁检查：增加量不超过入库行剩余可开票数量，
        // 提交前核对 rdrecords01.iSumBillQuantity 与 PO_Podetails.iInvQTY 回写。
        static PuEditCheck BilledCheck(WorkContext ctx, int id, Dictionary<int, decimal> drops,
            Dictionary<int, decimal> added, Dictionary<int, decimal> addedPo, int sign)
        {
            List<Dictionary<string, object>> lines = LineCap.QueryLines(ctx.Conn, EditLinesSql, new object[] { id });
            Dictionary<int, decimal> rdDelta = PuEditMore.BySource(lines, "Id", "RdsId", drops, -sign);
            MergeSigned(rdDelta, added, sign);
            Dictionary<int, decimal> poDelta = PuEditMore.BySource(lines, "Id", "PoLine", drops, -sign);
            MergeSigned(poDelta, addedPo, sign);
            string tag = "（发票 " + id.ToString(CultureInfo.InvariantCulture) + "）";
            PuEditCheck cRd = PuEditMore.SumCheck(ctx.Item, "入库单累计开票数量 iSumBillQuantity" + tag, BilledLockSql, BilledSql, rdDelta);
            PuEditCheck cPo = poDelta.Count > 0
                ? PuEditMore.SumCheck(ctx.Item, "采购订单行累计开票数量 iInvQTY" + tag, PoInvLockSql, PoInvSql, poDelta)
                : null;
            return PuEditMore.Chain("采购发票回写" + tag, delegate(object conn) { CheckInvCaps(conn, rdDelta, sign); }, cRd, cPo);
        }

        static void MergeSigned(Dictionary<int, decimal> target, Dictionary<int, decimal> added, int sign)
        {
            foreach (KeyValuePair<int, decimal> kv in added)
            {
                decimal sum;
                target.TryGetValue(kv.Key, out sum);
                target[kv.Key] = sum + sign * kv.Value;
            }
        }

        static void CheckInvCaps(object conn, Dictionary<int, decimal> delta, int sign)
        {
            foreach (KeyValuePair<int, decimal> kv in delta)
            {
                decimal inc = sign * kv.Value;
                if (inc <= 0m)
                {
                    continue;
                }
                Dictionary<string, object> row = Rows.One(conn, RdQtyLockSql, new object[] { kv.Key });
                if (row == null)
                {
                    throw new BridgeException(409, "state_mismatch", "来源采购入库行不存在");
                }
                decimal qty = Num(CoRows.Col(row, "Qty"));
                decimal billed = Num(CoRows.Col(row, "Billed"));
                decimal left = sign > 0 ? qty - billed : -(qty - billed);
                if (inc > left + 0.000001m)
                {
                    throw new BridgeException(409, "state_mismatch", "超过可生单数量");
                }
            }
        }
    }
}
