using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 来源为发货单的销售出库单修改：改日期（表头 ddate）、行数量可加可减，以及复合修改（SaleOutJointReq）——
    // 同一事务里依次：弃审（reverify 或 unverify，且已审核）→ 发货单加数量的行（变更，SaleEditMore.ChangeIn）→ 出库单 Update →
    // 发货单减数量的行（变更）→ 审核（reverify 且原已审核；unverify 不审核，留给仓库）→ 提交。任何一步失败整笔回滚：U8 返回 false 时可能已写了一部分
    // （实测审核库存不足、超发货单出库时都已写库），回滚把现存量、发货行累计出库、订单累计发货、审核人等全部恢复（测试账套实测）。
    // 次序依据 U8 的拒绝：发货单数量低于已出库 U8 拒绝，所以减数量时出库单在前；超发货单出库（库存选项 bOverDispOut 关）
    // U8 拒绝，所以加数量时发货单在前。出库单的 Load 在事务外（USERPCO.Load 不保证在本连接的事务里），
    // 弃审之后把 DOM 的 ufts 换成本事务里的新值、去掉审核人和审核日期，否则 U8 报「已经被其他人修改」「已经审核，不能修改」。
    internal static partial class StockEditSrc
    {
        const string LinesSql = "select convert(varchar(20), AutoID) as id, convert(varchar(20), isnull(iDLsID,0)) as dl,"
            + " convert(varchar(40), iQuantity) as q from rdrecords32 where ID=?";
        const string DispLineSql = "select convert(varchar(20), DLID) as dlid, convert(varchar(40), isnull(iQuantity,0)) as q,"
            + " convert(varchar(40), isnull(fOutQuantity,0)) as fo from DispatchLists where iDLsID=?";
        internal const string OverDispatchCode = "over_dispatch";
        const string DispDateSql = "select convert(varchar(10), dDate, 120) as d from DispatchList where DLID=?";

        // 运行时解析复合参数；来源不是发货单的出库单不收（409）。
        static SaleOutJoint JointOf(WorkContext ctx, VoucherKind kind, string source)
        {
            SaleOutJoint joint = SaleOutJointReq.Parse(ctx.Item == null ? null : ctx.Item.Body, kind);
            if (joint.Active && source != "发货单")
            {
                throw new BridgeException(409, "state_mismatch", "只有来源为发货单的销售出库单能带改发货单或重新审核");
            }
            return joint;
        }

        // reverify 或 unverify 且已审核：闸门按未审核看（记账、下游、审批流照查），由事务里的弃审、审核处理审核状态。
        static Dictionary<string, object> GateView(VoucherKind kind, Dictionary<string, object> before, SaleOutJoint joint)
        {
            if (!(joint.Reverify || joint.Unverify) || StockMsg.Col(before, kind.VerifierColumn).Length == 0)
            {
                return before;
            }
            Dictionary<string, object> view = new Dictionary<string, object>(before, StringComparer.OrdinalIgnoreCase);
            view[kind.VerifierColumn] = "";
            return view;
        }

        // 调 U8 之前：拆出表头 ddate 并核对，发货单的行属于本单的来源，超发货单出库按 U8 的库存选项预先拒绝，发货单变更的权限。
        static void PrepJoint(WorkContext ctx, EditReq req, Dictionary<string, object> before)
        {
            if (req.Kind.Name != "sale_out")
            {
                return;
            }
            req.Audited = (req.Joint.Reverify || req.Joint.Unverify) && StockMsg.Col(before, req.Kind.VerifierColumn).Length > 0;
            req.Date = TakeDate(ctx, req);
            List<Dictionary<string, object>> mine = LineCap.QueryLines(ctx.Conn, LinesSql, new object[] { req.Id });
            if (req.Joint.DispatchId > 0)
            {
                RequireSource(ctx.Conn, req.Joint, mine);
                VoucherChangeGate.Permit(ctx, Kinds.Find("dispatch"), req.Joint.DispatchId);
                TakeDispatchDate(ctx, req);
            }
            if (!AccOption.Bool(ctx.Conn, "ST", "bOverDispOut", false))
            {
                RefuseOverDispatch(ctx.Conn, req, mine);
            }
        }

        // 表头 ddate（不分大小写）：yyyy-MM-dd，所在期间库存未结账（U8 自己也拒绝：「单据日期所在月份已经结账」）。
        static string TakeDate(WorkContext ctx, EditReq req)
        {
            string key = null;
            foreach (string name in req.Head.Keys)
            {
                if (string.Equals(name, "ddate", StringComparison.OrdinalIgnoreCase))
                {
                    key = name;
                }
            }
            if (key == null)
            {
                return null;
            }
            string text = Values.Text(req.Head[key]).Trim();
            req.Head.Remove(key);
            DateTime day;
            if (!DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            {
                throw BridgeException.BadField("head.ddate", "ddate 必须是 yyyy-MM-dd");
            }
            if (StockPosClearSql.Closed(ctx.Conn, ctx.Item.Acc, text))
            {
                throw new BridgeException(409, StockPosClear.PeriodCode, "出库日期所在月份库存已结账");
            }
            // 原日期所在月份已结账的出库单也不能挪出来（不放过已结账月份的单据；跨月检查只比新日期，这里补上旧日期）。
            string old = CoRows.Col(Rows.One(ctx.Conn, AuditSql, new object[] { req.Id }), "d");
            if (old.Length > 0 && old != text && StockPosClearSql.Closed(ctx.Conn, ctx.Item.Acc, old))
            {
                throw new BridgeException(409, StockPosClear.PeriodCode, "出库单原日期所在月份库存已结账，不能改日期");
            }
            return text;
        }

        // dispatch.ddate：与发货单现日期相同的不改；不同时原日期、新日期的销售管理结账由 SalePeriodGate 查（fail closed）。
        static void TakeDispatchDate(WorkContext ctx, EditReq req)
        {
            string want = req.Joint.DispatchDate;
            string old = CoRows.Col(Rows.One(ctx.Conn, DispDateSql, new object[] { req.Joint.DispatchId }), "d");
            if (want == null || want == old)
            {
                return;
            }
            SalePeriodGate.RefuseMove(ctx.Conn, ctx.Item.Acc, old, want, SaleOutJointReq.DispatchKey + "." + SaleOutJointReq.DateKey);
            req.DispDate = want;
        }

        // 本单每一行都挂在 dispatch.id 这张发货单上。
        static void RequireSource(object conn, SaleOutJoint joint, List<Dictionary<string, object>> mine)
        {
            for (int i = 0; i < mine.Count; i++)
            {
                Dictionary<string, object> line = Rows.One(conn, DispLineSql, new object[] { CoRows.AsId(CoRows.Col(mine[i], "dl")) });
                if (line == null || CoRows.AsId(CoRows.Col(line, "dlid")) != joint.DispatchId)
                {
                    throw new BridgeException(409, "state_mismatch", "出库单不是参照 dispatch.id 这张发货单生成的");
                }
            }
        }

        // 库存选项「允许超发货单出库」关闭时：每个发货行改后的累计出库（现累计 − 本单旧数量 + 本单新数量）不能超过改后的发货数量。
        static void RefuseOverDispatch(object conn, EditReq req, List<Dictionary<string, object>> mine)
        {
            Dictionary<int, decimal> wanted = WantedQty(req.Lines);
            Dictionary<int, decimal> dispNew = WantedQty(req.Joint.DispatchLines);
            Dictionary<int, decimal> delta = new Dictionary<int, decimal>();
            for (int i = 0; i < mine.Count; i++)
            {
                decimal want;
                decimal old = Dec(CoRows.Col(mine[i], "q"));
                if (!wanted.TryGetValue(CoRows.AsId(CoRows.Col(mine[i], "id")), out want))
                {
                    want = old;
                }
                int dl = CoRows.AsId(CoRows.Col(mine[i], "dl"));
                decimal sum;
                delta.TryGetValue(dl, out sum);
                delta[dl] = sum + want - old;
            }
            foreach (KeyValuePair<int, decimal> kv in delta)
            {
                Dictionary<string, object> line = Rows.One(conn, DispLineSql, new object[] { kv.Key });
                if (line == null || kv.Value <= 0m)
                {
                    continue;
                }
                decimal cap;
                if (!dispNew.TryGetValue(kv.Key, out cap))
                {
                    cap = Dec(CoRows.Col(line, "q"));
                }
                if (Dec(CoRows.Col(line, "fo")) + kv.Value > cap + 0.000001m)
                {
                    throw new BridgeException(409, OverDispatchCode,
                        "超过发货数量出库：账套的库存选项不允许超发货单出库（发货行 " + kv.Key.ToString(CultureInfo.InvariantCulture) + "）");
                }
            }
        }

        // 请求里各行 line_id → iquantity（没给数量的行不在里面）。
        static Dictionary<int, decimal> WantedQty(object[] lines)
        {
            Dictionary<int, decimal> map = new Dictionary<int, decimal>();
            for (int i = 0; lines != null && i < lines.Length; i++)
            {
                Dictionary<string, object> line = lines[i] as Dictionary<string, object>;
                decimal qty;
                if (line != null && string.Equals(Values.Text(Raw(line, "op")).Trim(), "delete", StringComparison.OrdinalIgnoreCase))
                {
                    // 删掉的行按 0 计（超发货单预检时累计出库随之减少）。
                    map[CoRows.AsId(Raw(line, "line_id"))] = 0m;
                    continue;
                }
                if (line != null && Sent(line, "iquantity")
                    && StockUnits.AskQty(Values.Text(Raw(line, "iquantity")).Trim(), out qty))
                {
                    map[CoRows.AsId(Raw(line, "line_id"))] = qty;
                }
            }
            return map;
        }

        // 弃审之后：表头 DOM 的 ufts 换成本事务里的新值，去掉审核人、审核日期。
        static void Reopen(object conn, EditReq req, object headDom)
        {
            List<object> heads = DomRows.RowsOf(headDom);
            try
            {
                List<string> names = DomRows.Schema(headDom);
                StockDom.SetCell(headDom, heads[0], Canonical(names, "ufts") ?? "ufts", StockCall.Ufts(conn, req.Kind, req.Id), names);
                string[] drop = new string[] { req.Kind.VerifierColumn, req.Kind.VerifyDateColumn };
                for (int i = 0; i < drop.Length; i++)
                {
                    string name = Canonical(names, drop[i]);
                    if (name != null)
                    {
                        ComUtil.Call(heads[0], "removeAttribute", new object[] { name });
                    }
                }
            }
            finally
            {
                Release(heads);
            }
        }
    }
}
