using System;
using System.Collections.Generic;

namespace U8Co
{
    // 生产订单新增（vouchers/create，type=production_order），登录子系统 MO，与 U8 生产订单卡片同一套组件（MoOrderU8）：
    // 建空白 MOrderDs、取编号参数（AutoDocNoGenerateParam，未指定单号时预取 MO21 编号）、经 MOrder 业务对象赋值表头、行和子件，
    // 在 U8 自己的事务（MoU8Ctx.InTransaction）里 Pack 并保存：没给子件走 BFMomProcess_HMOSaveWithDocNoPara（按 BOM 展开），
    // 给了子件走 BFMomProcess_ExPortMOSave。提交前出错回滚并 409，提交时出错在新连接上按 MoId 或 MoCreateLost 回读确认。
    // 之后在新连接上回读单号、行状态和每行子件数。见 docs/u8-notes.md「生产订单新增与删除」。
    internal static class MoCreate
    {
        public const string CreateRule = "write:production_order:create";

        public static ApiResult Run(WorkContext ctx, VoucherKind kind, Dictionary<string, object> head, object[] lines)
        {
            U8Resolve.Enter();
            try
            {
                return Core(ctx, kind, head, lines);
            }
            finally
            {
                U8Resolve.Leave();
            }
        }

        static ApiResult Core(WorkContext ctx, VoucherKind kind, Dictionary<string, object> head, object[] lines)
        {
            if (kind == null || kind.Name != "production_order")
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持新增");
            }
            MoCreateAsk ask = MoCreateReq.Parse(head, lines);
            string user = Operator(ctx);
            PermContext perm = PermCheck.Of(ctx);
            PermRule rule = PermRegistry.ForKey(CreateRule);
            PermCheck.RequireRule(perm, rule);
            // 先查编码是否存在（不存在 400），再按数据权限判断（越权 403）。
            // 给了子件时另要「子件修改」（与修改时增删子件相同）。
            PermRule compRule = ask.HasComps ? PermRegistry.ForKey(MoComp.CompRule) : null;
            if (compRule != null)
            {
                PermCheck.RequireRule(perm, compRule);
            }
            MoCreateSql.Validate(ctx.Conn, ask);
            List<Dictionary<string, object>> rows = PermRows(ask.Lines);
            MoDelete.CheckRows(perm, rule, rows);
            MoDelete.CheckRows(perm, compRule, rows);
            MoCreateSql.Mark(ctx.Conn, ask);
            MoDry.CreateInput(ask);
            MoAdded done = Execute(ctx, ask);
            int id = Recover(ctx, ask, user, done);
            List<Dictionary<string, object>> after = Reread(ctx, id);
            return MoCreateOut.Result(kind, id, after, ask);
        }

        // 生产订单参照销售订单生成（MoGen）共用。
        internal static string Operator(WorkContext ctx)
        {
            string user = ctx.Item.Operator == null ? "" : ctx.Item.Operator.Trim();
            if (user.Length == 0)
            {
                throw new BridgeException(500, "internal", "缺少操作员");
            }
            return user;
        }

        // 数据权限按请求里的存货、部门、仓库判断（列名与 PermRegistry 的生产订单对象一致）；供应仓库、子件的存货和仓库各算一行。
        internal static List<Dictionary<string, object>> PermRows(List<MoLine> lines)
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            foreach (MoLine line in lines)
            {
                rows.Add(PermRow(line.InvCode, line.Dept, line.Wh));
                if (line.Cells.Has("supply_wh_code"))
                {
                    rows.Add(PermRow(line.InvCode, line.Dept, line.Cells.Text("supply_wh_code")));
                }
                foreach (MoCompLine comp in line.Comps)
                {
                    rows.Add(PermRow(comp.InvCode, "", comp.Cells.Text("wh_code")));
                }
            }
            return rows;
        }

        static Dictionary<string, object> PermRow(string inv, string dept, string wh)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["InvCode"] = inv;
            row["MDeptCode"] = dept;
            row["WhCode"] = wh;
            return row;
        }

        static MoAdded Execute(WorkContext ctx, MoCreateAsk ask)
        {
            if (ctx.Session == null)
            {
                throw new BridgeException(500, "internal", "没有 U8 登录");
            }
            using (MoU8Ctx u8 = MoU8Ctx.Open(ctx.Session.Token))
            {
                MoOrderU8 bf = MoOrderU8.Bind(u8, ctx.Item);
                MoOrderNew made = bf.BuildCreate(ask);
                DryRun.Stop(ctx, ask.HasComps ? "U8 BFMomProcess_ExPortMOSave" : "U8 BFMomProcess_HMOSaveWithDocNoPara");
                MoAdded done = new MoAdded();
                done.Lost = bf.SaveNew(made, ask.HasComps, out done.MoId);
                return done;
            }
        }

        // 在新连接上定下新订单：U8 给了 MoId 且该订单存在、制单人是本操作员就认它；
        // 否则按 MoCreateLost 严格比对找唯一一张。找不到一律结果未知 504，不能让调用方重投。
        static int Recover(WorkContext ctx, MoCreateAsk ask, string user, MoAdded done)
        {
            int id = 0;
            int loose = 1;
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                id = MoCreateSql.Owned(conn, done.MoId, user) ? done.MoId : MoCreateLost.Find(conn, ask, user, out loose);
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "MoCreate " + MoApi.FirstLine(ex.Message));
            }
            finally
            {
                AdoXml.Close(conn);
            }
            if (id > 0)
            {
                return id;
            }
            if (loose > 0 && done.Lost != null)
            {
                throw new BridgeException(504, "outcome_unknown", "U8 调用异常，可能已建成生产订单但无法确认，结果未知");
            }
            throw Unknown(done.Lost);
        }

        static BridgeException Unknown(Exception lost)
        {
            if (lost == null)
            {
                return new BridgeException(504, "outcome_unknown", "U8 已返回成功但未能回读新生产订单，结果未知");
            }
            string text = MoApi.FirstLine(lost.Message);
            return new BridgeException(504, "outcome_unknown",
                "U8 新增生产订单提交异常，结果未知" + (text.Length > 0 ? "：" + text : ""));
        }

        static List<Dictionary<string, object>> Reread(WorkContext ctx, int id)
        {
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                List<Dictionary<string, object>> rows = MoCreateSql.Lines(conn, id);
                if (rows.Count > 0)
                {
                    return rows;
                }
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "MoCreate " + MoApi.FirstLine(ex.Message));
            }
            finally
            {
                AdoXml.Close(conn);
            }
            throw new BridgeException(504, "outcome_unknown", "已新增生产订单但未能回读，MoId " + id);
        }

        sealed class MoAdded
        {
            public int MoId;
            public Exception Lost;
        }
    }
}
