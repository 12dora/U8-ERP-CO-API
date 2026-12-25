using System;
using System.Collections.Generic;

namespace U8Co
{
    // 销售出库生单的行带 serials：MakeOutVouch 自己定存货和拆单，所以预检按来源行取存货，单据全部改好之后再按出库行写
    // （StockSnSave.Write），与生成在同一事务。带 serials 的请求行必须恰好对应一条出库行。
    internal static partial class StockGen
    {
        // 调用 U8 之前。整单生成（没有 lines）时请求里不会有 serials。
        static void CheckOutSerials(WorkContext ctx, int sourceId, OutAsk ask)
        {
            StockSnPlan plan = ctx.Item.Serials;
            if (plan == null || ask == null)
            {
                return;
            }
            Dictionary<int, Dictionary<string, object>> info = OutLineInfo(ctx.Conn, sourceId);
            string[] invs = new string[plan.Lines.Length];
            foreach (KeyValuePair<int, List<OutSpec>> kv in ask.ByLine)
            {
                string inv = CoRows.Col(NeedOutLine(info, kv.Key, kv.Value[0].At), "inv");
                for (int i = 0; i < kv.Value.Count; i++)
                {
                    invs[kv.Value[i].At] = inv;
                }
            }
            StockSnCheck.Run(ctx.Conn, plan, invs);
        }

        // MakeOutVouch 之后、改数量之前。发货单已录序列号时 U8 自己把它们带到出库单上，带着就不让减少数量：先清掉、记下，
        // 改好之后由 SaveSerials 写回。整单生成（没有 lines）不改。
        static void LiftSerials(OutPart job)
        {
            StockSnSpec spec = StockSn.Find(job.Kind);
            for (int i = 0; job.Ask != null && i < job.Made.Count; i++)
            {
                int id = job.Made[i];
                StockSnEditPlan plan = new StockSnEditPlan();
                plan.Old = StockSnRead.Old(job.Ctx.Conn, spec, id);
                if (plan.Old.Count > 0)
                {
                    plan.Before = StockNewRows.Saved(job.Ctx.Conn, spec, id);
                    StockSnSave.DropAll(job.Ctx, job.Ctx.Conn, spec, id, StockCall.Ufts(job.Ctx.Conn, job.Kind, id));
                    job.Serials[id] = plan;
                }
            }
        }

        // 出库单的数量、批号、货位和表头都写好之后：请求给出的，加上其余行从发货单带来的（与修改单据同一算法 StockSnEditPlan）。
        // 序列号能不能不同于发货单，由 U8 的组件判断。
        static void SaveSerials(OutPart job, List<int> kept)
        {
            Dictionary<int, List<StockSnAsk>> asks = OutAsks(job, kept);
            foreach (int id in kept)
            {
                StockSnEditPlan plan;
                bool lifted = job.Serials.TryGetValue(id, out plan);
                if (!lifted && !asks.ContainsKey(id))
                {
                    continue;
                }
                List<StockBodyLine> lines = StockNewRows.Saved(job.Ctx.Conn, StockSn.Find(job.Kind), id);
                if (!lifted)
                {
                    plan = new StockSnEditPlan();
                    plan.Before = lines;
                    plan.Old = new List<StockSnOld>();
                }
                plan.After = lines;
                plan.Asks = asks.ContainsKey(id) ? asks[id] : new List<StockSnAsk>();
                plan.RequireSplit();
                List<StockSnTarget> targets = plan.Targets();
                if (targets.Count > 0)
                {
                    StockSnSave.Write(job.Ctx, job.Ctx.Conn, job.Kind, id, targets);
                }
            }
        }

        // 出库单 → 带 serials 的请求行。
        static Dictionary<int, List<StockSnAsk>> OutAsks(OutPart job, List<int> kept)
        {
            Dictionary<int, List<StockSnAsk>> asks = new Dictionary<int, List<StockSnAsk>>();
            StockSnPlan plan = job.Ask == null ? null : job.Ctx.Item.Serials;
            if (plan == null)
            {
                return asks;
            }
            foreach (KeyValuePair<OutSpec, OutRow> kv in RowsOf(job, kept, delegate(OutSpec s) { return plan.Lines[s.At] != null; }))
            {
                if (!asks.ContainsKey(kv.Value.Id))
                {
                    asks[kv.Value.Id] = new List<StockSnAsk>();
                }
                StockSnAsk ask = new StockSnAsk();
                ask.Line = CoRows.AsId(kv.Value.Auto);
                ask.Serials = plan.Lines[kv.Key.At];
                ask.At = plan.Paths[kv.Key.At];
                asks[kv.Value.Id].Add(ask);
            }
            return asks;
        }
    }
}
