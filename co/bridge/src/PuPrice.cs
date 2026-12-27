using System;
using System.Collections.Generic;

namespace U8Co
{
    // 供应商存货调价单：写路由分派、闸门、读取、删除。新增、修改见 PuPriceEdit，审核、弃审见 PuPriceVerify。
    // CO 是 VoucherCO_PU（VT 15，sBillType 空串），登录子系统 PU；保存只能用 VoucherSave，VoucherSave2 对 VT 15 不写任何数据。
    internal static class PuPrice
    {
        internal const int Vt = 15;
        internal const string Card = "pu03";
        const string V = "/u8co/v1/vouchers/";

        // 由 DispatchMore 调用；不是本类型返回 null。
        public static ApiResult Try(WorkContext ctx, string path)
        {
            WorkItem item = ctx == null ? null : ctx.Item;
            if (item == null || !PuPriceReq.Is(item.Type))
            {
                return null;
            }
            switch (path)
            {
                case V + "create":
                    Permit(ctx, "create");
                    return PuAppRoutes.StampNewId(ctx, PuPriceEdit.Create(ctx, item.Type, item.Head, item.Lines));
                case V + "update":
                    Permit(ctx, "update");
                    return PuPriceEdit.Update(ctx, item.Type, item.Id, item.Head, item.Lines);
                case V + "delete":
                    Permit(ctx, "delete");
                    return Delete(ctx, item.Type, item.Id);
                case V + "verify":
                    Permit(ctx, item.Action);
                    return item.Action == "verify"
                        ? PuPriceVerify.Verify(ctx, item.Type, item.Id)
                        : PuPriceVerify.Unverify(ctx, item.Type, item.Id);
            }
            return null;
        }

        static void Permit(WorkContext ctx, string op)
        {
            PermCheck.Require(ctx, PermRegistry.DocKey(PuPriceReq.KindName, op));
        }

        public static ApiResult Load(WorkContext ctx, VoucherKind kind, int id)
        {
            Dictionary<string, object> snap = State(ctx.Conn, kind, id);
            object[] doms = new object[2];
            try
            {
                ViewRead.Load(ctx.Conn, kind, id, doms, delegate { return CoRows.HeadRow(ctx.Conn, kind, id) != null; });
                return CoRows.Pack(kind, id, snap, doms);
            }
            finally
            {
                ComUtil.Final(doms[1]);
                ComUtil.Final(doms[0]);
            }
        }

        static ApiResult Delete(WorkContext ctx, VoucherKind kind, int id)
        {
            Gate(ctx.Conn, kind, id, "delete");
            Run(ctx, false, "Delete", delegate(object co, object[] doms)
            {
                Reload(ctx, kind, id, "delete", doms);
                object[] args = new object[] { doms[0], doms[1] };
                object ret = ComUtil.CallRef(co, "Delete", args, new int[] { 0, 1 });
                CoRows.Swap(doms, 0, args[0]);
                CoRows.Swap(doms, 1, args[1]);
                return ret;
            });
            return AfterCommit(ctx, id, delegate { return Gone(ctx, kind, id); });
        }

        static ApiResult Gone(WorkContext ctx, VoucherKind kind, int id)
        {
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                if (CoRows.HeadRow(conn, kind, id) != null)
                {
                    throw CommitReadback.Mismatch("单据仍在");
                }
            }
            finally
            {
                AdoXml.Close(conn);
            }
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["type"] = kind.Name;
            body["id"] = id;
            body["deleted"] = true;
            return ApiResult.Ok(body);
        }

        static Dictionary<string, object> State(object conn, VoucherKind kind, int id)
        {
            Dictionary<string, object> row = CoRows.HeadRow(conn, kind, id);
            if (row == null)
            {
                throw Reasons.DocumentNotFound("单据不存在");
            }
            return row;
        }

        // op：update / delete / verify / unverify。已审核的单据组件照样能保存，所以修改由桥拒绝。
        internal static void Gate(object conn, VoucherKind kind, int id, string op)
        {
            Dictionary<string, object> row = State(conn, kind, id);
            PurchaseCo.RefuseFlow(conn, kind, row);
            PuApp.GateVerify(row, op);
            if (op == "verify")
            {
                PuPriceSql.RequirePrices(conn, id);
            }
        }

        // 事务里：锁表头、再过一遍闸门、装载两张 DOM。
        internal static void Reload(WorkContext ctx, VoucherKind kind, int id, string op, object[] doms)
        {
            PuPriceSql.Lock(ctx.Conn, id);
            Gate(ctx.Conn, kind, id, op);
            ViewRead.Load(ctx.Conn, kind, id, doms, delegate { return CoRows.HeadRow(ctx.Conn, kind, id) != null; });
            CoRows.RequireHead(doms[0], kind.IdColumn, id);
        }

        internal delegate object PriceStep(object co, object[] doms);

        // 打开组件，在一个事务里执行 step；step 返回非空串是 U8 的拒绝原文（PuApp.RunTran）。
        internal static void Run(WorkContext ctx, bool verify, string name, PriceStep step)
        {
            object info = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                PuSession.Open(ctx, Vt, verify, out info, out co);
                object opened = co;
                PuApp.RunTran(ctx, name, delegate { return step(opened, doms); });
            }
            finally
            {
                PuApp.Release(info, co, doms);
            }
        }

        // 按引用传表头、表体的检查方法：VerifyVenAndInvPrice、VerifyVenAndInvPriceForUpdate（表体在前）。返回 U8 原文。
        internal static string Check(WorkContext ctx, object co, string method, object[] doms)
        {
            object[] args = new object[] { doms[1], doms[0] };
            string text = Values.Text(ComUtil.CallRef(co, method, args, new int[] { 0, 1 })).Trim();
            CoRows.Swap(doms, 1, args[0]);
            CoRows.Swap(doms, 0, args[1]);
            CoRows.Note(ctx.Item, method + " " + (text.Length == 0 ? "ok" : text));
            return text;
        }

        // 价格是否已存在（同客户端保存、审核前的检查）。true：已存在且调用方确认覆盖。
        internal static bool Exists(WorkContext ctx, object co, object[] doms)
        {
            string text = Check(ctx, co, "VerifyVenAndInvPrice", doms);
            bool blocked = false;
            List<object> rows = DomRows.RowsOf(doms[1]) ?? new List<object>();
            for (int i = 0; i < rows.Count; i++)
            {
                blocked = blocked || DomRows.Get(rows[i], "multilineserror").Trim() == "1";
            }
            return PuPriceRow.Judge(text, blocked, PuPriceReq.Overwrite(ctx.Item.Body, ctx.Item.Type));
        }

        internal delegate ApiResult Readback();

        // 已提交之后的回读：读失败一律 504。
        internal static ApiResult AfterCommit(WorkContext ctx, int id, Readback read)
        {
            try
            {
                return read();
            }
            catch (BridgeException ex)
            {
                if (ex.Code == "outcome_unknown")
                {
                    throw;
                }
                throw Unknown(ctx, id, ex);
            }
            catch (Exception ex)
            {
                throw Unknown(ctx, id, ex);
            }
        }

        static BridgeException Unknown(WorkContext ctx, int id, Exception ex)
        {
            CoRows.Note(ctx.Item, "回读 " + ex.Message);
            return new BridgeException(504, "outcome_unknown", "已提交但未能回读，标识 " + PuCalc.Text(id));
        }
    }
}
