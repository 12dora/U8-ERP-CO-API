using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 到货单修改（PuEditMoreArr）：参照采购订单新增行（可以是本单还没有引用的订单），以及事务内上限、关闭状态与回写核对。
    internal static partial class PuArr
    {
        const string PoIdByCodeSql = "select convert(varchar(20), POID) from PO_Pomain where cPOID=?";
        const string PoIdsByArrSql = "select distinct convert(varchar(20), d.POID) as POID from PU_ArrivalVouchs s"
            + " join PO_Podetails d on d.ID=s.iPOsID where s.ID=? and isnull(s.iPOsID,0)>0";
        const string PoIdOfLineSql = "select convert(varchar(20), POID) from PO_Podetails where ID=?";

        sealed class ArrAddRun
        {
            public WorkContext Ctx;
            public int ArrId;
            public object Head;
            public object Body;
            public PuEditReq Req;
            public List<string> Schema;
            public int StartRowNo;
        }

        // 从请求中抽出 op=add 行，接受本单已引用的订单；本单还没引用的订单须与本单表头同供应商、币种、汇率、业务类型（PuGenSame）；汇率与缺省税率取目标到货单表头。
        static Dictionary<int, decimal> ApplyArrAdds(ArrAddRun run)
        {
            Dictionary<int, decimal> added = new Dictionary<int, decimal>();
            List<PuEditLine> adds = PuEditMore.AddOpsOf(run.Req.Lines);
            if (adds.Count == 0)
            {
                return added;
            }
            HashSet<int> poIds = FindArrPoIds(run.Ctx.Conn, run.ArrId, run.Head);
            if (poIds.Count == 0)
            {
                throw new BridgeException(409, "state_mismatch", "无来源到货单修改不支持参照订单新增行");
            }
            CurrencyCalc fx = CurrencyCalc.Of(run.Ctx.Conn, PuEditMore.HeadText(run.Head, "cexch_name"),
                Rate(PuEditMore.HeadText(run.Head, "iexchrate")));
            string headRate = PuEditMore.HeadText(run.Head, "itaxrate");
            Dictionary<int, Dictionary<string, object>> poCache = new Dictionary<int, Dictionary<string, object>>();
            int rowNo = run.StartRowNo;
            for (int i = 0; i < adds.Count; i++)
            {
                int poId = PoIdOf(run.Ctx.Conn, adds[i].SourceLineId);
                Dictionary<string, object> po = CachedPo(run.Ctx.Conn, poId, poCache);
                if (!poIds.Contains(poId))
                {
                    HeadOf(run.Head).Require(PuGenSame.Of(po), PuGenSame.ThisDoc);
                }
                DocMark.Touched("purchase_order", poId);
                ArrLine line = LoadAddLine(run.Ctx.Conn, poId, adds[i], fx, headRate);
                StampAddedArr(run, po, line, adds[i], rowNo);
                rowNo++;
                decimal sum;
                added.TryGetValue(line.PoLine, out sum);
                added[line.PoLine] = sum + line.Qty;
            }
            return added;
        }

        static HashSet<int> FindArrPoIds(object conn, int arrId, object head)
        {
            HashSet<int> ids = new HashSet<int>();
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, PoIdsByArrSql, new object[] { arrId });
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                int id = CoRows.AsId(CoRows.Col(rows[i], "POID"));
                if (id > 0)
                {
                    ids.Add(id);
                }
            }
            if (ids.Count > 0)
            {
                return ids;
            }
            string code = PuEditMore.HeadText(head, "cpocode");
            int byCode = code.Length == 0 ? 0 : CoRows.AsId(Rows.Scalar(conn, PoIdByCodeSql, new object[] { code }));
            if (byCode > 0)
            {
                ids.Add(byCode);
            }
            return ids;
        }

        static PuGenSame HeadOf(object head)
        {
            return PuGenSame.Of(PuEditMore.HeadText(head, "cvencode"), PuEditMore.HeadText(head, "cexch_name"),
                PuEditMore.HeadText(head, "iexchrate"), PuEditMore.HeadText(head, "cbustype"));
        }

        static int PoIdOf(object conn, int poLineId)
        {
            int poId = CoRows.AsId(Rows.Scalar(conn, PoIdOfLineSql, new object[] { poLineId }));
            if (poId <= 0)
            {
                throw BridgeException.BadField("lines.source_line_id", "来源订单行不存在");
            }
            return poId;
        }

        static Dictionary<string, object> CachedPo(object conn, int poId, Dictionary<int, Dictionary<string, object>> cache)
        {
            Dictionary<string, object> po;
            if (!cache.TryGetValue(poId, out po))
            {
                po = LoadPo(conn, poId);
                cache[poId] = po;
            }
            return po;
        }

        static ArrLine LoadAddLine(object conn, int poId, PuEditLine op, CurrencyCalc fx, string headRate)
        {
            ArrLine line = new ArrLine();
            line.PoLine = op.SourceLineId;
            line.Qty = op.Qty;
            line.Raw = op.Raw;
            line.Src = Rows.One(conn, LineSql, new object[] { line.PoLine, poId });
            if (line.Src == null)
            {
                throw BridgeException.BadField("lines.source_line_id", "来源订单行不存在");
            }
            if (CoRows.Col(line.Src, "cbCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
            line.PoQty = PuInv.Num(CoRows.Col(line.Src, "Qty"));
            line.Arrived = PuInv.Num(CoRows.Col(line.Src, "Arrived"));
            Units(line);
            Dictionary<string, object> priced = PuPriceOverride.Apply(line.Src, op.Raw, fx, false);
            if (!PuPriceOverride.HasEffectivePrice(priced, ""))
            {
                throw new BridgeException(409, "state_mismatch", "订单行没有单价");
            }
            line.Amt = StockGen.PoAmounts(priced, line.Qty, fx, headRate);
            return line;
        }

        static void StampAddedArr(ArrAddRun run, Dictionary<string, object> po, ArrLine line, PuEditLine op, int rowNo)
        {
            ArrJob job = new ArrJob();
            line.Po = po;
            object row = DomRows.AddRow(run.Body);
            try
            {
                StampLine(job, line, rowNo, run.Body, row, run.Schema);
                Put(run.Body, row, run.Schema, "id", run.ArrId.ToString(CultureInfo.InvariantCulture));
                PuEditMore.WriteLineFields(run.Body, row, PuEditMore.WithoutWh(op.Fields), run.Schema);
            }
            finally
            {
                ComUtil.ReleaseOne(row);
            }
        }

        // 合并已有行变化与新增行，事务内加锁检查订单行未关闭与可到货上限（PuPoCap），
        // 提交前核对 PO_Podetails.iArrQTY、fPoArrQuantity 与 iArrMoney 回写。
        static PuEditCheck ArrivedCheck(WorkContext ctx, int id, Dictionary<int, decimal> drops,
            Dictionary<int, decimal> added, object bodyDom)
        {
            List<Dictionary<string, object>> lines = LineCap.QueryLines(ctx.Conn, EditLinesSql, new object[] { id });
            Dictionary<int, decimal> delta = PuEditMore.BySource(lines, "Autoid", "PoLine", drops, -1);
            foreach (KeyValuePair<int, decimal> kv in added)
            {
                decimal sum;
                delta.TryGetValue(kv.Key, out sum);
                delta[kv.Key] = sum + kv.Value;
            }
            Dictionary<int, decimal> moneyDelta = ArrMoneyDelta(lines, bodyDom);
            string tag = "（到货单 " + id.ToString(CultureInfo.InvariantCulture) + "）";
            PuEditCheck cQty = PuEditMore.SumCheck(ctx.Item, "采购订单行累计到货数量 iArrQTY" + tag, ArrivedLockSql, ArrivedSql, delta);
            PuEditCheck cPoArr = PuEditMore.SumCheck(ctx.Item, "采购订单行到货数量 fPoArrQuantity" + tag, PoArrQtyLockSql, PoArrQtySql, delta);
            PuEditCheck cMoney = PuEditMore.SumCheck(ctx.Item, "采购订单行累计到货金额 iArrMoney" + tag, PoArrMoneyLockSql, PoArrMoneySql, moneyDelta);
            return PuEditMore.Chain("采购订单行到货回写" + tag, delegate(object conn)
            {
                new PuSrcLock().Add(PuSrcLock.Order, delta.Keys).Add(PuSrcLock.Order, moneyDelta.Keys).Take(conn);
                CheckArrCaps(conn, delta);
            }, cQty, cPoArr, cMoney);
        }

        static Dictionary<int, decimal> ArrMoneyDelta(List<Dictionary<string, object>> oldLines, object bodyDom)
        {
            Dictionary<int, decimal> map = new Dictionary<int, decimal>();
            for (int i = 0; oldLines != null && i < oldLines.Count; i++)
            {
                int poLine = CoRows.AsId(CoRows.Col(oldLines[i], "PoLine"));
                if (poLine <= 0)
                {
                    continue;
                }
                decimal cur;
                map.TryGetValue(poLine, out cur);
                map[poLine] = cur - PuInv.Num(CoRows.Col(oldLines[i], "OriSum"));
            }
            List<object> rows = DomRows.RowsOf(bodyDom);
            try
            {
                for (int i = 0; rows != null && i < rows.Count; i++)
                {
                    if (DomRows.Get(rows[i], "editprop").Trim() == "D")
                    {
                        continue;
                    }
                    int poLine = CoRows.AsId(DomRows.Get(rows[i], "iposid"));
                    if (poLine <= 0)
                    {
                        continue;
                    }
                    decimal cur;
                    map.TryGetValue(poLine, out cur);
                    map[poLine] = cur + PuInv.Num(DomRows.Get(rows[i], "iorisum"));
                }
            }
            finally
            {
                for (int i = 0; rows != null && i < rows.Count; i++)
                {
                    ComUtil.ReleaseOne(rows[i]);
                }
            }
            return map;
        }

        static void CheckArrCaps(object conn, Dictionary<int, decimal> delta)
        {
            foreach (KeyValuePair<int, decimal> kv in delta)
            {
                PuPoCap.Require(conn, kv.Key, kv.Value);
            }
        }
    }
}
