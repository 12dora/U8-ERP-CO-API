using System;
using System.Collections.Generic;
using System.Data;

namespace U8Co
{
    // 生产订单删除（vouchers/delete，type=production_order，id=MoId），登录子系统 MO，与 U8 生产订单卡片同一套组件（MoOrderU8）：
    // 装载整张订单 → MOrder.Delete → BFMomProcess_HMOSaveWithDocNoPara（按选项写变更日志），在 U8 自己的事务里提交。
    // 调用前查完闸门：集合生产订单（CollectiveFlag 非 0）不删，行状态只能是 1 / 2（未审核），
    // 审批流控制且已提交的拒绝，已被材料出库（iMPoIds = 子件 AllocateId）或产成品入库（iMPoIds = 行 MoDId）引用的拒绝。
    // 调用后在新连接上确认 mom_order 已没有这张订单。见 docs/u8-notes.md「生产订单新增与删除」。
    internal static class MoDelete
    {
        public const string DeleteRule = "write:production_order:delete";
        const string RowsSql = "select o.MoCode, convert(varchar(20), d.MoDId) as MoDId, convert(varchar(10), d.Status) as Status,"
            + " convert(varchar(10), isnull(d.IsWFControlled,0)) as wf, convert(varchar(10), isnull(d.iVerifyState,0)) as vs,"
            + " convert(varchar(10), isnull(d.CollectiveFlag,0)) as cf, d.InvCode, d.MDeptCode, d.WhCode"
            + " from mom_order o join mom_orderdetail d on d.MoId=o.MoId where o.MoId=? order by d.SortSeq, d.MoDId";
        const string DownSql = "select top 1 x.kind from ("
            + "select 'material_out' as kind from rdrecords11 b join mom_moallocate a on a.AllocateId=b.iMPoIds"
            + " join mom_orderdetail d on d.MoDId=a.MoDId where d.MoId=?"
            + " union all select 'product_in' as kind from rdrecords10 b join mom_orderdetail d on d.MoDId=b.iMPoIds"
            + " where d.MoId=?) x order by x.kind";
        const string GoneSql = "select count(*) as n from mom_order where MoId=?";

        public static ApiResult Run(WorkContext ctx, VoucherKind kind, int id)
        {
            U8Resolve.Enter();
            try
            {
                return Core(ctx, kind, id);
            }
            finally
            {
                U8Resolve.Leave();
            }
        }

        static ApiResult Core(WorkContext ctx, VoucherKind kind, int id)
        {
            if (kind == null || kind.Name != "production_order")
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持删除");
            }
            PermContext perm = PermCheck.Of(ctx);
            PermRule rule = PermRegistry.ForKey(DeleteRule);
            PermCheck.RequireRule(perm, rule);
            List<Dictionary<string, object>> rows = LineCap.QueryLines(ctx.Conn, RowsSql, new object[] { id });
            if (rows.Count == 0)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            Gate(ctx.Conn, id, rows);
            CheckRows(perm, rule, rows);
            string code = CoRows.Col(rows[0], "MoCode");
            Exception lost = Execute(ctx, id, code);
            Confirm(ctx, id, code, lost);
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["type"] = kind.Name;
            body["id"] = id;
            body["code"] = code;
            body["deleted"] = true;
            return ApiResult.Ok(body);
        }

        static Exception Execute(WorkContext ctx, int id, string code)
        {
            if (ctx.Session == null)
            {
                throw new BridgeException(500, "internal", "没有 U8 登录");
            }
            using (MoU8Ctx u8 = MoU8Ctx.Open(ctx.Session.Token))
            {
                MoOrderU8 bf = MoOrderU8.Bind(u8, ctx.Item);
                DataSet ds = bf.Load(id, false);
                MoStatusPlan.CheckNoRepetitive(ds);
                DryRun.Stop(ctx, "U8 BFMomProcess_HMOSaveWithDocNoPara");
                return bf.Delete(ds, id, code);
            }
        }

        // U8 的 Usp_MO_Del 只删 Status 1 / 2 的行；审批流控制且已提交（iVerifyState=1）在 BE 里就拒绝。
        static void Gate(object conn, int id, List<Dictionary<string, object>> rows)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                if (CoRows.Col(rows[i], "cf") != "0")
                {
                    throw new BridgeException(409, "state_mismatch", "集合生产订单请在 U8 客户端删除");
                }
                string status = CoRows.Col(rows[i], "Status");
                if (status != "1" && status != "2")
                {
                    throw new BridgeException(409, "state_mismatch", "已审核或关闭的生产订单不能删除");
                }
            }
            for (int i = 0; i < rows.Count; i++)
            {
                if (CoRows.Col(rows[i], "wf") == "1" && CoRows.Col(rows[i], "vs") == "1")
                {
                    throw new BridgeException(409, "workflow_enabled", "生产订单已提交审批，不能删除");
                }
            }
            string down = Rows.Scalar(conn, DownSql, new object[] { id, id });
            if (down == "material_out")
            {
                throw new BridgeException(409, "state_mismatch", "生产订单已被材料出库单引用，不能删除");
            }
            if (down == "product_in")
            {
                throw new BridgeException(409, "state_mismatch", "生产订单已被产成品入库单引用，不能删除");
            }
        }

        // 每一行都要在操作员的数据权限内（存货、部门、仓库；与生产订单关闭同一套对象）。新增按请求的行判断。
        internal static void CheckRows(PermContext perm, PermRule rule, List<Dictionary<string, object>> rows)
        {
            if (perm == null || perm.Supervisor || rule == null)
            {
                return;
            }
            for (int r = 0; r < rows.Count; r++)
            {
                for (int i = 0; i < rule.Objs.Length; i++)
                {
                    PermObj o = rule.Objs[i];
                    if (perm.Controls(o.Obj, o.Module ?? rule.Module) && !PermCheck.RowOk(perm, o, rows[r]))
                    {
                        throw new BridgeException(403, "no_permission", PermCheck.DeniedData);
                    }
                }
            }
        }

        // 回读确认订单已不在。提交时异常仍未删掉报 504；U8 返回成功却仍在同样 504（CommitReadback）。
        static void Confirm(WorkContext ctx, int id, string code, Exception lost)
        {
            if (Gone(ctx, id, code))
            {
                return;
            }
            if (lost != null)
            {
                string text = MoApi.FirstLine(lost.Message);
                throw new BridgeException(504, "outcome_unknown",
                    "U8 删除提交异常，结果未知，生产订单 " + code + (text.Length > 0 ? "：" + text : ""));
            }
            throw CommitReadback.Mismatch("生产订单仍在");
        }

        static bool Gone(WorkContext ctx, int id, string code)
        {
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                string n = Rows.Scalar(conn, GoneSql, new object[] { id });
                return n != null && n.Trim() == "0";
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "MoDelete " + MoApi.FirstLine(ex.Message));
                throw new BridgeException(504, "outcome_unknown", "已提交删除但未能回读，生产订单 " + code);
            }
            finally
            {
                AdoXml.Close(conn);
            }
        }
    }
}
