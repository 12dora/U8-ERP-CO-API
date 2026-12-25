using System.Collections.Generic;

namespace U8Co
{
    // 供应商存货调价单的审核、弃审，顺序同 U8 客户端，全部在一个事务里：
    // VerifyVenAndInvPrice →（价格已存在且确认覆盖）UpdatePriceJust → VerifyVenAndInvPriceForUpdate → ConfirmVenInvPrice。
    // UpdatePriceJust 把命中已有价格的新增行改成变价行；不调它，弃审后再审核会把价格行再插入一遍。
    // 弃审 CancelConfirmVenInvPrice 只退回单据状态，价格表不变。
    internal static class PuPriceVerify
    {
        public static ApiResult Verify(WorkContext ctx, VoucherKind kind, int id)
        {
            PuPrice.Gate(ctx.Conn, kind, id, "verify");
            List<object> lines = null;
            List<object> ended = null;
            PuPrice.Run(ctx, true, "ConfirmVenInvPrice", delegate(object co, object[] doms)
            {
                PuPrice.Reload(ctx, kind, id, "verify", doms);
                // 先锁价格，再查价格是否存在、取审核前的价格行。
                PuPriceSql.LockPrices(ctx.Conn, id);
                PuPriceSql.RequirePrices(ctx.Conn, id);
                Prepare(ctx, co, doms, id);
                List<int> open = PuPriceSql.Open(ctx.Conn, id);
                List<Dictionary<string, object>> made = PuPriceSql.Made(ctx.Conn, id);
                string text = Values.Text(ComUtil.Call(co, "ConfirmVenInvPrice", new object[] { doms[0], doms[1] })).Trim();
                if (text.Length > 0)
                {
                    return text;
                }
                StockCall.AfterCheck(ctx, delegate(object conn)
                {
                    lines = PuPriceEffect.Lines(PuPriceSql.Effects(conn, id), made, PuPriceSql.Made(conn, id));
                    ended = PuPriceEffect.Ended(open, PuPriceSql.Ended(conn, id), lines);
                }, "调价单价格回写");
                DryRun.Set("prices", lines);
                DryRun.Set("ended_price_ids", ended);
                DocMark.Touched(kind, id);
                return "";
            });
            return PuPrice.AfterCommit(ctx, id, delegate
            {
                ApiResult result = PurchaseCo.Fresh(ctx, kind, id, "verify");
                result.Body["prices"] = lines;
                result.Body["ended_price_ids"] = ended;
                return result;
            });
        }

        public static ApiResult Unverify(WorkContext ctx, VoucherKind kind, int id)
        {
            PuPrice.Gate(ctx.Conn, kind, id, "unverify");
            PuPrice.Run(ctx, true, "CancelConfirmVenInvPrice", delegate(object co, object[] doms)
            {
                PuPrice.Reload(ctx, kind, id, "unverify", doms);
                DocMark.Touched(kind, id);
                return ComUtil.Call(co, "CancelConfirmVenInvPrice", new object[] { doms[0] });
            });
            return PuPrice.AfterCommit(ctx, id, delegate
            {
                ApiResult result = PurchaseCo.Fresh(ctx, kind, id, "unverify");
                result.Body["prices_kept"] = true;
                return result;
            });
        }

        static void Prepare(WorkContext ctx, object co, object[] doms, int id)
        {
            ClearHits(doms[1]);
            if (PuPrice.Exists(ctx, co, doms))
            {
                Refuse(Values.Text(ComUtil.Call(co, "UpdatePriceJust", new object[] { doms[0], doms[1] })));
                PuPriceSql.RequirePrices(ctx.Conn, id);
            }
            Refuse(PuPrice.Check(ctx, co, "VerifyVenAndInvPriceForUpdate", doms));
        }

        // 新增行上的 ipriceid 是保存时的检查结果，审核前清掉，由 VerifyVenAndInvPrice 按现在的价格表重填；
        // 否则 UpdatePriceJust 会把它改成指向已删除价格的变价行。
        static void ClearHits(object body)
        {
            List<object> rows = DomRows.RowsOf(body) ?? new List<object>();
            List<string> schema = DomRows.Schema(body);
            for (int i = 0; i < rows.Count; i++)
            {
                if (DomRows.Get(rows[i], "operationtype").Trim() == PuPriceReq.OpAdd)
                {
                    PuApp.Soft(body, rows[i], schema, "ipriceid", "");
                }
            }
        }

        static void Refuse(string text)
        {
            string message = (text ?? "").Trim();
            if (message.Length > 0)
            {
                throw new BridgeException(409, "u8_rejected", message);
            }
        }
    }
}
