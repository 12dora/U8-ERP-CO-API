using System;
using System.Collections.Generic;

namespace U8Co
{
    internal static class SoSave
    {
        // pins：核对字段（SalePins），Save 之后、提交之前补写并回读；可为 null。
        public static int SaveNew(WorkContext ctx, object co, object[] doms, SalePins pins, out string savedCode)
        {
            object conn = ctx.Conn;
            WorkItem item = ctx.Item;
            bool open = false;
            savedCode = "";
            try
            {
                CoTrans.Begin(conn);
                open = true;
                item.TranBefore = CoTrans.Count(conn);
                int max = SavedVoucher.MaxBefore(conn, "sale_order");
                Allocate(co, doms, item);
                string code = SoDom.Attr(doms[0], "cSOCode");
                savedCode = code;
                // VoucherState 0 = 销售新增。vNewID、DomConfig 是 VB6 ByRef 可选参数：传 Missing 会 DISP_E_TYPEMISMATCH，
                // 所以 vNewID 给真值、DomConfig 整个不传。
                object[] args = new object[] { doms[0], doms[1], (short)0, "" };
                object ret = ComUtil.CallRef(co, "Save", args, new int[] { 3 });
                item.TranAfter = CoTrans.Count(conn);
                string msg = ret == null ? "" : Convert.ToString(ret);
                CoRows.Note(item, "Save " + msg);
                if (msg.Length > 0)
                {
                    CoTrans.Rollback(conn);
                    open = false;
                    throw new BridgeException(409, "u8_rejected", msg);
                }
                // 新单只认 Save 给的主键，单号按主键读回（SavedVoucher）。
                SavedAsk ask = SavedVoucher.Ask("sale_order", args[3], doms[0], "ID", max);
                int id = SavedVoucher.Settle(conn, item, ask);
                code = ask.SavedCode;
                savedCode = code;
                SalePins.Settle(conn, item, pins, id, code);
                SaleParity.EnforceAfter(ctx, "sale_order", id, "销售订单 " + code, false);
                DocMark.Created(conn, "sale_order", id, code);
                CoTrans.CommitSeen(conn);
                open = false;
                KeepCode(doms[0], code, item);
                return id;
            }
            catch (Exception)
            {
                CoRows.CatchTran(conn, item, open);
                throw;
            }
        }

        // 成功提交之后再把单号写回 DOM。这里失败不能把已经保存的订单回滚掉。
        static void KeepCode(object dom, string code, WorkItem item)
        {
            try
            {
                if (code.Length == 0 || SoDom.Attr(dom, "cSOCode").Length > 0)
                {
                    return;
                }
                SoDom.SetAttr(dom, "cSOCode", code);
            }
            catch (Exception ex)
            {
                // 订单已经提交。这里只是回写 DOM，失败不能让调用方以为保存失败而重试。
                CoRows.Note(item, "KeepCode " + ex.Message);
            }
        }

        static void Allocate(object co, object[] doms, WorkItem item)
        {
            // GetVoucherNO 不给号时再试 GetVoucherTrueNO，仍没有则交给 Save。
            string no = AskNo(co, doms, item, "GetVoucherNO");
            if (no.Length == 0)
            {
                no = SoDom.Attr(doms[0], "cSOCode");
            }
            if (no.Length == 0)
            {
                no = AskNo(co, doms, item, "GetVoucherTrueNO");
            }
            if (no.Length == 0)
            {
                no = SoDom.Attr(doms[0], "cSOCode");
            }
            if (no.Length > 0)
            {
                SoDom.SetAttr(doms[0], "cSOCode", no);
            }
        }

        static string AskNo(object co, object[] doms, WorkItem item, string method)
        {
            // DomFormat 等尾部参数是 ByRef 可选：不传，传 Missing 会类型不匹配。
            object[] args = new object[] { doms[0], "", "" };
            object ret;
            try
            {
                ret = ComUtil.CallRef(co, method, args, new int[] { 0, 1, 2 });
            }
            catch (Exception ex)
            {
                CoRows.Note(item, method + " " + ex.Message);
                if (!object.ReferenceEquals(args[0], doms[0]))
                {
                    ComUtil.Final(args[0]);
                }
                return "";
            }
            CoRows.Swap(doms, 0, args[0]);
            string no = Values.Text(args[1]).Trim();
            CoRows.Note(item, method + " " + Values.Text(ret) + " " + Values.Text(args[2]).Trim() + " " + no);
            if (!Values.Flag(ret) || no.Length == 0)
            {
                return "";
            }
            return no;
        }

