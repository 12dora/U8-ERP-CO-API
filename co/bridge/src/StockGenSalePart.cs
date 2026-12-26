using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售出库参照发货单生成（u8-notes §8）；参照退货单生成红字同此流程（StockGenSaleRed，数量按 Sign 取向）。
    // 全程在请求连接的同一个 CoTrans 事务里完成（Begin … CommitSeen 一次）：先锁住来源单据并核对（StockGenSaleSource），再按 ByRow 选一种：
    // - 整张发货单一次都没出过、也没有关闭的行，且请求没有 lines：U8 自己的整单生成 MakeOutVouch（MakeWhole）；
    // - 其余（带 lines，或出过一部分、有行已关闭）：按来源行组装新单，每个出库仓库一张，用 Insert 保存（StockGenSaleInsert）。
    //   MakeOutVouch 总是按整行数量生成整张发货单，做不了这些。
    // 任一步失败直接回滚整笔事务；U8 自行结束事务时 504 outcome_unknown。
    internal static partial class StockGen
    {
        sealed class OutPart
        {
            public WorkContext Ctx;
            public VoucherKind Kind;
            public int DlId;
            // 1 蓝字（参照发货单），−1 红字（参照退货单）；来源单据类型跟着走（dispatch / sale_return）。
            public int Sign;
            public VoucherKind Src;
            public int Floor;
            public bool Whole;
            // 按来源行组装、Insert 保存；为假时 MakeOutVouch 整单生成。
            public bool ByRow;
            public Dictionary<int, OutSrc> Before;
            // 来源行的存货、仓库、批号和结存维度（OutLineInfo），与 Before 同一次锁内读。
            public Dictionary<int, Dictionary<string, object>> Info;
            // 来源行 → 发货单上还没出库的序列号。
            public Dictionary<int, List<StockSnOld>> Serials;
            public Dictionary<int, decimal> Want;
            public List<int> Made = new List<int>();
            // U8 已经写过一步。
            public bool Wrote;
            public OutAsk Ask;
            // 表头覆盖（StockGenSaleHead）和单号（StockGenSaleCode）。
            public OutHeadAsk Head;
            // 复制来源发货行扩展自定义项时，目标列类型或长度不兼容而跳过的项。
            public List<Dictionary<string, object>> SkippedExtras = new List<Dictionary<string, object>>();
            // 保存后的出库行和它对应的请求行。
            public readonly List<OutPair> Pairs = new List<OutPair>();

            // 消息里的来源单据名：发货单 / 退货单。
            public string Title()
            {
                return SrcTitle(Sign);
            }
        }

        // lines 为空时出每行剩余数量。source_type=sale_return 时参照退货单生成红字（StockGenSaleRed）。
        public static ApiResult SaleOutLines(WorkContext ctx, VoucherKind kind, int sourceId,
            Dictionary<string, object> head, object[] lines)
        {
            OutHeadAsk headAsk = ParseOutHead(ctx, kind, head);
            OutPart job = NewOut(ctx, kind, sourceId);
            job.Head = headAsk;
            RunSaleOut(job, lines);
            List<int> kept = job.Made;
            ApiResult saved = AfterSaved(ctx, kind, kept[0], "", job.Src, sourceId);
            if (kept.Count > 1)
            {
                saved.Body["ids"] = CopyIds(kept);
            }
            if (job.SkippedExtras.Count > 0)
            {
                saved.Body["skipped_extras"] = job.SkippedExtras;
            }
            return saved;
        }

        static void CheckGenOutExtras(object conn, OutAsk ask)
        {
            if (ask == null)
            {
                return;
            }
            List<OutLineExtra> list = new List<OutLineExtra>();
            foreach (List<OutSpec> specs in ask.ByLine.Values)
            {
                for (int i = 0; i < specs.Count; i++)
                {
                    if (specs[i].Extra != null && specs[i].Extra.Count > 0)
                    {
                        OutLineExtra item = new OutLineExtra();
                        item.At = specs[i].At;
                        item.Fields = specs[i].Extra;
                        list.Add(item);
                    }
                }
            }
            SalePins.CheckSaleOutGenExtras(conn, list);
        }

        static OutPart NewOut(WorkContext ctx, VoucherKind kind, int sourceId)
        {
            OutPart job = new OutPart();
            job.Ctx = ctx;
            job.Kind = kind;
            job.DlId = sourceId;
            job.Sign = RedOut(ctx.Item) ? -1 : 1;
            job.Src = Kinds.Find(job.Sign < 0 ? SaleReturn.KindName : "dispatch");
            if (job.Sign < 0)
            {
                // 红字先查来源退货单的读取权限（功能、记录），再做任何会带出来源信息的核对。
                PermRead.Require(ctx, job.Src, sourceId);
            }
            return job;
        }

        static void RunSaleOut(OutPart job, object[] lines)
        {
            WorkContext ctx = job.Ctx;
            object conn = ctx.Conn;
            object co = null;
            bool open = false;
            try
            {
                co = StockCall.OpenCo(ctx);
                CoTrans.Begin(conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(conn);
                LockSource(job, lines);
                if (job.ByRow)
                {
                    InsertRows(job, co);
                }
                else
                {
                    MakeWhole(job, co);
                }
                SettleOutLineExtras(job);
                ctx.Item.TranAfter = CoTrans.Count(conn);
                MarkMade(job);
                CoTrans.CommitSeen(conn);
                open = false;
            }
            catch (DryRunDone)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw FailSaleOut(job, ex, open);
            }
            finally
            {
                ComUtil.Final(co);
            }
        }

        static void MakeWhole(OutPart job, object co)
        {
            object conn = job.Ctx.Conn;
            object msg = Rows.NewDom();
            try
            {
                StockCall.RunMakeIn(job.Ctx, co, job.DlId, conn, msg);
            }
            finally
            {
                ComUtil.Final(msg);
            }
            job.Wrote = true;
            job.Made = ListOut(conn, job.Kind, job.DlId.ToString(CultureInfo.InvariantCulture), job.Floor);
            if (job.Made.Count == 0)
            {
                throw new BridgeException(409, "u8_rejected", "U8 没有生成销售出库单");
            }
            StockCall.AfterCheck(job.Ctx, delegate(object c) { CheckWhole(job, c); }, OutLabel(job));
            for (int i = 0; i < job.Made.Count; i++)
            {
                foreach (OutRow row in ReadOutRows(conn, job.Made[i], job.Sign))
                {
                    job.Pairs.Add(new OutPair(null, row));
                }
            }
            ApplyOutHeadIn(job, co);
        }

        // 生成数量不能多于剩余。蓝字接受 U8 没有列出的行；红字每一行都要达到剩余数量，并核对来源行的累计出库。
        static void CheckWhole(OutPart job, object conn)
        {
            Dictionary<int, decimal> made = MadeOf(conn, job.Made, job.Sign);
            RefuseExcess(job.Want, made);
            if (job.Sign < 0)
            {
                RefuseShort(job.Want, made);
            }
            job.Want = made;
            if (job.Sign < 0)
            {
                CheckLines(job, conn);
            }
        }

        static void RefuseExcess(Dictionary<int, decimal> all, Dictionary<int, decimal> made)
        {
            foreach (KeyValuePair<int, decimal> kv in made)
            {
                decimal want;
                all.TryGetValue(kv.Key, out want);
                if (StockUnits.QtyOver(kv.Value, want))
                {
                    throw new BridgeException(409, "u8_rejected", "U8 生成的销售出库单多于应出数量");
                }
            }
        }

        static void RefuseShort(Dictionary<int, decimal> all, Dictionary<int, decimal> made)
        {
            foreach (KeyValuePair<int, decimal> kv in all)
            {
                decimal got;
                made.TryGetValue(kv.Key, out got);
                if (StockUnits.QtyOver(kv.Value, got))
                {
                    throw new BridgeException(409, "u8_rejected", "U8 生成的销售出库单不足应出数量");
                }
            }
        }

        static string OutLabel(OutPart job)
        {
            return job.Title() + " " + job.DlId.ToString(CultureInfo.InvariantCulture) + " 出库单 " + IdList(job.Made);
        }

        // 主键最小的一张连同它自己的单号记进幂等台账。这条路由只在这里登记。
        static void MarkMade(OutPart job)
        {
            IdemMark.Result(job.Kind.Name, job.Made[0], OutCodeNow(job.Ctx.Conn, job.Made[0]));
            if (!DryRun.Active)
            {
                return;
            }
            DryRun.Touched(job.Src, job.DlId);
            for (int i = 0; i < job.Made.Count; i++)
            {
                DryRun.Created(job.Kind, job.Made[i]);
            }
        }

        static Exception FailSaleOut(OutPart job, Exception ex, bool open)
        {
            WorkContext ctx = job.Ctx;
            if (job.Made != null && job.Made.Count > 0)
            {
                CoRows.Note(ctx.Item, "涉及出库单 " + IdList(job.Made));
            }
            return StockCall.FailIn(ctx, ex, open, job.Wrote);
        }

        static decimal DecOf(string text)
        {
            decimal value;
            return StockUnits.Dec(text, out value) ? value : 0m;
        }

        static string IdList(List<int> ids)
        {
            List<string> parts = new List<string>();
            for (int i = 0; ids != null && i < ids.Count; i++)
            {
                parts.Add(ids[i].ToString(CultureInfo.InvariantCulture));
            }
            return string.Join(",", parts.ToArray());
        }

        static void ReleaseAll(List<object> nodes)
        {
            for (int i = 0; nodes != null && i < nodes.Count; i++)
            {
                ComUtil.ReleaseOne(nodes[i]);
            }
        }
    }
}
