using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 取消货位（vouchers/position_clear {type, id, line_id?}）：撤销库存单据（整张或一行）已指定的货位，单据本身保留。
    // 走 U8 组件，调用放在桥自己的事务里（CoTrans）：
    //   整单 USERPCO.VoucherCO.ClearPosition（StockPosGuard.Clear，与删除前清货位同一调用）；
    //   一行 同一 VoucherCO 的 Login 交给 USERPDMO.InvPostionPst，ClearPosition 带表体 AutoID。
    // 实测两种调用都认调用方事务；货位结存不够时返回 false 但已写了一部分（记录删掉、结存为负），所以失败一律回滚。
    // U8 不查会计期间和记账，桥拒绝库存已结账月份的单据（409 period_closed）。读回核对后提交，预演在提交点回滚。
    internal static class StockPosClear
    {
        public const string Op = "position_clear";
        public const string Path = "/u8co/v1/vouchers/" + Op;
        public const string LineKey = "line_id";
        public const string PeriodCode = "period_closed";
        public const string NoBins = "单据没有指定货位";
        public const string ClosedText = "库存已结账的月份不能取消货位";
        public const string LineRefused = "U8 拒绝取消该行货位（货位结存不允许为负）";
        public const string Mismatch = "U8 取消货位的结果与请求不一致";
        public const string BadKind = "该单据类型不支持取消货位";
        public const string BadLine = "明细行不存在";
        const string LineProgId = "USERPDMO.InvPostionPst";
        // 登录前字段表（Requests.RouteSpecs）：路径加除公共字段外的顶层键。
        internal static readonly string[] Spec = new string[] { Path, "type", "id", LineKey };
        // 支持的类型：收发记录单据（表头 cWhCode、表体 cPosition、货位台账按 RdID）。
        internal static readonly string[] KindNames = new string[]
        {
            "purchase_in", "other_in", "other_out", "product_in", "material_out", "sale_out"
        };

        public static string RuleKey(string kind)
        {
            return "write:voucher:" + kind + ":" + Op;
        }

        public static bool Handles(VoucherKind kind)
        {
            return kind != null && Array.IndexOf(KindNames, kind.Name) >= 0;
        }

        // 登录前的类型闸门（Requests.KindGuards）。
        public static void GuardKind(VoucherKind kind)
        {
            if (!Handles(kind))
            {
                throw new BridgeException(400, "bad_request", BadKind, "type");
            }
        }

        // 请求里的 line_id：可省（整单，返回 0），给了必须是正整数。登录前和处理时各取一次。
        public static int LineOf(Dictionary<string, object> body)
        {
            return ArapWriteoffReq.Id(Requests.Field(body, LineKey), LineKey, false);
        }

        public static ApiResult Run(WorkContext ctx)
        {
            if (ctx == null || ctx.Item == null || ctx.Item.Body == null)
            {
                throw new BridgeException(500, "internal", "取消货位请求缺少请求体");
            }
            VoucherKind kind = ctx.Item.Type;
            GuardKind(kind);
            int line = LineOf(ctx.Item.Body);
            PermRule rule = PermRegistry.ForKey(RuleKey(kind.Name));
            PermContext perm = PermCheck.Of(ctx);
            PermCheck.RequireRule(perm, rule);
            bool open = false;
            try
            {
                CoTrans.Begin(ctx.Conn);
                open = true;
                ctx.Item.TranBefore = CoTrans.Count(ctx.Conn);
                PosClearDoc doc = StockPosClearSql.Load(ctx.Conn, kind, ctx.Item.Id, line);
                Permit(perm, rule, doc);
                StockPosClearSql.Require(ctx.Conn, ctx.Item.Acc, kind, doc);
                Clear(ctx, kind, doc);
                ctx.Item.TranAfter = CoTrans.Count(ctx.Conn);
                DryRun.Set("cleared", doc.Rows);
                CoTrans.CommitSeen(ctx.Conn);
                open = false;
                CoRows.Note(ctx.Item, Note(kind, doc));
                return ApiResult.Ok(Body(kind, doc));
            }
            catch (DryRunDone)
            {
                throw;
            }
            catch (Exception)
            {
                CoRows.CatchTran(ctx.Conn, ctx.Item, open);
                throw;
            }
        }

        // 数据权限：本次要清的每一行（整单是全部表体行）的仓库、存货都要放行。
        internal static void Permit(PermContext perm, PermRule rule, PosClearDoc doc)
        {
            // 没有表体行的单据也要过仓库权限（循环不会执行）。
            if (doc.Inventory.Count == 0 && perm != null && rule != null
                && !perm.Allow(PermObj.Warehouse, doc.Warehouse, rule.Module))
            {
                throw new BridgeException(403, "no_permission", PermCheck.DeniedData);
            }
            for (int i = 0; i < doc.Inventory.Count; i++)
            {
                Dictionary<string, object> row = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                row["cWhCode"] = doc.Warehouse;
                row["cInvCode"] = doc.Inventory[i];
                if (!PermCheck.RowAllowed(perm, rule, row))
                {
                    throw new BridgeException(403, "no_permission", PermCheck.DeniedData);
                }
            }
        }

        // 调组件并在同一事务里回读。U8 若自行结束了事务，任何失败都改报 504（StockCall.AfterCheck）。
        static void Clear(WorkContext ctx, VoucherKind kind, PosClearDoc doc)
        {
            string label = "取消货位 " + kind.Name + " " + doc.Id.ToString(CultureInfo.InvariantCulture);
            object co = null;
            try
            {
                co = StockCall.OpenCo(ctx);
                object held = co;
                StockCall.AfterCheck(ctx, delegate(object conn)
                {
                    if (doc.Line == 0)
                    {
                        StockPosGuard.Clear(ctx, held, kind, doc.Id);
                    }
                    else
                    {
                        ClearLine(ctx, held, kind, doc);
                    }
                    StockPosClearSql.Confirm(conn, kind, doc);
                }, label);
            }
            finally
            {
                ComUtil.Final(co);
            }
        }

        // USERPDMO.InvPostionPst.ClearPosition("<RdID>", "<类型短码>", conn, "<RdsID>")，by-ref {1,2,3}；Login 用 VoucherCO 的。
        static void ClearLine(WorkContext ctx, object co, VoucherKind kind, PosClearDoc doc)
        {
            object login = null;
            object pst = null;
            try
            {
                login = ComUtil.Get(co, "Login");
                pst = ComUtil.Create(LineProgId);
                if (pst == null)
                {
                    throw new BridgeException(503, "com_unavailable", "U8 组件未注册");
                }
                ComUtil.Set(pst, "Login", login);
                object[] args = new object[]
                {
                    doc.Id.ToString(CultureInfo.InvariantCulture), kind.StType, ctx.Conn,
                    doc.Line.ToString(CultureInfo.InvariantCulture)
                };
                try
                {
                    object ret = ComUtil.CallRef(pst, "ClearPosition", args, new int[] { 1, 2, 3 });
                    if (!Values.Flag(ret))
                    {
                        CoRows.Note(ctx.Item, "InvPostionPst.ClearPosition false");
                        throw new BridgeException(409, "u8_rejected", LineRefused);
                    }
                }
                finally
                {
                    StockCall.SeenConn(ctx, ctx.Conn, args, 2);
                }
            }
            finally
            {
                ComUtil.Final(pst);
                ComUtil.Final(login);
            }
        }

        static string Note(VoucherKind kind, PosClearDoc doc)
        {
            string text = Op + " " + kind.Name + " " + doc.Id.ToString(CultureInfo.InvariantCulture);
            if (doc.Line > 0)
            {
                text += " line " + doc.Line.ToString(CultureInfo.InvariantCulture);
            }
            return text + " cleared " + doc.Rows.ToString(CultureInfo.InvariantCulture);
        }

        // 响应。cleared 是删掉的货位记录行数；整单不带 line_id。
        internal static Dictionary<string, object> Body(VoucherKind kind, PosClearDoc doc)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["type"] = kind.Name;
            body["id"] = doc.Id;
            body["code"] = doc.Code;
            if (doc.Line > 0)
            {
                body[LineKey] = doc.Line;
            }
            body["cleared"] = doc.Rows;
            return body;
        }
    }

    // 事务里读到的单据：表头、本次涉及行的存货、要清掉的货位记录行数。
    internal sealed class PosClearDoc
    {
        public int Id;
        // 0 表示整张单据。
        public int Line;
        public string Code;
        public string Date;
        public string Warehouse;
        public bool BinWarehouse;
        public List<string> Inventory = new List<string>();
        public int Rows;
    }
}
