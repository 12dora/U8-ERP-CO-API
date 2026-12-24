using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 单据关闭 / 打开统一入口（vouchers/close）。
    // 生产订单转 MoClose；其余可关闭类型按 VoucherCloseSpec 表走同一套权限、审批流、形态与状态闸门、事务和回读。
    internal static class VoucherClose
    {
        internal static int LinesMax { get { return LineCap.MaxLines; } }

        public static ApiResult Run(WorkContext ctx, VoucherKind kind, int id, string action, int[] lineIds)
        {
            if (kind == null)
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持关闭");
            }
            if (kind.Name == "production_order")
            {
                return MoClose.Run(ctx, kind, id, action, lineIds);
            }
            VoucherCloseSpec spec = VoucherCloseSpec.Find(kind.Name);
            if (spec == null)
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持关闭");
            }
            if (action != "close" && action != "open")
            {
                throw new BridgeException(400, "bad_request", "action 必须是 close 或 open");
            }
            RequirePerm(ctx, kind.Name, action);
            Dictionary<string, object> head = ReadHead(ctx.Conn, kind, spec, id);
            if (head == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            GateShape(spec, head);
            GateWorkflow(ctx.Conn, kind, spec, id, action, head);
            Dictionary<int, string> before = LoadClosers(ctx.Conn, kind, spec, id);
            Gate(spec, action, head, before, lineIds);
            CloseJob job = new CloseJob();
            job.Kind = kind;
            job.Spec = spec;
            job.Id = id;
            job.Action = action;
            job.LineIds = lineIds;
            job.Before = before;
            VoucherCloseRun.Execute(ctx, job);
            return Fresh(ctx, kind, spec, id, action, lineIds == null);
        }

        internal static PermRule RuleFor(string type, string action)
        {
            PermRule rule = PermRegistry.ForKey(VoucherCloseSpec.PermKey(type, action));
            if (rule == null)
            {
                throw new BridgeException(403, "no_permission", "未登记该单据类型的关闭或打开权限");
            }
            return rule;
        }

        static void RequirePerm(WorkContext ctx, string type, string action)
        {
            PermCheck.RequireRule(PermCheck.Of(ctx), RuleFor(type, action));
        }

        // 审批流闸门：仅对未审核单据放开的新路径（以及沿用主干行为的请购单）执行；
        // 已审核单据关闭 / 打开不新增审批流闸门，审批流表缺失时也不影响已审核单据。
        // conn 为 null 时只跑内存字段判断（供 --selftest）。
        internal static void GateWorkflow(object conn, VoucherKind kind, VoucherCloseSpec spec,
            int id, string action, Dictionary<string, object> head)
        {
            if (!spec.AlwaysGateWorkflow && IsVerified(spec, head))
            {
                return;
            }
            if (spec.Engine == CloseEngine.SaOrder)
            {
                string msg = "单据正在审批，不能" + (action == "close" ? "关闭" : "打开");
                SaleOrderCo.RefuseRunning(conn, kind, id, head, msg);
                return;
            }
            if (spec.Engine == CloseEngine.PuItems)
            {
                if (conn == null)
                {
                    if (CoRows.FlagOf(head, "wf"))
                    {
                        throw new BridgeException(409, "workflow_enabled", "单据已启用审批流，本期不支持");
                    }
                    return;
                }
                PurchaseCo.RefuseFlow(conn, kind, head);
                return;
            }
            if (CoRows.FlagOf(head, "wf"))
            {
                throw new BridgeException(409, "workflow_enabled", "单据已启用审批流，本期不支持");
            }
            if (conn != null)
            {
                StockCo.Gate(conn, kind, head);
            }
        }

        internal static void Gate(VoucherCloseSpec spec, string action, Dictionary<string, object> head,
            Dictionary<int, string> closers, int[] lineIds)
        {
            if (action == "close" && spec.RequireVerified && !IsVerified(spec, head))
            {
                throw new BridgeException(409, "state_mismatch", "单据未审核");
            }
            if (lineIds == null)
            {
                GateWhole(spec, action, CoRows.Col(head, "closer").Length > 0, closers);
                return;
            }
            if (!spec.RowClose)
            {
                throw new BridgeException(400, "bad_request", "该单据类型只支持整单关闭或打开");
            }
            if (lineIds.Length == 0 || lineIds.Length > LinesMax)
            {
                throw new BridgeException(400, "bad_request", "没有要处理的明细");
            }
            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < lineIds.Length; i++)
            {
                GateOne(action, closers, seen, lineIds[i]);
            }
        }

        static bool IsVerified(VoucherCloseSpec spec, Dictionary<string, object> head)
        {
            if (CoRows.Col(head, "verifier").Length == 0)
            {
                return false;
            }
            return !spec.VerifyDateRequired || CoRows.Col(head, "verify_date").Length > 0;
        }

        static void GateWhole(VoucherCloseSpec spec, string action, bool headShut, Dictionary<int, string> closers)
        {
            if (action == "close" && headShut)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
            if (action != "open")
            {
                return;
            }
            if (spec.WholeOpenRequiresHeadClosed)
            {
                if (!headShut)
                {
                    throw new BridgeException(409, "state_mismatch", "单据未关闭");
                }
                return;
            }
            if (!headShut && !AnyShut(closers))
            {
                throw new BridgeException(409, "state_mismatch", "单据未关闭");
            }
        }

        static void GateOne(string action, Dictionary<int, string> closers, HashSet<int> seen, int id)
        {
            string closer;
            if (id <= 0 || closers == null || !closers.TryGetValue(id, out closer))
            {
                throw new BridgeException(400, "bad_request", "明细行不存在");
            }
            if (!seen.Add(id))
            {
                throw new BridgeException(400, "bad_request", "明细行重复");
            }
            bool shut = Shut(closer);
            if (action == "close" && shut)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
            if (action == "open" && !shut)
            {
                throw new BridgeException(409, "state_mismatch", "单据未关闭");
            }
        }

        internal static void GateShape(VoucherCloseSpec spec, Dictionary<string, object> head)
        {
            string rule = spec.ShapeRule;
            if (rule == "sa_blue" || rule == "sa_red")
            {
                GateDispatchShape(head, rule == "sa_red");
                return;
            }
            if (rule == "pu_blue" && CoRows.Col(head, "bill_type") != "0")
            {
                throw new BridgeException(400, "bad_request", "仅支持蓝字到货单");
            }
            if (rule == "pu_red" && CoRows.Col(head, "bill_type") != "1")
            {
                throw new BridgeException(400, "bad_request", "仅支持采购退货单");
            }
            if (rule == "pu_app")
            {
                string bus = CoRows.Col(head, "bus_type");
                if (bus.Length > 0 && bus != PuAppFields.Bus)
                {
                    throw new BridgeException(409, "state_mismatch", "只支持普通采购的请购单");
                }
            }
        }

        static void GateDispatchShape(Dictionary<string, object> head, bool wantRed)
        {
            bool isRed = CoRows.FlagOf(head, "bReturnFlag");
            if (wantRed != isRed)
            {
                throw new BridgeException(400, "bad_request", wantRed ? "仅支持退货单" : "仅支持蓝字发货单");
            }
            if (CoRows.Col(head, "cVouchType") != "05")
            {
                throw new BridgeException(400, "bad_request", "仅支持发货单类型 05");
            }
            if (CoRows.FlagOf(head, "bFirst"))
            {
                throw new BridgeException(400, "bad_request", "不支持期初发货单");
            }
        }

        static Dictionary<string, object> ReadHead(object conn, VoucherKind kind, VoucherCloseSpec spec, int id)
        {
            string sql = "select "
                + CoRows.Ident(kind.VerifierColumn) + " as verifier, "
                + CoRows.Ident(kind.VerifyDateColumn) + " as verify_date, "
                + CoRows.Ident(spec.HeadCloserCol) + " as closer"
                + DateSelect(spec)
                + WorkflowSelect(spec)
                + ShapeSelect(spec)
                + " from " + CoRows.Ident(kind.HeadTable)
                + " where " + CoRows.Ident(kind.IdColumn) + "=?";
            return Rows.One(conn, sql, new object[] { id });
        }

        internal static string LoadHeadCloser(object conn, VoucherKind kind, VoucherCloseSpec spec, int id)
        {
            string sql = "select " + CoRows.Ident(spec.HeadCloserCol) + " as closer from "
                + CoRows.Ident(kind.HeadTable) + " where " + CoRows.Ident(kind.IdColumn) + "=?";
            Dictionary<string, object> row = Rows.One(conn, sql, new object[] { id });
            if (row == null)
            {
                throw new BridgeException(409, "state_mismatch", "提交前读不到单据");
            }
            return CoRows.Col(row, "closer");
        }

        static string DateSelect(VoucherCloseSpec spec)
        {
            string extra = "";
            if (spec.HeadDateCol.Length > 0)
            {
                extra += ", " + CoRows.Ident(spec.HeadDateCol) + " as closed_date";
            }
            if (spec.HeadSysCol.Length > 0)
            {
                extra += ", " + CoRows.Ident(spec.HeadSysCol) + " as closed_sys";
            }
            return extra;
        }

        static string WorkflowSelect(VoucherCloseSpec spec)
        {
            if (spec.Engine == CloseEngine.SaOrder)
            {
                return ", iswfcontrolled as wf, iverifystate as vstate";
            }
            if (spec.Engine == CloseEngine.PuItems)
            {
                return ", IsWfControlled as wf";
            }
            return ", iswfcontrolled as wf, iswfcontrolled";
        }

        static string ShapeSelect(VoucherCloseSpec spec)
        {
            if (spec.ShapeRule == "sa_blue" || spec.ShapeRule == "sa_red")
            {
                return ", bReturnFlag, cVouchType, bFirst";
            }
            if (spec.ShapeRule == "pu_blue" || spec.ShapeRule == "pu_red")
            {
                return ", iBillType as bill_type";
            }
            if (spec.ShapeRule == "pu_app")
            {
                return ", cBusType as bus_type";
            }
            return "";
        }

        internal static Dictionary<int, string> LoadClosers(object conn, VoucherKind kind, VoucherCloseSpec spec, int id)
        {
            Dictionary<int, string> map = new Dictionary<int, string>();
            if (spec.BodyCloserCol.Length == 0)
            {
                return map;
            }
            List<Dictionary<string, object>> rows = QueryLines(conn, kind, spec, id);
            for (int i = 0; i < rows.Count; i++)
            {
                int lineId = CoRows.AsId(CoRows.Col(rows[i], "line_id"));
                if (lineId > 0)
                {
                    map[lineId] = CoRows.Col(rows[i], "closer");
                }
            }
            return map;
        }

        internal static string LineOrderSql(VoucherKind kind, VoucherCloseSpec spec)
        {
            return spec.LineOrder.Length > 0 ? spec.LineOrder : CoRows.Ident(kind.LineIdColumn);
        }

        static List<Dictionary<string, object>> QueryLines(object conn, VoucherKind kind, VoucherCloseSpec spec, int id)
        {
            string col = spec.BodyCloserCol.Length > 0 ? CoRows.Ident(spec.BodyCloserCol) + " as closer" : "'' as closer";
            string sql = "select " + CoRows.Ident(kind.LineIdColumn) + " as line_id, " + col
                + " from " + CoRows.Ident(kind.BodyTable)
                + " where " + CoRows.Ident(kind.BodyFk) + "=? order by " + LineOrderSql(kind, spec);
            return LineCap.QueryLines(conn, sql, new object[] { id });
        }

        static ApiResult Fresh(WorkContext ctx, VoucherKind kind, VoucherCloseSpec spec, int id, string action, bool whole)
        {
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                Dictionary<string, object> head = ReadHead(conn, kind, spec, id);
                List<Dictionary<string, object>> lines = (whole && spec.WholeEmptyLines)
                    ? new List<Dictionary<string, object>>()
                    : QueryLines(conn, kind, spec, id);
                if (head == null)
                {
                    throw new InvalidOperationException("单据回读为空");
                }
                return ApiResult.Ok(Body(spec, id, action, head, lines, whole));
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "CloseFresh " + ex.Message);
                string done = action == "close" ? "已关闭" : "已打开";
                throw new BridgeException(504, "outcome_unknown",
                    kind.Title + done + "，但回读失败，标识 " + id.ToString(CultureInfo.InvariantCulture));
            }
            finally
            {
                AdoXml.Close(conn);
            }
        }

        internal static Dictionary<string, object> Body(VoucherCloseSpec spec, int id, string action,
            Dictionary<string, object> head, List<Dictionary<string, object>> lines, bool whole)
        {
            string closer = CoRows.Col(head, "closer");
            bool headShut = closer.Length > 0;
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["type"] = spec.Type;
            body["id"] = id;
            body["action"] = action;
            body["closed"] = headShut;
            body["closed_by"] = closer;
            body["closed_at"] = (!spec.ClearClosedAtWhenOpen || headShut) ? ClosedAt(head) : "";
            body["lines"] = (whole && spec.WholeEmptyLines)
                ? new List<Dictionary<string, object>>()
                : LineBodies(spec, headShut, lines);
            return body;
        }

        static List<Dictionary<string, object>> LineBodies(VoucherCloseSpec spec, bool headShut,
            List<Dictionary<string, object>> lines)
        {
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            for (int i = 0; lines != null && i < lines.Count; i++)
            {
                int lineId = CoRows.AsId(CoRows.Col(lines[i], "line_id"));
                if (lineId <= 0)
                {
                    continue;
                }
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["line_id"] = lineId;
                item["closed"] = spec.BodyCloserCol.Length > 0 ? CoRows.Col(lines[i], "closer").Length > 0 : headShut;
                list.Add(item);
            }
            return list;
        }

        static string ClosedAt(Dictionary<string, object> head)
        {
            string sys = FormatDate(head, "closed_sys");
            return sys.Length > 0 ? sys : FormatDate(head, "closed_date");
        }

        static string FormatDate(Dictionary<string, object> head, string key)
        {
            object value;
            if (head.TryGetValue(key, out value) && value is DateTime)
            {
                DateTime at = (DateTime)value;
                string pattern = at.TimeOfDay.Ticks == 0 ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss";
                return at.ToString(pattern, CultureInfo.InvariantCulture);
            }
            return CoRows.Col(head, key);
        }

        internal static bool Shut(string closer)
        {
            return closer != null && closer.Trim().Length > 0;
        }

        static bool AnyShut(Dictionary<int, string> closers)
        {
            if (closers == null)
            {
                return false;
            }
            foreach (KeyValuePair<int, string> pair in closers)
            {
                if (Shut(pair.Value))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
