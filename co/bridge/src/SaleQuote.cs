using System;
using System.Collections.Generic;

namespace U8Co
{
    // 销售报价单（sale_quote）写入的分派与闸门。Dispatch.Handle 经 DispatchMore 先问这里，返回 null 再走原来的路由表。
    // 新增、修改、删除在 SaleQuoteCo，审核 / 弃审在这里（VerifyVouch，VT 21）；销售订单参照报价单生成
    // （type=sale_order，source_type=sale_quote）走 SaleGen.OrderFromQuote。整单关闭 / 打开走 VoucherClose。
    // 功能权限（U8 授权目录 UA_Auth）：录入 SA03000102（修改同录入）、审核 SA03000103、弃审 SA03000111、删除 SA03000108；
    // 销售订单参照报价单 SA03010124。写路由每次现读权限（PermCheck.Require），任何 COM 调用之前。
    internal static class SaleQuote
    {
        const string V = "/u8co/v1/vouchers/";
        // 下游：销售订单行 iQuoID 指本单行，或本单行已有累计订货数量 fdhquantity。
        const string DownSql = "select top 1 convert(varchar(20), s.iSOsID) from SO_SODetails s "
            + "inner join SA_QuoDetails q on q.AutoID=s.iQuoID where q.ID=?";
        const string UsedSql = "select top 1 convert(varchar(20), AutoID) from SA_QuoDetails "
            + "where ID=? and isnull(fdhquantity,0)<>0";

        public static ApiResult Try(WorkContext ctx, string path)
        {
            if (ctx == null || ctx.Item == null)
            {
                return null;
            }
            WorkItem item = ctx.Item;
            if (path == V + "generate" && item.Type != null && item.Type.Name == "sale_order" && SaleQuoteRead.Is(item.Source))
            {
                PermCheck.Require(ctx, PermRegistry.DocGenKey("sale_order", SaleQuoteRead.KindName));
                ApiResult made = SaleGen.OrderFromQuote(ctx, item.Type, item.Id,
                    item.Head ?? new Dictionary<string, object>(), item.Lines);
                return PuAppRoutes.StampNewId(ctx, made);
            }
            if (!SaleQuoteRead.Is(item.Type))
            {
                return null;
            }
            return Route(ctx, path, item);
        }

        static ApiResult Route(WorkContext ctx, string path, WorkItem item)
        {
            if (path == V + "create")
            {
                PermCheck.Require(ctx, PermRegistry.DocKey(SaleQuoteRead.KindName, "create"));
                return PuAppRoutes.StampNewId(ctx, SaleQuoteCo.Create(ctx, item.Type, item.Head, item.Lines));
            }
            if (path == V + "update")
            {
                PermCheck.Require(ctx, PermRegistry.DocKey(SaleQuoteRead.KindName, "update"));
                return SaleQuoteCo.Update(ctx, item.Type, item.Id,
                    item.Head ?? new Dictionary<string, object>(), item.Lines ?? new object[0]);
            }
            if (path == V + "delete")
            {
                PermCheck.Require(ctx, PermRegistry.DocKey(SaleQuoteRead.KindName, "delete"));
                return SaleQuoteCo.Delete(ctx, item.Type, item.Id);
            }
            if (path == V + "verify")
            {
                return Verify(ctx, item.Type, item.Id, item.Action);
            }
            return null;
        }

