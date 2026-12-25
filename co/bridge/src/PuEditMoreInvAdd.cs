using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 采购发票修改（PuEditMoreInv）：参照同供应商、同业务类型、同币种和汇率的采购入库单新增行，以及事务内可开票数量与回写核对。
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
            if (billType != PuBillType.Plain)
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

        // 价税合计 iorisum 只用于运费发票；运费发票没有来源单据，不能参照入库行加行。
        static void CheckFeeEdit(PuEditReq req, string billType)
        {
            for (int i = 0; i < req.Lines.Count; i++)
            {
                try
                {
                    if (req.Lines[i].Op == "add" && billType == PuBillType.Freight)
                    {
                        throw BridgeException.BadField("lines.op", "运费发票没有来源单据，修改时不能新增行");
                    }
                    CheckFeeLine(req.Lines[i].Raw, billType);
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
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

        // 可开票数量不在这里核对：同一请求可能删掉或减少了引用同一入库行的旧行，净增加量由 BilledCheck 在事务内核对。
        // 追加参照采购入库行的新增行：来源可以是本发票已有的入库单，也可以是同供应商的其他入库单（InvAddSource 核对）；汇率与缺省税率取目标发票表头。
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
            CurrencyCalc fx = CurrencyCalc.Of(run.Ctx.Conn, PuEditMore.HeadText(run.Head, "cexch_name"),
                Rate(PuEditMore.HeadText(run.Head, "cexchrate")));
            string headRate = PuEditMore.HeadText(run.Head, "ipbvtaxrate");
            Dictionary<int, InvJob> jobs = new Dictionary<int, InvJob>();
            int rowNo = run.StartRowNo;
            for (int i = 0; i < adds.Count; i++)
            {
                InvJob job = InvAddSource(run, adds[i].SourceLineId, rdIds, jobs);
                InvLine line = new InvLine();
                line.RdsId = adds[i].SourceLineId;
                line.Rd = job.Rd;
                line.Raw = adds[i].Raw;
                line.Qty = run.Sign * adds[i].Qty;
                LoadRdLine(job, line, job.RdId, fx, headRate);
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

        // 新增行的来源入库单（按单缓存）。不是本发票已有来源的，须与发票表头同供应商、业务类型、币种和汇率。
        static InvJob InvAddSource(InvAddRun run, int rdsId, HashSet<int> known, Dictionary<int, InvJob> cache)
        {
            object conn = run.Ctx.Conn;
            int rdId = CoRows.AsId(Rows.Scalar(conn, RdIdOfLineSql, new object[] { rdsId }));
            if (rdId <= 0)
            {
                throw BridgeException.BadField("lines.source_line_id", "来源入库行不存在");
            }
            InvJob job;
            if (cache.TryGetValue(rdId, out job))
            {
                return job;
            }
            job = new InvJob();
            job.Ctx = run.Ctx;
            job.RdId = rdId;
            job.BillType = run.BillType;
            job.Red = run.Sign < 0;
            job.Rd = LoadRd(conn, rdId);
            if (!known.Contains(rdId))
            {
                RequireSame(HeadAsSource(run), job.Rd, "lines.source_line_id", PuGenSame.ThisDoc);
            }
            DocMark.Source("purchase_in", rdId);
            cache[rdId] = job;
            return job;
        }

        // 发票表头按来源表头的列名（RequireSame 比较用）。
        static Dictionary<string, object> HeadAsSource(InvAddRun run)
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["cVenCode"] = PuEditMore.HeadText(run.Head, "cvencode");
            head["cBusType"] = PuEditMore.HeadText(run.Head, "cbustype");
            head["cExch_Name"] = PuEditMore.HeadText(run.Head, "cexch_name");
            head["ExchRate"] = PuEditMore.HeadText(run.Head, "cexchrate");
            return head;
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
            return PuEditMore.Chain("采购发票回写" + tag, delegate(object conn)
            {
                new PuSrcLock().Add(PuSrcLock.Receipt, rdDelta.Keys).Add(PuSrcLock.Order, poDelta.Keys).Take(conn);
                CheckInvCaps(conn, rdDelta, sign);
            }, cRd, cPo);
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
                if (StockUnits.QtyOver(inc, left))
                {
                    throw new BridgeException(409, "state_mismatch", "超过可生单数量");
                }
            }
        }
    }
}
