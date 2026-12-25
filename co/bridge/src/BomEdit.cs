using System;
using System.Collections.Generic;

namespace U8Co
{
    // 物料清单修改（vouchers/update，type=bom，id=BomId）：BomU8（业务对象，写法同 U8 API 的 BomUpdate 差异更新），登录子系统 BO。
    // U8 保存时不看状态（实测），桥自己只改未审核（Status=1）、没进审批流的清单；
    // 目标是整张清单，目标里没有的行、替代料、定位符会被删掉，所以每行都带上现有的（保留），
    // 调用方在行上给了 substitutes / locators 才换（BomSubs）；子件、替代料按 DInvCode 和自由项重取物料，
    // 所以自由项一并重送（BomFree）；分段损耗 U8 不处理，原样保留；自定义项、领料部门、辅计量只在送了时才写，没送保留原值，
    // 改主用量时 U8 按计量单位组重算辅用量或换算率。
    // 读出现有全部行和标志，叠上调用方的 add / update / delete（BomMerge），写全部行。
    // 读清单之前先记下各行的版本，U8 事务内装载后再核对，期间别处改过的 409，不保存（BomStamp）。
    // 调用后在新连接上回读，表头（版本说明、生效日期、母件损耗率）和每行送给 U8 的全部字段、替代料、定位符与要写的一致才算成功；
    // 不一致时 IPC 错误 503、调用异常 504、U8 返回成功却不一致 409。
    internal static class BomEdit
    {
        public static ApiResult Run(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> head, object[] lines)
        {
            BomAsk ask = BomReq.ParseUpdate(head, lines);
            string today = ctx.Item.Date ?? "";
            PermContext perm = PermCheck.Of(ctx);
            PermRule rule = PermRegistry.ForKey(BomRoutes.UpdateRule);
            PermCheck.RequireRule(perm, rule);
            ask.Stamp = BomStamp.Read(ctx.Conn, id);
            Dictionary<string, object> before = BomRead.Head(ctx.Conn, id);
            BomState.Open(before, "修改");
            List<Dictionary<string, object>> current = BomRead.Lines(ctx.Conn, id);
            MoDelete.CheckRows(perm, rule, BomRoutes.ParentRows(CoRows.Col(before, "inv_code")));
            BomMerge.Merge(ask, before, current);
            if (ask.EffDate != CoRows.Col(before, "eff_date"))
            {
                BomSql.CheckEffDate(BomSql.Versions(ctx.Conn, ask.PartId), ask.EffDate, id);
            }
            BomSql.CheckRows(ctx.Conn, ask, Touched(ask), today);
            BomSql.FillDefaultWh(ctx.Conn, ask.Rows, ask.Existing, today);
            Exception lost = BomCom.Save(ctx, ask, true);
            Confirm(ctx, id, ask, lost);
            return BomOut.Saved(ctx, kind, id, "修改");
        }

        // 要查的行：新增的行和改了字段的行（存货、仓库、选配母件闸门按新增同一套规则查），没动的现有行不查。
        internal static List<BomRow> Touched(BomAsk ask)
        {
            HashSet<int> changed = new HashSet<int>();
            for (int i = 0; i < ask.Changes.Count; i++)
            {
                if (ask.Changes[i].Op == "update")
                {
                    changed.Add(ask.Changes[i].Seq);
                }
            }
            List<BomRow> rows = new List<BomRow>();
            for (int i = 0; i < ask.Rows.Count; i++)
            {
                if (changed.Contains(ask.Rows[i].Seq) || !ask.Existing.Contains(ask.Rows[i].Seq))
                {
                    rows.Add(ask.Rows[i]);
                }
            }
            return rows;
        }

        static void Confirm(WorkContext ctx, int id, BomAsk ask, Exception lost)
        {
            bool same = false;
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                same = Same(BomRead.Head(conn, id), BomRead.Lines(conn, id), ask);
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "BomEdit " + MoApi.FirstLine(ex.Message));
                throw new BridgeException(504, "outcome_unknown", "已提交修改但未能回读，BomId " + BomReq.Num(id));
            }
            finally
            {
                AdoXml.Close(conn);
            }
            if (!same)
            {
                throw BomOut.Unreached(lost, "修改", id);
            }
        }

        // 回读与要写的整套状态比对（BomSelfTest 也用）：表头（两类清单各自没有的项两边都是空），行数，每行 BomRow.SameAs。
        internal static bool Same(Dictionary<string, object> head, List<Dictionary<string, object>> lines, BomAsk ask)
        {
            if (CoRows.Col(head, "eff_date") != ask.EffDate || CoRows.Col(head, "version_desc").Trim() != ask.VersionDesc.Trim()
                || CoRows.Col(head, "ident_desc").Trim() != ask.IdentDesc.Trim()
                || BomSql.Dec(CoRows.Col(head, "parent_scrap")) != ask.ParentScrap || lines.Count != ask.Rows.Count)
            {
                return false;
            }
            for (int i = 0; i < lines.Count; i++)
            {
                if (!BomRead.RowOf(lines[i]).SameAs(ask.Rows[i]))
                {
                    return false;
                }
            }
            return true;
        }
    }
}
