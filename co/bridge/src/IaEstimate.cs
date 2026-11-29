using System;
using System.Collections.Generic;

namespace U8Co
{
    // 存货核算暂估成本录入（ia/estimate_cost，第二级写入，U8「存货核算 → 暂估成本录入」窗体，授权 IA0020）：
    // 给未记账、未结算的普通采购入库单行录入不含税单价和金额。U8 没有对应的组件，窗体自己执行一组 UPDATE 加存储过程
    // Pu_WBRkdCostPrice（IaEstimateWrite），桥照它的语句在请求连接的一个事务里执行：
    // 带锁读行和表头 → 数据权限（仓库、存货）→ 闸门（已记账、已结算、不支持的单据、存货核算月份已结账）→ expect →
    // 证明可恢复 → 写 → 回读 → 提交；预演在提交点回滚；提交后在新连接上再回读。
    // 恢复：用响应的 previous 再调一次；改前没有值（previous 为 null）的行要清空只能在 U8 客户端做。
    internal static class IaEstimate
    {
        public static ApiResult Run(WorkContext ctx)
        {
            if (ctx == null || ctx.Session == null || ctx.Item == null || ctx.Item.Body == null)
            {
                throw new BridgeException(500, "internal", "缺少 U8 登录或请求体");
            }
            TestAccountGate.Require(ctx.Item, IaEstimateReq.TestOnly);
            IaEstimateAsk ask = IaEstimateReq.Parse(ctx.Item.Body);
            PermCheck.RequireRule(PermCheck.Of(ctx), PermRegistry.ForKey(IaEstimateReq.RuleKey));
            List<IaEstimateRow> rows = new List<IaEstimateRow>();
            ApiResult result = ArcCustomerRow.Transact(ctx, IaEstimateReq.Title(ask),
                delegate(object conn) { return Apply(ctx, conn, ask, rows); });
            IaEstimateWrite.Confirm(ctx, rows);
            return result;
        }

        static ApiResult Apply(WorkContext ctx, object conn, IaEstimateAsk ask, List<IaEstimateRow> rows)
        {
            IaEstimateRun run = new IaEstimateRun();
            run.Conn = conn;
            run.Quan = IaEstimateLoad.Digits(conn, "iStrsQuanDecDgt");
            run.Pri = IaEstimateLoad.Digits(conn, "iStrsPriDecDgt");
            rows.AddRange(IaEstimateLoad.Load(ctx, conn, ask));
            IaEstimateWrite.Apply(run, rows);
            Dictionary<string, object> body = Body(ask, rows);
            DryRun.Set("lines", body["lines"]);
            return ApiResult.Ok(body);
        }

        // 响应：每行的入库单号、写入后的单价和金额、previous（改前，没有值为 null）；顺序同请求的 lines。
        internal static Dictionary<string, object> Body(IaEstimateAsk ask, List<IaEstimateRow> rows)
        {
            List<object> lines = new List<object>();
            for (int i = 0; i < ask.Lines.Count; i++)
            {
                lines.Add(One(Find(rows, ask.Lines[i].Line)));
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["lines"] = lines;
            return body;
        }

        static Dictionary<string, object> One(IaEstimateRow row)
        {
            Dictionary<string, object> before = new Dictionary<string, object>();
            before["unit_cost"] = IaEstimateWrite.Shown(IaEstimateWrite.Num(row.Before, "uc"));
            before["amount"] = IaEstimateWrite.Shown(IaEstimateWrite.Num(row.Before, "pr"));
            Dictionary<string, object> one = new Dictionary<string, object>();
            one["inbound_line"] = row.Line;
            one["code"] = row.Code;
            one["unit_cost"] = IaEstimateWrite.Norm(row.Cost);
            one["amount"] = IaEstimateWrite.Norm(row.Amount);
            one["previous"] = before;
            return one;
        }

        static IaEstimateRow Find(List<IaEstimateRow> rows, int line)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].Line == line)
                {
                    return rows[i];
                }
            }
            throw new BridgeException(500, "internal", "响应缺少入库单行 " + IaEstimateReq.Int(line));
        }
    }
}