        public static void Stamp(WorkContext ctx, object sys, object dom, string card)
        {
            string user = ctx.Session.OperatorName ?? "";
            if (user.Length == 0)
            {
                user = ctx.Item.Operator ?? "";
            }
            object[] args = new object[] { ctx.Conn, card, user, false, "" };
            object ret;
            // 制单人由桥写成登录操作员的姓名（调用方不能自带）；U8 Save 不填会报「制单人不能为空」。
            SoDom.SetAttr(dom, "cMaker", user);
            // 创建系统时间：所有销售单据的新建路径都经此处，取数据库服务器当前时间（SaStamp）。
            SaStamp.Created(ctx, dom);
            string vtid = "";
            try
            {
                ret = ComUtil.CallRef(sys, "getDefaltVTID", args, new int[] { 0, 1, 2, 3, 4 });
                vtid = Values.Text(ret).Trim();
                if (vtid.Length == 0)
                {
                    vtid = Values.Text(args[4]).Trim();
                }
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "getDefaltVTID " + ex.Message);
            }
            CoRows.ReleaseIfNew(ctx.Conn, args[0]);
            vtid = OrRedVtid(ctx.Item, dom, card, vtid);
            CoRows.Note(ctx.Item, "ivtid=" + vtid);
            if (vtid.Length > 0)
            {
                SoDom.SetAttr(dom, "iVTid", vtid);
            }
        }

        // 卡片 03（退货单）getDefaltVTID 没给模板、DOM 上也没有 iVTid 时用 SaleReturn.RedVtidFallback，所有卡片 03 的单据共用。
        static string OrRedVtid(WorkItem item, object dom, string card, string vtid)
        {
            if (vtid.Length > 0 || card != SaleReturn.RedCard || SoDom.Attr(dom, "iVTid").Length > 0)
            {
                return vtid;
            }
            CoRows.Note(item, "getDefaltVTID 没给卡片 03 模板，用缺省 " + SaleReturn.RedVtidFallback);
            return SaleReturn.RedVtidFallback;
        }

        public static string RunDelete(object conn, object co, object[] doms, int id, WorkItem item)
        {
            return RunDelete(conn, co, doms, id, item, "ID");
        }

        // 销售订单主键列是 ID。发货单必须传 DLID，否则表头核对会把正常单据判成标识不一致。
        public static string RunDelete(object conn, object co, object[] doms, int id, WorkItem item, string idColumn)
        {
            return RunDelete(conn, co, doms, id, item, SoDeleteOpt.Of(idColumn, false));
        }

        // markBody：删除前把每一行 editprop 标成 D。销售发票不标则结算数量不回滚；发货单标了也无妨。
        public static string RunDelete(object conn, object co, object[] doms, int id, WorkItem item, SoDeleteOpt opt)
        {
            string read = SaSession.ReadSa(co, doms, id, item);
            if (read.Length > 0)
            {
                return read;
            }
            string column = opt.IdColumn == null || opt.IdColumn.Length == 0 ? "ID" : opt.IdColumn;
            CoRows.RequireHead(doms[0], column, id);
            if (opt.MarkBody)
            {
                MarkBody(doms[1]);
            }
            return InTran(conn, co, doms, item, id, opt);
        }

        static void MarkBody(object body)
        {
            List<object> rows = DomRows.RowsOf(body);
            for (int i = 0; i < rows.Count; i++)
            {
                DomRows.Set(body, rows[i], "editprop", "D");
            }
        }

        public static void SaveModify(WorkContext ctx, object co, object[] doms, SalePins pins)
        {
            SaveModify(ctx, co, doms, pins, null);
        }