        // 表头状态（code、verifier、verify_date、verify_sys、closer、wf、vstate）；不存在 404。
        internal static Dictionary<string, object> State(object conn, VoucherKind kind, int id)
        {
            Dictionary<string, object> snap = CoRows.HeadRow(conn, kind, id);
            if (snap == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            return snap;
        }

        // 修改、删除：未审核、未关闭、不在审批中（同销售订单）、没有销售订单参照它。
        internal static Dictionary<string, object> RequireEditable(object conn, VoucherKind kind, int id, string wfMessage)
        {
            Dictionary<string, object> snap = State(conn, kind, id);
            if (Verified(snap))
            {
                throw new BridgeException(409, "state_mismatch", "单据已审核");
            }
            if (CoRows.Col(snap, "closer").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
            SaleOrderCo.RefuseRunning(conn, kind, id, snap, wfMessage);
            RefuseDownstream(conn, id);
            return snap;
        }

        static void RefuseDownstream(object conn, int id)
        {
            if (Rows.Scalar(conn, DownSql, new object[] { id }) != null || Rows.Scalar(conn, UsedSql, new object[] { id }) != null)
            {
                throw new BridgeException(409, "state_mismatch", "销售报价单已有销售订单参照，请先删除销售订单");
            }
        }

        static bool Verified(Dictionary<string, object> snap)
        {
            return CoRows.Col(snap, "verifier").Length > 0;
        }

        static ApiResult Verify(WorkContext ctx, VoucherKind kind, int id, string action)
        {
            if (action != "verify" && action != "unverify")
            {
                throw new BridgeException(400, "bad_request", "action 必须是 verify 或 unverify");
            }
            bool on = action == "verify";
            PermCheck.Require(ctx, PermRegistry.DocKey(SaleQuoteRead.KindName, action));
            GateVerify(ctx.Conn, State(ctx.Conn, kind, id), id, on);
            RunVerify(ctx, id, on);
            return Verified(ctx, kind, id, action);
        }

        // 审核 / 弃审前的状态闸门：受审批流控制、状态不符、已关闭 409；弃审时有销售订单参照 409。
        static void GateVerify(object conn, Dictionary<string, object> snap, int id, bool on)
        {
            // 受审批流控制的报价单走 U8 的审批（提交、审批），不在这里直接审核、弃审。
            if (CoRows.FlagOf(snap, "wf") || PuInv.Num(CoRows.Col(snap, "vstate")) > 0m)
            {
                throw new BridgeException(409, "workflow_enabled", "销售报价单受审批流控制，请到 U8 客户端处理");
            }
            if (on == Verified(snap))
            {
                throw new BridgeException(409, "state_mismatch", on ? "单据已审核" : "单据未审核");
            }
            if (CoRows.Col(snap, "closer").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
            if (!on)
            {
                RefuseDownstream(conn, id);
            }
        }

        static void RunVerify(WorkContext ctx, int id, bool on)
        {
            object sys = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                SaSession.OpenSa(ctx.Conn, ctx.Session.Login, SaleQuoteRead.SaVt, out sys, out co);
                doms[0] = Rows.NewDom();
                doms[1] = Rows.NewDom();
                string err = SaSession.ReadSa(co, doms, id, ctx.Item);
                if (err.Length > 0)
                {
                    throw new BridgeException(409, "u8_rejected", err);
                }
                CoRows.RequireHead(doms[0], "ID", id);
                InTran(ctx, co, doms[0], on);
            }
            finally
            {
                SaSession.Release(sys, co, doms);
            }
        }

        // VerifyVouch 在请求连接的事务里（bManualTrans，同销售订单审核）：U8 拒绝时回滚并 409。
        static void InTran(WorkContext ctx, object co, object head, bool on)
        {
            object conn = ctx.Conn;
            WorkItem item = ctx.Item;
            bool open = false;
            try
            {
                CoTrans.Begin(conn);
                open = true;
                item.TranBefore = CoTrans.Count(conn);
                object ret = ComUtil.Call(co, "VerifyVouch", new object[] { head, on });
                item.TranAfter = CoTrans.Count(conn);
                string msg = ret == null ? "" : Convert.ToString(ret);
                CoRows.Note(item, "VerifyVouch " + (msg.Length == 0 ? "ok" : msg));
                if (msg.Length > 0)
                {
                    CoTrans.Rollback(conn);
                    open = false;
                    throw new BridgeException(409, "u8_rejected", msg);
                }
                CoTrans.CommitSeen(conn);
                open = false;
            }
            catch (Exception)
            {
                CoRows.CatchTran(conn, item, open);
                throw;
            }
        }

        // 提交后在新连接上回读：审核后审核人是登录操作员，弃审后审核人为空；不符 409。
        static ApiResult Verified(WorkContext ctx, VoucherKind kind, int id, string action)
        {
            Dictionary<string, object> after;
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                after = State(conn, kind, id);
            }
            finally
            {
                AdoXml.Close(conn);
            }
            string verifier = CoRows.Col(after, "verifier");
            string name = ctx.OperatorName == null ? "" : ctx.OperatorName.Trim();
            if (action == "verify" ? verifier.Length == 0 || verifier != name : verifier.Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", action == "verify" ? "审核人与登录操作员姓名不一致"
                    : "弃审后审核人仍在");
            }
            Dictionary<string, object> state = CoRows.StateOf(after);
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["type"] = kind.Name;
            body["acc"] = ctx.Item.Acc ?? "";
            body["id"] = id;
            body["action"] = action;
            body["verified_by"] = state["verifier"];
            body["verified_at"] = state["verified_at"];
            return ApiResult.Ok(body);
        }
    }
}
