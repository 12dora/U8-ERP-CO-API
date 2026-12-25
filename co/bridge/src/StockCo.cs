using System;
using System.Collections.Generic;

namespace U8Co
{
    // USERPCO.VoucherCO。审核列用单据类型上的审核人/审核日期；调拨是 cVerifyPerson / dVerifyDate。
    internal static partial class StockCo
    {
        public static ApiResult Load(WorkContext ctx, VoucherKind kind, int id)
        {
            return LoadColumns.Consistent(ctx, kind, id, LoadOnce);
        }

        static ApiResult LoadOnce(WorkContext ctx, VoucherKind kind, int id)
        {
            RequireSt(kind);
            if (ReadHead(ctx.Conn, kind, id, false, false) == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            StockLoaded loaded = new StockLoaded();
            try
            {
                StockDomLoad.Read(ctx.Conn, kind, id, loaded);
                List<Dictionary<string, object>> heads = Rows.FromDom(loaded.Head, 1);
                if (heads.Count == 0)
                {
                    throw new BridgeException(404, "not_found", "单据不存在");
                }
                List<Dictionary<string, object>> lines = Rows.FromDom(loaded.Body, 501);
                // 有货位记录的行并入 positions（StockPosRead）。
                StockPosRead.Attach(lines, Rows.FromDom(loaded.Pos, int.MaxValue), kind.LineIdColumn);
                ApiResult result = StockMsg.Loaded(kind, id, heads[0], lines);
                // 销售出库单：并入扩展自定义项（rdrecord32_extradefine 表头 chdefine*、rdrecords32_extradefine 表体 cbdefine*）。
                result = SaleExtraRead.Find(kind) == null ? result : SaleExtraRead.MergeLoad(ctx.Conn, kind, id, result);
                // 七类入出库、调拨单：每行并入序列号 serials（StockSnRead）。
                return StockSnRead.MergeLoad(ctx.Conn, kind, id, LoadColumns.Merge(ctx.Conn, kind, id, result));
            }
            finally
            {
                ComUtil.Final(loaded.Pos);
                ComUtil.Final(loaded.Body);
                ComUtil.Final(loaded.Head);
            }
        }

        // 审核、弃审前的表头：操作名、单据存在、状态与审批流都在调 U8 之前核对。
        static Dictionary<string, object> VerifyHead(object conn, VoucherKind kind, int id, string action)
        {
            if (action != "verify" && action != "unverify")
            {
                throw new BridgeException(400, "bad_request", "action 只能是 verify 或 unverify");
            }
            Dictionary<string, object> before = ReadHead(conn, kind, id, false, action == "unverify");
            if (before == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            RefuseBefore(before, action, kind);
            Gate(conn, kind, before);
            return before;
        }

        public static ApiResult Verify(WorkContext ctx, VoucherKind kind, int id, string action)
        {
            RequireSt(kind);
            bool undo = action == "unverify";
            Dictionary<string, object> before = VerifyHead(ctx.Conn, kind, id, action);
            string ufts = StockCall.Ufts(ctx.Conn, kind, id);
            object co = null;
            object msg = null;
            object dict = null;
            object made = null;
            object wheres = null;
            try
            {
                co = StockCall.OpenCo(ctx);
                msg = Rows.NewDom();
                int[] refs;
                List<Dictionary<string, object>> generated = null;
                if (kind.StType == "12" && !undo)
                {
                    object[] args = StockCall.TransferVerifyArgs(kind, id, ctx.Conn, ufts, msg, out refs);
                    dict = args[11];
                    wheres = args[9];
                    StockCall.RunCo(ctx, co, "Verify", args, refs, ufts);
                    made = args[11];
                    wheres = args[9];
                    generated = ReadGenerated(ctx, made == null ? dict : made);
                }
                else
                {
                    string method = action == "verify" ? "Verify" : "UnVerify";
                    object[] args = StockCall.VerifyArgs(kind, id, ctx.Conn, ufts, msg, out refs);
                    // 期初结存审核：提交前把 dVeriDate 改成单据日期（StockOpening.WithCheck，其余类型原样）。
                    StockAt at = StockOpening.WithCheck(StockCall.AtFor(method, args, refs, ufts), kind, id, undo);
                    StockPosGuard.HoldMade(at, kind, StockMsg.Col(before, kind.CodeColumn));
                    StockCall.RunAt(ctx, co, at);
                }
                Dictionary<string, object> after = Reread(ctx, kind, id);
                RefuseAfter(after, action, ctx.Session.OperatorName, kind);
                return StockMsg.Verified(ctx.Item, kind, id, action, after, generated);
            }
            finally
            {
                ReleaseSlot(wheres, ctx.Conn);
                if (made != null && !object.ReferenceEquals(made, dict))
                {
                    ComUtil.Final(made);
                }
                ComUtil.Final(dict);
                ComUtil.Final(msg);
                ComUtil.Final(co);
            }
        }

        public static ApiResult Create(WorkContext ctx, VoucherKind kind,
            Dictionary<string, object> head, object[] lines)
        {
            RequireSt(kind);
            if (kind.StType != "12" && (!kind.Creatable || !Insertable(kind)))
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持新增");
            }
            object co = null;
            object domH = null;
            object domB = null;
            object pos = null;
            object msg = null;
            try
            {
                string maker = ctx.Session.OperatorName == null ? "" : ctx.Session.OperatorName.Trim();
                string billDate = ctx.Item == null || ctx.Item.Date == null ? "" : ctx.Item.Date.Trim();
                domH = StockDom.BuildHead(ctx, kind, head, maker, billDate);
                domB = StockDom.BuildBody(ctx.Conn, kind, lines);
                StockLotDates.Body(ctx.Conn, kind, false, domH, domB);
                StockBins.CheckNew(ctx.Conn, kind, domH, domB);
                StockProject.Stamp(ctx, domB, lines);
                pos = Rows.NewDom();
                msg = Rows.NewDom();
                co = StockCall.OpenCo(ctx);
                string code = StockCall.NewCode(ctx, co, kind, HeadSeeds(domH), domB);
                string codeAttr = kind.StType == "12" ? "cTVCode" : "cCode";
                StockDom.SetHeadValue(domH, codeAttr, code);
                int[] refs;
                object[] args = StockCall.InsertArgs(kind, StockCall.Forms(domH, domB, pos, ctx.Conn, msg), out refs);
                return InsertNew(ctx, co, kind,
                    StockCall.NewLines(ctx, co, kind, StockCall.AtFor("Insert", args, refs, null)), domH);
            }
            finally
            {
                ComUtil.Final(msg);
                ComUtil.Final(pos);
                ComUtil.Final(domB);
                ComUtil.Final(domH);
                ComUtil.Final(co);
            }
        }

        public static ApiResult Delete(WorkContext ctx, VoucherKind kind, int id)
        {
            RequireSt(kind);
            if (!CanDelete(kind))
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持删除");
            }
            // 采购入库单要带出记账人，删除前拒绝已记账（RefuseBuy）。
            // 其他入库、其他出库单要带出业务类型，判断是否由来源单据生成（RefuseOwn）。
            Dictionary<string, object> before = ReadHead(ctx.Conn, kind, id, true,
                kind.StType == "01" || kind.StType == "08" || kind.StType == "09");
            if (before == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            if (StockMsg.Col(before, kind.VerifierColumn).Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已审核");
            }
            RefuseDelete(ctx.Conn, kind, id, before);
            string ufts = StockCall.Ufts(ctx.Conn, kind, id);
            object co = null;
            object msg = null;
            try
            {
                co = StockCall.OpenCo(ctx);
                msg = Rows.NewDom();
                int[] refs;
                object[] args = StockCall.VerifyArgs(kind, id, ctx.Conn, ufts, msg, out refs);
                StockAt at = StockCall.AtFor("Delete", args, refs, ufts);
                GuardUndo(ctx, at, kind, before, id);
                // 有货位记录时事务里先 ClearPosition 再以 bList=true 删除（u8-notes §8）。
                StockPosGuard.RunDelete(ctx, co, at, kind, id);
                if (Reread(ctx, kind, id) != null)
                {
                    throw CommitReadback.Mismatch("单据仍在");
                }
                return StockMsg.Gone(kind, id);
            }
            finally
            {
                ComUtil.Final(msg);
                ComUtil.Final(co);
            }
        }

        internal static void Gate(object conn, VoucherKind kind, Dictionary<string, object> head)
        {
            // 期初结存单（34）没有审批流，AuditBizObjects 里也没有 rdrecord34（已在测试账套核对），只看单据上的标志。
            bool flagged = Values.Flag(StockMsg.Col(head, "iswfcontrolled"));
            if (!StockOpening.Handles(kind))
            {
                WorkflowGate.Require(conn, kind.HeadTable, flagged);
            }
            else if (flagged)
            {
                throw WorkflowGate.Enabled();
            }
        }

        static void RefuseBefore(Dictionary<string, object> head, string action, VoucherKind kind)
        {
            bool verified = StockMsg.Col(head, kind.VerifierColumn).Length > 0;
            if (action == "verify" && verified)
            {
                throw new BridgeException(409, "state_mismatch", "单据已审核");
            }
            if (action != "unverify")
            {
                return;
            }
            if (!verified)
            {
                throw new BridgeException(409, "state_mismatch", "单据未审核");
            }
            if (StockMsg.Col(head, "cbaccounter").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已记账，不能弃审");
            }
            // 由来源单据生成的 08/09（StockMisc.MadeBy）可以单独弃审（同 U8 客户端），弃审后来源单据才能弃审。
        }

        // 提交后在新连接上回读（StockCo、StockMiscCo、PositionAdjustCo 的审核 / 弃审）：不符是 504（CommitReadback）。
        static void RefuseAfter(Dictionary<string, object> head, string action, string operatorName, VoucherKind kind)
        {
            if (head == null)
            {
                throw CommitReadback.Mismatch("读不到单据");
            }
            string verifier = StockMsg.Col(head, kind.VerifierColumn);
            string date = StockMsg.Col(head, kind.VerifyDateColumn);
            if (action != "verify")
            {
                if (verifier.Length > 0 || date.Length > 0)
                {
                    throw CommitReadback.Mismatch("弃审后审核人仍在");
                }
                return;
            }
            if (verifier.Length == 0 || date.Length == 0)
            {
                throw CommitReadback.Mismatch("审核后审核人或审核日期为空");
            }
            string name = operatorName == null ? "" : operatorName.Trim();
            if (!string.Equals(verifier, name, StringComparison.Ordinal))
            {
                throw CommitReadback.Mismatch("审核人与登录操作员姓名不一致");
            }
        }

        // 走 StockDom 建 DOM 的新增：其他入出库、无来源采购入库，加无来源销售出库（StockSaleOut 先做预检）。
        static bool Insertable(VoucherKind kind)
        {
            string st = kind.StType;
            return st == "08" || st == "09" || st == "32" || StockDom.PurType(kind);
        }

        // 新增的统一执行：提交前认定新单（SavedVoucher.Track），提交后按认定的主键在新连接上回读。
        static ApiResult InsertNew(WorkContext ctx, object co, VoucherKind kind, StockAt at, object domH)
        {
            SavedAsk saved = SavedVoucher.Track(at, ctx.Item, kind, domH);
            StockCall.RunAt(ctx, co, at);
            Dictionary<string, object> after;
            try
            {
                after = Reread(ctx, kind, saved.Id);
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 单据已经提交；回读失败时结果未知，不能报成普通错误让调用方重试。
                CoRows.Note(ctx.Item, "Inserted " + ex.Message);
                throw new BridgeException(504, "outcome_unknown", Unknown(saved));
            }
            if (after == null)
            {
                throw new BridgeException(504, "outcome_unknown", Unknown(saved));
            }
            return StockMsg.Created(kind, saved.Id, after);
        }

        // 编号种子取模板落定后的表头，含 cBusType、cSource、cVouchType。
        static Dictionary<string, object> HeadSeeds(object dom)
        {
            List<Dictionary<string, object>> rows = Rows.FromDom(dom, 1);
            if (rows == null || rows.Count == 0)
            {
                throw new BridgeException(500, "internal", "表头模板没有行");
            }
            return rows[0];
        }

        static string Unknown(SavedAsk saved)
        {
            return "已保存但提交后未能读回单据，单号 " + saved.SavedCode + "，标识 "
                + saved.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        internal static Dictionary<string, object> ReadHead(object conn, VoucherKind kind, int id, bool source, bool booked)
        {
            return Rows.One(conn, HeadSql(kind, source, booked), new object[] { id });
        }

        static Dictionary<string, object> Reread(WorkContext ctx, VoucherKind kind, int id)
        {
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                return Rows.One(conn, HeadSql(kind, false, false), new object[] { id });
            }
            finally
            {
                AdoXml.Close(conn);
            }
        }

        static string HeadSql(VoucherKind kind, bool source, bool booked)
        {
            string sql = "select " + kind.CodeColumn + ", " + kind.VerifierColumn + ", "
                + kind.VerifyDateColumn + ", iswfcontrolled";
            if (source || booked)
            {
                sql = sql + ", cSource";
            }
            if (booked && kind.StType == "12")
            {
                sql = sql + ", cAccounter as cbaccounter";
            }
            else if (booked)
            {
                sql = sql + ", cBusType, " + BookedSql(kind);
            }
            return sql + " from " + kind.HeadTable + " where " + kind.IdColumn + "=?";
        }

        static bool CanDelete(VoucherKind kind)
        {
            if (kind == null)
            {
                return false;
            }
            string st = kind.StType;
            if (st == "01" || st == "12" || st == "32")
            {
                return true;
            }
            return kind.Deletable && Own(st);
        }

        // 只能删改来源为库存的类型：其他入库、其他出库、期初结存（34，只删不改，StockOpening）。
        static bool Own(string st)
        {
            return st == "08" || st == "09" || st == StockOpening.StType;
        }

        // 修改生单来的单据（StockEditSrc）也走这道闸门。
        internal static void RefuseDelete(object conn, VoucherKind kind, int id, Dictionary<string, object> before)
        {
            RefuseDelete(conn, kind, id, before, false);
        }

        internal static void RefuseDelete(object conn, VoucherKind kind, int id, Dictionary<string, object> before, bool headCustomOnly)
        {
            string st = kind.StType;
            if (Own(st))
            {
                RefuseOwn(kind, before);
                return;
            }
            if (st == "12")
            {
                return;
            }
            if (st == "01")
            {
                RefuseBuy(conn, kind, id, before);
                return;
            }
            RefuseShip(conn, kind, id, before, headCustomOnly);
        }

        internal static void RefuseOwn(VoucherKind kind, Dictionary<string, object> before)
        {
            string maker = StockMisc.MadeBy(kind, before);
            if (maker.Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", maker + "生成的单据不能直接删除，请弃审来源单据");
            }
            string source = StockMsg.Col(before, "cSource");
            if (source.Length > 0 && source != "库存")
            {
                throw new BridgeException(409, "state_mismatch", "只能删除来源为库存的单据");
            }
        }

        static void RefuseBuy(object conn, VoucherKind kind, int id, Dictionary<string, object> before)
        {
            // 来源采购到货单的（参照到货单生成的蓝字、参照采购退货单生成的红字）删除时核对来源累计数退回（StockEditSrc.GuardUndo）。
            ExpectSource(before, "只能删除来源为采购订单、来料检验单、来料不良品处理单、采购到货单或库存的单据",
                "采购订单", "来料检验单", RejSrc.Incoming.Title, "采购到货单", "库存");
            StockPurIn.RefuseDeleteState(conn, id, before);
            if (Down(conn, InvoiceSql(kind), id) || Down(conn, SettleSql(kind), id))
            {
                throw new BridgeException(409, "state_mismatch", "单据已有下游单据");
            }
        }

        static void ExpectSource(Dictionary<string, object> before, string message, params string[] ok)
        {
            string source = StockMsg.Col(before, "cSource");
            for (int i = 0; i < ok.Length; i++)
            {
                if (source == ok[i])
                {
                    return;
                }
            }
            throw new BridgeException(409, "state_mismatch", message);
        }

        static List<Dictionary<string, object>> ReadGenerated(WorkContext ctx, object dict)
        {
            try
            {
                return StockCall.Generated(ctx, dict);
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "generated " + ex.Message);
                throw new BridgeException(504, "outcome_unknown", "审核已完成，但未能读取生成的单据，请核对");
            }
        }

        static void ReleaseSlot(object slot, object conn)
        {
            if (slot == null || object.ReferenceEquals(slot, conn))
            {
                return;
            }
            ComUtil.Final(slot);
        }

        // 记账人在表体。任一行非空，就在预检结果里带出 cbaccounter。
        static string BookedSql(VoucherKind kind)
        {
            return "(select top 1 b.cbaccounter from " + kind.BodyTable + " b where b."
                + kind.BodyFk + "=" + kind.HeadTable + "." + kind.IdColumn
                + " and nullif(ltrim(rtrim(b.cbaccounter)), N'') is not null) as cbaccounter";
        }

        static void RequireSt(VoucherKind kind)
        {
            if (kind == null || StockDom.HeadView(kind) == null)
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持");
            }
        }
    }
}