        // kept 不为 null 是变更（已审核订单，VoucherChange）：Save 状态 2，提交前再跑 kept（仍已审核）。
        public static void SaveModify(WorkContext ctx, object co, object[] doms, SalePins pins, StockCheck kept)
        {
            object conn = ctx.Conn;
            WorkItem item = ctx.Item;
            bool open = false;
            try
            {
                CoTrans.Begin(conn);
                open = true;
                item.TranBefore = CoTrans.Count(conn);
                object[] args = new object[] { doms[0], doms[1], kept != null ? (short)2 : (short)1, "" };
                object ret = ComUtil.CallRef(co, "Save", args, new int[] { 3 });
                item.TranAfter = CoTrans.Count(conn);
                string msg = ret == null ? "" : Convert.ToString(ret);
                CoRows.Note(item, "Save " + msg);
                if (msg.Length > 0)
                {
                    CoTrans.Rollback(conn);
                    open = false;
                    throw new BridgeException(409, "u8_rejected", msg);
                }
                SalePins.Settle(conn, item, pins, 0, "");
                if (kept != null)
                {
                    StockCall.AfterCheck(conn, item, kept, "销售订单变更");
                }
                string kindName = item != null && item.Type != null ? item.Type.Name : "";
                SaleParity.EnforceAfter(ctx, kindName, item == null ? 0 : item.Id, kindName, true);
                CoTrans.CommitSeen(conn);
                open = false;
            }
            catch (Exception)
            {
                CoRows.CatchTran(conn, item, open);
                throw;
            }
        }

        // 发货单取号只走 GetVoucherNO。号在参数槽里，返回值不一定是布尔。
        public static int SaveDispatch(WorkContext ctx, object co, object[] doms, out string savedCode)
        {
            return SaveDispatch(ctx, co, doms, null, out savedCode);
        }

        // 参照订单生单带核对字段（SalePins）。
        public static int SaveDispatch(WorkContext ctx, object co, object[] doms, SalePins pins, out string savedCode)
        {
            FreshSpec spec = Fresh("cDLCode", "DLID", "没有生成发货单号", false, "dispatch");
            spec.Pins = pins;
            return SaveFresh(ctx, co, doms, spec, out savedCode);
        }

        // 无来源新增：发货单与退货单同表同编号，按 kindName 登记（DocMark）。after 可为 null（见 FreshSpec.After）。
        public static int SaveFreeDispatch(WorkContext ctx, object co, object[] doms, string kindName, FreshCheck after,
            out string savedCode)
        {
            string empty = kindName == SaleReturn.KindName ? "没有生成退货单号" : "没有生成发货单号";
            FreshSpec spec = Fresh("cDLCode", "DLID", empty, false, kindName);
            spec.After = after;
            return SaveFresh(ctx, co, doms, spec, out savedCode);
        }

        // 销售发票同样 GetVoucherNO(head, no, err) → cSBVCode，Save 第三参 (short)0。表头必须带空的 sbvid。
        public static int SaveInvoice(WorkContext ctx, object co, object[] doms, out string savedCode)
        {
            return SaveInvoice(ctx, co, doms, null, out savedCode);
        }

        // 参照发货单的蓝字发票：保存后同一事务核对发票行并补写表体扩展自定义项（SalePins.ForInvoice）。
        public static int SaveInvoice(WorkContext ctx, object co, object[] doms, SalePins pins, out string savedCode)
        {
            FreshSpec spec = Fresh("cSBVCode", "sbvid", "没有生成发票号", true, "sale_invoice");
            spec.Pins = pins;
            if (pins != null)
            {
                spec.Before = pins.BeforeSave;
                spec.AfterId = pins.AfterSave;
            }
            return SaveFresh(ctx, co, doms, spec, out savedCode);
        }

        // 销售报价单（卡片 16）：GetVoucherNO → cCode，Save 第三参 (short)0；不给号时 Save 报对象变量未设置，所以没号就 409。
        public static int SaveQuote(WorkContext ctx, object co, object[] doms, out string savedCode)
        {
            FreshSpec spec = Fresh("cCode", "ID", "没有生成报价单号", false, SaleQuoteRead.KindName);
            return SaveFresh(ctx, co, doms, spec, out savedCode);
        }

        static FreshSpec Fresh(string codeAttr, string idAttr, string emptyMsg, bool pinSbvid, string kindName)
        {
            FreshSpec spec = new FreshSpec();
            spec.KindName = kindName;
            spec.CodeAttr = codeAttr;
            spec.IdAttr = idAttr;
            spec.EmptyMsg = emptyMsg;
            spec.PinSbvid = pinSbvid;
            return spec;
        }

