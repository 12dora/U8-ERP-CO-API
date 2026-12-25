using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售出库参照发货单生成（整单或按行部分，u8-notes §8）；参照退货单生成红字同此流程（StockGenSaleRed，数量按 Sign 取向）。
    // 全程在请求连接的同一个 CoTrans 事务里完成（Begin … CommitSeen 一次）：
    // 1. 事务内先以 UPDLOCK 读发货行 iQuantity / fOutQuantity 作基线并取 max(ID) 作为 Floor，再调 MakeOutVouch 整单生成（RunMakeIn，@@TRANCOUNT 保持 1）。
    // 2. 同一事务内按发货行比较 U8 生成的数量（rdrecords32）与应出数量：多出时经请求连接构造可更新 DOM（StockDomLoad，
    //    不调另开连接的 USERPCO.Load），直接 Update("32") / Delete("32") 改回并核对 fOutQuantity。
    // 3. 请求带批号 / 货位 / 拆行时同一事务内再装载 SQL DOM 并 Update("32") 写入，核对后统一 CommitSeen（预演回滚并预览修整结果）。
    // 任一步失败直接回滚整笔事务，无需补偿删除；U8 自行结束事务时 504 outcome_unknown。
    internal static partial class StockGen
    {
        const string OpenLinesSql = "select convert(varchar(20), iDLsID) as line, convert(varchar(40), isnull(iQuantity,0)) as qty,"
            + " convert(varchar(40), isnull(fOutQuantity,0)) as outq,"
            + " case when isnull(cSCloser,'')='' then '0' else '1' end as closed from DispatchLists where DLID=?";
        const string OpenLinesLockSql = "select convert(varchar(20), iDLsID) as line, convert(varchar(40), isnull(iQuantity,0)) as qty,"
            + " convert(varchar(40), isnull(fOutQuantity,0)) as outq,"
            + " case when isnull(cSCloser,'')='' then '0' else '1' end as closed from DispatchLists with (updlock) where DLID=?";
        // 按来源行聚合（同基线）；wrong 为该来源行上数量为正的出库明细条数（红字方向相反，见 MadeOf）。
        const string MadeSql = "select convert(varchar(20), iDLsID) as line, convert(varchar(40), sum(isnull(iQuantity,0))) as qty,"
            + " sum(case when round(isnull(iQuantity,0), 6) > 0 then 1 else 0 end) as wrong"
            + " from rdrecords32 where ID=? group by iDLsID";
        // 回读按来源行聚合的行数上限；超过时结果可能被截断，不能据此结算。
        const int MadeCap = 5000;

        // lines 为空时整单生成：应出数量取每行剩余。source_type=sale_return 时参照退货单生成红字（StockGenSaleRed），
        // 同一路径按 Sign 处理数量方向。
        public static ApiResult SaleOutLines(WorkContext ctx, VoucherKind kind, int sourceId,
            Dictionary<string, object> head, object[] lines)
        {
            OutHeadAsk headAsk = ParseOutHead(ctx, kind, head);
            OutPart job = PrepareOut(ctx, kind, sourceId, lines);
            job.Head = headAsk;
            List<int> kept = RunSaleOut(job);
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

        // 调用 U8 之前的全部核对：来源单据、行、批号货位（红字另查必须的批号、货位，不查现存量）。
        static OutPart PrepareOut(WorkContext ctx, VoucherKind kind, int sourceId, object[] lines)
        {
            OutPart job = NewOut(ctx, kind, sourceId);
            RefuseDispatch(ctx.Conn, sourceId, job.Sign);
            job.Whole = lines == null || lines.Length == 0;
            job.Before = OpenLines(ctx.Conn, sourceId, job.Sign);
            // 行可带批号 cbatch、货位 cposition、表体扩展自定义项 cbdefine1–99，同一发货行可拆成多次（StockGenSaleBatch*），预检在生成之前。
            OutAsk ask = job.Whole ? null : ParseOut(job.Before, lines, ctx.Item.Positions);
            job.Ask = ask;
            CheckGenOutExtras(ctx.Conn, ask);
            CheckOutSerials(ctx, sourceId, ask);
            job.Want = job.Whole ? Remaining(job.Before) : ask.Want;
            RefuseRed(ctx.Conn, job, ask);
            if (ask != null && ask.Any)
            {
                CheckOutStock(ctx, sourceId, ask, job.Sign);
                job.Batch = new OutBatch();
                job.Batch.Ask = ask;
            }
            return job;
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

        // 单事务完成：MakeOutVouch → 修整数量 / 删行 / 删单 → 批号货位拆行 → 登记幂等与预演 → CommitSeen。
        static List<int> RunSaleOut(OutPart job)
        {
            WorkContext ctx = job.Ctx;
            object conn = ctx.Conn;
            object co = null;
            object msg = null;
            bool open = false;
            bool wrote = false;
            try
            {
                co = StockCall.OpenCo(ctx);
                msg = Rows.NewDom();
                CoTrans.Begin(conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(conn);
                LockBaseline(job, conn);
                StockCall.RunMakeIn(ctx, co, job.DlId, conn, msg);
                wrote = true;
                List<int> kept = SettleInTx(job, co);
                ctx.Item.TranAfter = CoTrans.Count(conn);
                MarkCommit(job, kept);
                CoTrans.CommitSeen(conn);
                open = false;
                return kept;
            }
            catch (DryRunDone)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw FailSaleOut(job, conn, ex, open, wrote);
            }
            finally
            {
                ComUtil.Final(msg);
                ComUtil.Final(co);
            }
        }

        static List<int> SettleInTx(OutPart job, object co)
        {
            job.Made = ListOut(job.Ctx.Conn, job.Kind, job.DlId.ToString(CultureInfo.InvariantCulture), job.Floor);
            if (job.Made.Count == 0)
            {
                throw new BridgeException(409, "u8_rejected", "U8 没有生成销售出库单");
            }
            List<int> kept = job.SettleIn(co);
            if (kept.Count == 0)
            {
                throw new BridgeException(409, "u8_rejected", "U8 没有生成可保留的销售出库单");
            }
            return kept;
        }

        static void MarkCommit(OutPart job, List<int> kept)
        {
            IdemMark.Result(job.Kind.Name, kept[0], "");
            if (!DryRun.Active)
            {
                return;
            }
            DryRun.Touched(job.Src, job.DlId);
            for (int i = 0; i < kept.Count; i++)
            {
                DryRun.Created(job.Kind, kept[i]);
            }
        }

        static Exception FailSaleOut(OutPart job, object conn, Exception ex, bool open, bool wrote)
        {
            WorkContext ctx = job.Ctx;
            if (job.Made != null && job.Made.Count > 0)
            {
                CoRows.Note(ctx.Item, "涉及出库单 " + IdList(job.Made));
            }
            if (!wrote)
            {
                // MakeOutVouch 尚未写过（@@TRANCOUNT 仍可能因 ADO 延迟开事务而为 0）：不走 LostTran，按 RunAt 静默回滚并放行幂等键；
                // 真正的自提交已由 RunIn.RequireOpen 记 SelfCommitted 并抛 504。
                CoRows.CatchTran(conn, ctx.Item, false);
                StockCall.Rollback(conn, open);
                return ex;
            }
            BridgeException lost = StockCall.LostOf(ex, StockCall.TranGone(conn));
            if (lost != null)
            {
                CoRows.Note(ctx.Item, "失败时事务已不在：" + ex.Message);
                IdemMark.SelfCommitted(conn);
            }
            CoRows.CatchTran(conn, ctx.Item, open && lost == null);
            return lost == null ? ex : (Exception)lost;
        }

        // 事务内带 UPDLOCK 重读来源行作基线并取 Floor，避免事务开始前 U8 客户端并发生成的同来源出库单混入 Made。
        static void LockBaseline(OutPart job, object conn)
        {
            job.Before = OpenLines(conn, job.DlId, job.Sign, true);
            if (job.Whole)
            {
                job.Want = Remaining(job.Before);
                if (job.Want.Count == 0)
                {
                    throw new BridgeException(409, "state_mismatch", "没有可出库数量");
                }
            }
            else
            {
                CheckStillOpen(job.Before, job.Want);
            }
            job.Floor = MaxOut(conn, job.Kind, job.DlId);
        }

        static void CheckStillOpen(Dictionary<int, decimal[]> open, Dictionary<int, decimal> want)
        {
            foreach (KeyValuePair<int, decimal> kv in want)
            {
                decimal[] have;
                if (!open.TryGetValue(kv.Key, out have))
                {
                    throw new BridgeException(409, "state_mismatch", "明细行不存在");
                }
                if (have[2] != 0m)
                {
                    throw new BridgeException(409, "state_mismatch", "明细行已关闭");
                }
                if (kv.Value > have[0] - have[1])
                {
                    throw new BridgeException(409, "state_mismatch", "超过可生单数量");
                }
            }
        }

        // 发货行主键 → {数量, 累计出库, 已关闭(1/0), 带符号的累计出库}。红字（sign −1）前两项取绝对值（SrcQty，只用于剩余数量），
        // 第 4 项是 fOutQuantity 原值，回写核对按它（OutMoved）。
        static Dictionary<int, decimal[]> OpenLines(object conn, int dlid, int sign)
        {
            return OpenLines(conn, dlid, sign, false);
        }

        static Dictionary<int, decimal[]> OpenLines(object conn, int dlid, int sign, bool lockRows)
        {
            string sql = lockRows ? OpenLinesLockSql : OpenLinesSql;
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, sql, new object[] { dlid });
            Dictionary<int, decimal[]> map = new Dictionary<int, decimal[]>();
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                map[CoRows.AsId(CoRows.Col(rows[i], "line"))] = new decimal[]
                {
                    SrcQty(DecOf(CoRows.Col(rows[i], "qty")), sign), SrcQty(DecOf(CoRows.Col(rows[i], "outq")), sign),
                    CoRows.Col(rows[i], "closed") == "1" ? 1m : 0m, DecOf(CoRows.Col(rows[i], "outq"))
                };
            }
            return map;
        }

        // 整单：每行 iQuantity − fOutQuantity，不大于 0 的行和已关闭的行不出。
        static Dictionary<int, decimal> Remaining(Dictionary<int, decimal[]> open)
        {
            Dictionary<int, decimal> want = new Dictionary<int, decimal>();
            foreach (KeyValuePair<int, decimal[]> kv in open)
            {
                decimal rest = kv.Value[0] - kv.Value[1];
                if (rest > 0m && kv.Value[2] == 0m)
                {
                    want[kv.Key] = rest;
                }
            }
            return want;
        }

        // 带 lines 时的解析与校验（source_line_id、quantity，另可带 cbatch、cposition、拆行）在 StockGenSaleBatch.ParseOut。

        // 新出库单按发货行汇总的数量（请求连接，同一事务内读），按出库方向（OutQty）：方向与来源一致时为正。
        // 在 SQL 里按来源行聚合；红字同一来源行上有方向相反的明细（wrong）即拒绝，正、负明细不能互相抵消。
        // 聚合行数超过 MadeCap 时不据截断的数据结算，直接失败回滚。
        static Dictionary<int, decimal> MadeOf(object conn, List<int> ids, int sign)
        {
            Dictionary<int, decimal> made = new Dictionary<int, decimal>();
            for (int i = 0; i < ids.Count; i++)
            {
                List<Dictionary<string, object>> rows = Rows.Query(conn, MadeSql, new object[] { ids[i] }, MadeCap + 1);
                if (rows != null && rows.Count > MadeCap)
                {
                    throw new BridgeException(409, "u8_rejected", "销售出库单的来源行数超过回读上限，无法核对生成数量");
                }
                for (int j = 0; rows != null && j < rows.Count; j++)
                {
                    if (sign < 0 && DecOf(CoRows.Col(rows[j], "wrong")) > 0m)
                    {
                        throw new BridgeException(409, "u8_rejected", "U8 生成的销售出库单数量方向与退货单不符");
                    }
                    int line = CoRows.AsId(CoRows.Col(rows[j], "line"));
                    decimal have;
                    made.TryGetValue(line, out have);
                    made[line] = have + OutQty(DecOf(CoRows.Col(rows[j], "qty")), sign);
                }
            }
            return made;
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

        // 事务里删一张出库单，走普通删除的口径（StockCo.Delete）：9 个参数的 Delete；有货位记录时先 ClearPosition、
        // bList=true，没有时 bList=false（StockPosGuard.ClearOnDelete 的 Before / After），有货位记录时另经 BinnedDropCheck
        // 在同一事务内核对 InvPositionSum 回退与 CurrentStock 不漂移，经 RunIn 核对事务仍在。
        static void DropIn(WorkContext ctx, object co, VoucherKind kind, int id)
        {
            object msg = Rows.NewDom();
            try
            {
                string ufts = StockCall.Ufts(ctx.Conn, kind, id);
                int[] refs;
                object[] args = StockCall.VerifyArgs(kind, id, ctx.Conn, ufts, msg, out refs);
                StockAt at = StockCall.AtFor("Delete", args, refs, ufts);
                BinnedDropCheck.Attach(at, kind, id);
                StockPosGuard.ClearOnDelete(ctx, co, at, kind, id);
                StockCall.RunIn(ctx, co, at);
            }
            finally
            {
                ComUtil.Final(msg);
            }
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