        static int SaveFresh(WorkContext ctx, object co, object[] doms, FreshSpec spec, out string savedCode)
        {
            object conn = ctx.Conn;
            WorkItem item = ctx.Item;
            bool open = false;
            savedCode = "";
            try
            {
                CoTrans.Begin(conn);
                open = true;
                item.TranBefore = CoTrans.Count(conn);
                BeforeSave(conn, spec);
                Dictionary<int, decimal> foreignOuts = SaleOutLink.CaptureForeignFor(conn, spec.KindName, spec.Pins);
                int max = SavedVoucher.MaxBefore(conn, spec.KindName);
                string no = VoucherNo(co, doms, item, spec.CodeAttr);
                if (no.Length == 0)
                {
                    throw new BridgeException(409, "u8_rejected", spec.EmptyMsg);
                }
                SoDom.SetAttr(doms[0], spec.CodeAttr, no);
                savedCode = no;
                if (spec.PinSbvid)
                {
                    SoDom.SetAttr(doms[0], "sbvid", "");
                }
                object[] args = new object[] { doms[0], doms[1], (short)0, "" };
                object ret = ComUtil.CallRef(co, "Save", args, new int[] { 3 });
                item.TranAfter = CoTrans.Count(conn);
                string msg = ret == null ? "" : Convert.ToString(ret);
                CoRows.Note(item, "Save " + msg);
                if (msg.Length > 0)
                {
                    CoTrans.Rollback(conn);
                    open = false;
                    throw new BridgeException(409, "u8_rejected", msg);
                }
                // 新单只认 Save 给的主键，单号按主键读回（U8 号被占用时会换号，SavedVoucher）。
                SavedAsk ask = SavedVoucher.Ask(spec.KindName, args[3], doms[0], spec.IdAttr, max);
                int id = SavedVoucher.Settle(conn, item, ask);
                savedCode = ask.SavedCode;
                AfterSave(conn, item, spec, id, ask.SavedCode);
                SalePins.Settle(conn, item, spec.Pins, id, ask.SavedCode);
                if (spec.Pins != null)
                {
                    SaleOutLink.Settle(conn, item, spec.Pins.Outs, id);
                }
                SaleOutLink.CheckForeignAfter(conn, item, foreignOuts, ask.SavedCode);
                SaleParity.EnforceAfter(ctx, spec.KindName, id, "单据 " + ask.SavedCode, false);
                DocMark.Created(conn, spec.KindName, id, ask.SavedCode);
                CoTrans.CommitSeen(conn);
                open = false;
                return id;
            }
            catch (Exception)
            {
                CoRows.CatchTran(conn, item, open);
                throw;
            }
        }

        static void BeforeSave(object conn, FreshSpec spec)
        {
            if (spec.Before != null)
            {
                spec.Before(conn);
            }
        }

        // 提交前的保存核对（同 StockCall.AfterCheck：事务还在时抛出即回滚，U8 已自行提交时 504）。
        // no 是库里新单的单号（SavedVoucher 按 Save 给的主键读回），不是保存前 GetVoucherNO 给的建议号。
        static void AfterSave(object conn, WorkItem item, FreshSpec spec, int id, string no)
        {
            FreshCheck after = spec.After;
            if (after != null)
            {
                StockCall.AfterCheck(conn, item, delegate(object c) { after(c, no); }, "单据 " + no);
            }
            FreshIdCheck afterId = spec.AfterId;
            if (afterId != null)
            {
                StockCall.AfterCheck(conn, item, delegate(object c) { afterId(c, id, no); }, "单据 " + no);
            }
        }

        // 退货单保存（SaleReturnSave.cs）也用它取号。
        internal static string VoucherNo(object co, object[] doms, WorkItem item, string codeAttr)
        {
            object[] args = new object[] { doms[0], "", "" };
            object ret;
            try
            {
                ret = ComUtil.CallRef(co, "GetVoucherNO", args, new int[] { 0, 1, 2 });
            }
            catch (Exception ex)
            {
                CoRows.Note(item, "GetVoucherNO " + ex.Message);
                if (!object.ReferenceEquals(args[0], doms[0]))
                {
                    ComUtil.Final(args[0]);
                }
                string text = ex.Message == null ? "" : ex.Message.Trim();
                if (text.Length == 0)
                {
                    return "";
                }
                throw new BridgeException(409, "u8_rejected", text);
            }
            CoRows.Swap(doms, 0, args[0]);
            string no = Values.Text(args[1]).Trim();
            string err = Values.Text(args[2]).Trim();
            CoRows.Note(item, "GetVoucherNO " + Values.Text(ret) + " " + err + " " + no);
            if (no.Length > 0)
            {
                return no;
            }
            string onDom = SoDom.Attr(doms[0], codeAttr);
            if (onDom.Length > 0)
            {
                return onDom;
            }
            if (err.Length > 0)
            {
                throw new BridgeException(409, "u8_rejected", err);
            }
            return "";
        }

        // opt.ExtraKind 非空时删除后同一事务删扩展表行（SaleExtraDrop）；opt.Before / After 在事务内加锁并核对回写。
        static string InTran(object conn, object co, object[] doms, WorkItem item, int id, SoDeleteOpt opt)
        {
            bool open = false;
            try
            {
                CoTrans.Begin(conn);
                open = true;
                item.TranBefore = CoTrans.Count(conn);
                RunBefore(conn, opt);
                SaleExtraDrop drop = string.IsNullOrEmpty(opt.ExtraKind) ? null : SaleExtraDrop.Capture(conn, opt.ExtraKind, id);
                object[] args = new object[] { doms[0], doms[1] };
                object ret = ComUtil.CallRef(co, "Delete", args, new int[] { 0, 1 });
                CoRows.Swap(doms, 0, args[0]);
                CoRows.Swap(doms, 1, args[1]);
                item.TranAfter = CoTrans.Count(conn);
                string msg = ret == null ? "" : Convert.ToString(ret);
                CoRows.Note(item, "Delete " + (msg.Length == 0 ? "ok" : msg));
                if (msg.Length > 0)
                {
                    return Fail(conn, item, ref open, msg);
                }
                RunAfter(conn, item, id, opt);
                DropExtra(conn, item, drop);
                CoTrans.CommitSeen(conn);
                open = false;
                return "";
            }
            catch (Exception)
            {
                CoRows.CatchTran(conn, item, open);
                throw;
            }
        }

        static void RunBefore(object conn, SoDeleteOpt opt)
        {
            if (opt != null && opt.Before != null)
            {
                opt.Before(conn);
            }
        }

        static void RunAfter(object conn, WorkItem item, int id, SoDeleteOpt opt)
        {
            if (opt != null && opt.After != null)
            {
                StockCall.AfterCheck(conn, item, opt.After, "删除单据 " + id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        // U8 已自行结束事务（@@TRANCOUNT 为 0）时不再写，记一笔，扩展表行留给人工处理。
        static void DropExtra(object conn, WorkItem item, SaleExtraDrop drop)
        {
            if (drop == null)
            {
                return;
            }
            if (CoTrans.Count(conn) == "0")
            {
                CoRows.Note(item, "扩展自定义项：U8 已自行提交，未删扩展表行");
                return;
            }
            drop.Run(conn);
        }

        static string Fail(object conn, WorkItem item, ref bool open, string msg)
        {
            item.TranAfter = CoTrans.Count(conn);
            CoTrans.Rollback(conn);
            open = false;
            return msg;
        }

        sealed class FreshSpec
        {
            internal string CodeAttr;
            internal string IdAttr;
            internal string EmptyMsg;
            internal bool PinSbvid;
            internal string KindName;
            internal SalePins Pins;
            // 可选：Save 之前在事务内加锁 / 复核余量。
            internal StockCheck Before;
            // 可选：Save 成功后、提交前在同一事务里核对保存结果（按库里新单的单号或主键）；不符时抛出，事务回滚。
            internal FreshCheck After;
            internal FreshIdCheck AfterId;
        }
    }

    // SoSave 提交前的保存核对：conn 是保存所在的连接（事务未提交），code 是库里新单的单号（SavedVoucher 按主键读回）。
    internal delegate void FreshCheck(object conn, string code);
    internal delegate void FreshIdCheck(object conn, int id, string code);

    internal sealed class SoDeleteOpt
    {
        internal string IdColumn;
        internal bool MarkBody;
        // 非空时删除后同一事务里删该类型的扩展自定义项行（SaleExtraDrop，类型名同 SaleExtraRead.Tables）。
        internal string ExtraKind = "";
        internal StockCheck Before;
        internal StockCheck After;

        internal static SoDeleteOpt Of(string idColumn, bool markBody)
        {
            SoDeleteOpt opt = new SoDeleteOpt();
            opt.IdColumn = idColumn;
            opt.MarkBody = markBody;
            return opt;
        }
    }
}
