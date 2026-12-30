using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 生单来的销售单据修改：发货单、退货单（红字发货单，同一 Save 状态 1 的做法）、销售发票（蓝字与参照退货单红字）。
    // 修改只改未审核 / 未复核、没有下游的单据（闸门 SaleEditMoreGate.cs；已审核发货单走变更 Change，闸门 SaleChangeGate.cs）；
    // 可以删行但至少留一行原有明细；发货单 / 退货单 / 销售发票均支持参照本单来源单据新增行（op=add，SaleEditMoreAdd*.cs）；
    // 数量可增可减（退货单、红字发票与混开发票退货行请求写正数、桥写负数；发货单超订单受 SA.bOverOrder 控制）；
    // 价格 / 税率 / 折扣单驱动键经 SaleCalc 统一重算；来源关联、bneedbill、iCorID 不能改。
    // CoTrans 里先 UPDLOCK 读来源累计数（含订单金额、出库行 fSettleQty）作基准，Save 状态 1 / 2，提交前核对回写（SaleEditMoreBack.cs）。
    internal static partial class SaleEditMore
    {
        const string DispHead = "cmemo,ddate,cdepcode,cpersoncode,cshipaddress,cgatheringplan,itaxrate";
        const string DispLine = "iquantity,cwhcode,cbatch,cunitid,cmemo," + PriceCsv;
        const string RetHead = "cmemo,ddate,cdepcode,cpersoncode,cgatheringplan,itaxrate";
        const string RetLine = "iquantity,cwhcode,cmemo," + PriceCsv;
        const string InvHead = "cmemo,ddate,itaxrate";
        const string InvLine = "iquantity,cmemo," + PriceCsv;
        const string DispLinesSql = "select iDLsID as id, isnull(iSOsID,0) as so, isnull(iCorID,0) as orig, cInvCode as inv, "
            + "isnull(cUnitID,'') as unit, isnull(irtnappid,0) as app, isnull(iRowNo,0) as rowno, convert(varchar(40), isnull(iSettleQuantity,0)) as settled, "
            + "convert(varchar(40), isnull(iQuantity,0)) as q, convert(varchar(40), isnull(iSum,0)) as s from DispatchLists where DLID=?";
        const string InvLinesSql = "select AutoID as id, isnull(iDLsID,0) as dl, isnull(iSOsID,0) as so, cInvCode as inv, "
            + "isnull(isaleoutid,0) as outid, isnull(iSBVID,0) as blue, convert(varchar(40), isnull(iQuantity,0)) as q, "
            + "convert(varchar(40), isnull(iSum,0)) as s from SaleBillVouchs where SBVID=?";

        internal static ApiResult Update(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> head, object[] lines)
        {
            return Run(ctx, kind, id, head, lines, null);
        }

        // 已审核发货单变更（VoucherChange）：同一管线；闸门要求已审核、数量可增加、Save 状态 2、表头写变更人。
        internal static ApiResult Change(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> head, object[] lines,
            ChangeAsk ask)
        {
            if (kind == null || kind.Name != "dispatch" || ask == null)
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持变更");
            }
            return Run(ctx, kind, id, head, lines, ask);
        }

        static ApiResult Run(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> head, object[] lines,
            ChangeAsk change)
        {
            SaleEditPlan plan = Prepare(ctx, kind, id, head ?? new Dictionary<string, object>(), lines ?? new object[0],
                change);
            if (plan.NoOp)
            {
                // 只给了与现在相同的单号或无实际改动：不调用 U8，直接回读。
                return AfterSave(ctx, kind, id, plan.Code);
            }
            // 预演：登记上游单据（来源的累计数量随改数量回写）。
            DocMark.Upstream(ctx.Conn, kind, id);
            object sys = null;
            object co = null;
            object[] doms = new object[2];
            try
            {
                SaSession.OpenSa(ctx.Conn, ctx.Session.Login, plan.Vt, out sys, out co);
                doms[0] = Rows.NewDom();
                doms[1] = Rows.NewDom();
                string err = SaSession.ReadSa(co, doms, id, ctx.Item);
                if (err.Length > 0)
                {
                    throw new BridgeException(409, "u8_rejected", err);
                }
                CoRows.RequireHead(doms[0], kind.IdColumn, id);
                Apply(ctx, co, doms, plan);
                SaveEdit(ctx, co, doms, plan);
            }
            finally
            {
                SaSession.Release(sys, co, doms);
            }
            return AfterSave(ctx, kind, id, CodeKeep.Active(plan.Keep) ? plan.Keep.Code : plan.Code);
        }

        // lowerField 小写。表头另收 cdefine1–16，表体另收 cdefine22–37，发货单表体还收 cfree1–10（存货要启用该自由项）；
        // 发货单表头另收扩展自定义项 chdefine1–99（DispatchList_extradefine，列须在账套里存在，SalePins 写入并回读）。
        internal static bool MetaAllowed(VoucherKind kind, bool head, string lowerField)
        {
            string low = lowerField == null ? "" : lowerField.ToLowerInvariant();
            string listed = ListOf(kind, head);
            if (listed.Length == 0 || low.Length == 0)
            {
                return false;
            }
            if (("," + listed + ",").IndexOf("," + low + ",", StringComparison.Ordinal) >= 0)
            {
                return true;
            }
            if (head)
            {
                // 改单号：发货单 cdlcode、销售发票 csbvcode（CodeKeep，Prepare 先拆出；变更不收）。
                return ArapReq.Span(low, "cdefine", 1, 16) || HeadExtra(kind, low) || CodeKeep.Is(kind, low);
            }
            if (kind.Name == "dispatch" && ArapReq.Span(low, "cfree", 1, 10))
            {
                return true;
            }
            return ArapReq.Span(low, "cdefine", 22, 37);
        }

        static string ListOf(VoucherKind kind, bool head)
        {
            switch (kind == null ? "" : kind.Name)
            {
                case "dispatch":
                    return head ? DispHead : DispLine;
                case "sale_return":
                    return head ? RetHead : RetLine;
                case "sale_invoice":
                    return head ? InvHead : InvLine;
            }
            return "";
        }

        static SaleEditPlan Prepare(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> head, object[] lines,
            ChangeAsk change)
        {
            object conn = ctx.Conn;
            if (head.Count == 0 && lines.Length == 0)
            {
                throw new BridgeException(400, "bad_request", "没有要修改的内容");
            }
            if (lines.Length > LineCap.MaxLines)
            {
                throw BridgeException.BadField("lines", LineCap.LinesMaxMsg());
            }
            SaleEditPlan plan = new SaleEditPlan();
            plan.Kind = kind;
            plan.Id = id;
            plan.Change = change;
            plan.Keep = TakeCode(plan, head, out head);
            CodeKeep.Peek(conn, plan.Keep);
            if (CodeKeep.NoOp(plan.Keep, head.Count > 0 || lines.Length > 0))
            {
                plan.Code = plan.Keep.Old;
                plan.NoOp = true;
                return plan;
            }
            Dictionary<string, object> clean = Clean(kind, true, head);
            Dictionary<string, object> extra = SplitExtra(kind, clean, change);
            plan.Head = Texts(clean);
            Dictionary<string, object> snap = Gate(conn, plan);
            // 改日期：原日期、新日期所在月份的销售管理都须未结账（SalePeriodGate，U8 不查）。
            SalePeriodGate.RefuseMove(conn, ctx.Item.Acc, DocMonthDates.ById(conn, kind.Name, id), SalePeriodGate.HeadDate(plan.Head), "head.ddate");
            plan.Code = CoRows.Col(snap, "code");
            plan.Pins = PinsOf(conn, plan, extra, lines.Length);
            plan.Rows = ReadRows(conn, plan);
            plan.OverOrderControlled = !plan.Invoice && !plan.Red && OverOrderControlled(conn);
            if (plan.Invoice)
            {
                TakeSources(conn, plan);
                CheckBlueDate(conn, plan);
            }
            CodeKeep.Gate(conn, plan.Keep);
            ReadOps(plan, lines);
            ValidatePlan(conn, plan, lines, change);
            plan.NoOp = !HasEffectiveChange(plan);
            return plan;
        }

        static void ValidatePlan(object conn, SaleEditPlan plan, object[] lines, ChangeAsk change)
        {
            CheckTaxRateCascade(conn, plan);
            CheckPrices(plan);
            CheckInvoicedDispatch(conn, plan);
            if (change != null)
            {
                VoucherChangeGate.RefuseClosedLines(conn, plan.Kind, plan.Id, lines);
            }
            CheckAdds(conn, plan);
            if (plan.Kind.Name == "dispatch")
            {
                plan.Pins = SalePins.WithDispatchLines(conn, plan.Id, plan.Pins, plan.Rows);
            }
            CheckRoom(conn, plan);
            if (plan.Kind.Name == "dispatch")
            {
                CheckFree(conn, plan);
            }
        }

        // 修改时收的表头扩展自定义项：按 SalePins 的编号族认（发货单 DispatchList_extradefine、销售出库单 rdrecord32_extradefine）。
        static bool HeadExtra(VoucherKind kind, string low)
        {
            return kind != null && SalePins.HeadEditExtra(kind.Name, low);
        }

        // 表头扩展自定义项从 clean 里拿出来：不进 DOM，Save 之后由 SalePins 在同一事务里写（发货单修改与变更均支持）。
        // 来源发货单的销售出库单修改也用它（StockEditSrc），键名不分大小写，extra 的键是小写。
        internal static Dictionary<string, object> SplitExtra(VoucherKind kind, Dictionary<string, object> clean, ChangeAsk change)
        {
            Dictionary<string, object> extra = new Dictionary<string, object>();
            foreach (string key in new List<string>(clean.Keys))
            {
                if (!HeadExtra(kind, key))
                {
                    continue;
                }
                TakeExtra(extra, key, clean[key]);
                clean.Remove(key);
            }
            return extra;
        }

        // 按小写键收进 extra：不分大小写重复的键（含空值的）400「字段重复」；布尔值 400（同 API co_edit_pins 和普通表头字段）。
        static void TakeExtra(Dictionary<string, object> extra, string key, object value)
        {
            string low = key.ToLowerInvariant();
            string path = FieldPath.Join(FieldPath.Side(true), low);
            if (extra.ContainsKey(low))
            {
                throw BridgeException.BadField(path, "字段重复 " + key);
            }
            if (value is bool)
            {
                throw BridgeException.BadField(path, "字段 " + key + " 只能是字符串或数字");
            }
            extra[low] = value;
        }

        // 扩展自定义项的列与值按账套列目录校验（SalePins.ForHeadEdit）。空串、null 同生单：等于没给，不写也不清空；
        // 请求里除此之外没有别的修改时 400「没有要修改的内容」。
        internal static SalePins PinsOf(object conn, SaleEditPlan plan, Dictionary<string, object> extra, int lines)
        {
            bool other = plan.Head.Count > 0 || CodeKeep.Active(plan.Keep) || lines > 0;
            return SalePins.ForHeadEdit(conn, plan.Kind.Name, plan.Id, extra, other);
        }

        // 改单号（CodeKeep：发货单 cdlcode、销售发票 csbvcode）从表头拆出；变更（已审核发货单）不收，400 同其他不能改的字段。
        static CodeKeepAsk TakeCode(SaleEditPlan plan, Dictionary<string, object> head, out Dictionary<string, object> rest)
        {
            CodeKeepAsk keep = CodeKeep.Take(plan.Kind, plan.Id, head, out rest);
            if (keep != null && plan.Change != null)
            {
                throw BridgeException.BadField(FieldPath.Join(FieldPath.Side(true), keep.Spec[1]), "不能修改字段 " + keep.Spec[1])
                    .WithHint(FieldPath.WritableHint);
            }
            return keep;
        }

        static Dictionary<string, object> Gate(object conn, SaleEditPlan plan)
        {
            if (plan.Kind.Name == "sale_invoice")
            {
                Dictionary<string, object> snap = SaleEdit.GateEditInvoice(conn, plan.Kind, plan.Id);
                plan.RedInvoice = CoRows.FlagOf(snap, "red");
                plan.Vt = SaleEdit.InvoiceEditVtOf(snap);
                plan.Flush = plan.RedInvoice && CoRows.AsId(snap["red_kind"]) == SaleGen.RedFromBlue;
                plan.BlueId = plan.Flush ? SaleGen.BlueIdOf(conn, plan.Id) : 0;
                return snap;
            }
            plan.Vt = SaSession.SaVt(plan.Kind);
            if (plan.Change != null)
            {
                return SaleEdit.GateChangeDispatch(conn, plan.Kind, plan.Id);
            }
            return SaleEdit.GateEditDispatch(conn, plan.Kind, plan.Id);
        }

        static List<SaleEditRow> ReadRows(object conn, SaleEditPlan plan)
        {
            bool inv = plan.Invoice;
            List<Dictionary<string, object>> found = LineCap.QueryLines(conn, inv ? InvLinesSql : DispLinesSql, new object[] { plan.Id });
            List<SaleEditRow> rows = new List<SaleEditRow>();
            for (int i = 0; i < found.Count; i++)
            {
                SaleEditRow row = new SaleEditRow();
                row.LineId = CoRows.AsId(CoRows.Col(found[i], "id"));
                row.Src = CoRows.AsId(CoRows.Col(found[i], inv ? "dl" : (plan.Red ? "orig" : "so")));
                row.SoLine = CoRows.AsId(CoRows.Col(found[i], "so"));
                row.Inv = CoRows.Col(found[i], "inv");
                row.Unit = CoRows.Col(found[i], "unit");
                row.App = inv ? 0 : CoRows.AsId(CoRows.Col(found[i], "app"));
                row.RowNo = inv ? (i + 1) : CoRows.AsId(CoRows.Col(found[i], "rowno"));
                row.Settled = inv ? 0m : PuInv.Num(CoRows.Col(found[i], "settled"));
                row.BlueLine = inv ? CoRows.AsId(CoRows.Col(found[i], "blue")) : 0;
                row.OutId = inv ? CoRows.AsId(CoRows.Col(found[i], "outid")) : 0;
                row.Old = PuInv.Num(CoRows.Col(found[i], "q"));
                row.New = row.Old;
                row.OldSum = PuInv.Num(CoRows.Col(found[i], "s"));
                rows.Add(row);
            }
            return rows;
        }

        static void ReadOps(SaleEditPlan plan, object[] lines)
        {
            Dictionary<int, SaleEditRow> byId = IndexRows(plan);
            HashSet<int> seen = new HashSet<int>();
            List<SaleEditRow> adds = new List<SaleEditRow>();
            int deletes = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                Dictionary<string, object> map = lines[i] as Dictionary<string, object>;
                if (map == null)
                {
                    throw BridgeException.BadField(FieldPath.Item("lines", i), "表体行必须是对象");
                }
                try
                {
                    string op = Values.Text(Raw(map, "op")).Trim().ToLowerInvariant();
                    if (op == "add")
                    {
                        adds.Add(ReadAdd(plan, map, adds, i));
                        continue;
                    }
                    SaleEditRow row = PickRow(map, byId, seen);
                    if (op == "delete")
                    {
                        row.Deleted = true;
                        row.New = 0m;
                        deletes = deletes + 1;
                        continue;
                    }
                    ReadUpdate(plan, row, map, i);
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
            }
            if (deletes > 0 && plan.Rows.Count - deletes < 1)
            {
                throw BridgeException.BadField("lines", "不能删除全部明细");
            }
            LineCap.RequireMerged(plan.Rows.Count - deletes + adds.Count, plan.Rows.Count, LineCap.Max);
            plan.Rows.AddRange(adds);
        }

        static Dictionary<int, SaleEditRow> IndexRows(SaleEditPlan plan)
        {
            Dictionary<int, SaleEditRow> byId = new Dictionary<int, SaleEditRow>();
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                byId[plan.Rows[i].LineId] = plan.Rows[i];
            }
            return byId;
        }

        static SaleEditRow PickRow(Dictionary<string, object> map, Dictionary<int, SaleEditRow> byId, HashSet<int> seen)
        {
            int lineId = CoRows.AsId(Raw(map, "line_id"));
            SaleEditRow row;
            if (lineId <= 0 || !byId.TryGetValue(lineId, out row))
            {
                throw BridgeException.BadField("lines.line_id", "明细行不存在");
            }
            if (!seen.Add(lineId))
            {
                throw BridgeException.BadField("lines.line_id", "明细行重复");
            }
            return row;
        }

        static void ReadUpdate(SaleEditPlan plan, SaleEditRow row, Dictionary<string, object> map, int at)
        {
            row.At = at;
            Dictionary<string, object> fields = Clean(plan.Kind, false, map);
            DropBlankUnit(plan.Kind, fields);
            object qty;
            if (fields.TryGetValue("iquantity", out qty))
            {
                fields.Remove("iquantity");
                row.Qty = true;
                row.New = NewQty(plan, row, qty);
            }
            if (!row.Qty && fields.Count == 0)
            {
                throw BridgeException.BadField("lines", "修改行至少要改一个字段");
            }
            DropSameUnit(plan.Kind, row.Unit, fields);
            if (!row.Qty && fields.Count == 0)
            {
                return;
            }
            row.Touched = true;
            row.Fields = Texts(fields);
        }

        // 退货单与红字销售发票行是负数：请求写正数，写回负数。可增加数量（上限为来源剩余，CheckRoom / RecheckRoom 把关）。
        internal static decimal NewQty(SaleEditPlan plan, SaleEditRow row, object value)
        {
            decimal qty = AskQty(value);
            return plan.RowNeg(row) ? -qty : qty;
        }

        // 小写键 → 原值。op、line_id 跳过；名单外 400「不能修改字段 x」；大小写不同的重复键 400。
        static Dictionary<string, object> Clean(VoucherKind kind, bool head, Dictionary<string, object> map)
        {
            Dictionary<string, object> clean = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> pair in map)
            {
                string low = pair.Key == null ? "" : pair.Key.ToLowerInvariant();
                if (!head && (low == "op" || low == "line_id"))
                {
                    continue;
                }
                if (!MetaAllowed(kind, head, low))
                {
                    throw BridgeException.BadField(FieldPath.Join(FieldPath.Side(head), pair.Key), "不能修改字段 " + pair.Key)
                        .WithHint(FieldPath.WritableHint);
                }
                if (clean.ContainsKey(low))
                {
                    throw BridgeException.BadField(FieldPath.Join(FieldPath.Side(head), pair.Key), "字段重复 " + pair.Key);
                }
                clean[low] = pair.Value;
            }
            return clean;
        }

        // JSON null：文本字段清空（写空串）；数量、日期不能清空，400。
        static Dictionary<string, string> Texts(Dictionary<string, object> clean)
        {
            Dictionary<string, string> texts = new Dictionary<string, string>();
            foreach (KeyValuePair<string, object> pair in clean)
            {
                string text = Cell(pair.Value);
                if (text == null && (pair.Key == "iquantity" || pair.Key == "ddate" || IsPriceKey(pair.Key)))
                {
                    throw new BridgeException(400, "bad_request", "字段 " + pair.Key + " 不能为 null");
                }
                texts[pair.Key] = text ?? "";
            }
            return texts;
        }

        static string Cell(object value)
        {
            if (value == null || value is DBNull)
            {
                return null;
            }
            if (value is bool)
            {
                return (bool)value ? "1" : "0";
            }
            IFormattable fmt = value as IFormattable;
            if (fmt != null)
            {
                return fmt.ToString(null, CultureInfo.InvariantCulture);
            }
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        static object Raw(Dictionary<string, object> map, string name)
        {
            foreach (KeyValuePair<string, object> pair in map)
            {
                if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    return pair.Value;
                }
            }
            return null;
        }
    }

    // 一次修改的计划：登录前从 SQL 读出的行（旧数量带符号）和请求要做的变更。
    internal sealed class SaleEditPlan
    {
        internal VoucherKind Kind;
        internal int Id;
        internal int Vt;
        internal string Code;
        internal Dictionary<string, string> Head;
        internal List<SaleEditRow> Rows;
        // 变更模式（vouchers/change）；null 为普通修改。
        internal ChangeAsk Change;
        // 发货单表头扩展自定义项（SalePins）；没有时 null。
        internal SalePins Pins;
        // 发货单、销售发票改单号（CodeKeep）；没有时 null。NoOp：只给了与现在相同的单号或无实际改动，不调用 U8。
        internal CodeKeepAsk Keep;
        internal bool NoOp;
        internal bool RedInvoice;
        // 红冲蓝字生成的红字发票，BlueId 是蓝字发票。
        internal bool Flush;
        internal int BlueId;
        // 先开票、红冲的发票：没有外部发货单来源（TakeSources）。
        internal bool NoDispatch;
        internal bool OverOrderControlled;
        internal List<OutLink> AddOuts = new List<OutLink>();
        internal List<int> AddSrcLines = new List<int>();

        internal bool Invoice
        {
            get { return Kind != null && Kind.Name == "sale_invoice"; }
        }

        internal bool Red
        {
            get { return SaleReturn.Is(Kind); }
        }

        internal bool Neg
        {
            get { return Red || RedInvoice; }
        }

        // 蓝红混开发票的退货行按行原符号取负（新增行按单据方向）。
        internal bool RowNeg(SaleEditRow row)
        {
            return row != null && !row.Added ? (Neg || row.Old < 0m) : Neg;
        }
    }

    // Src：发货单是订单行 iSOsID，退货单是原发货行 iCorID，销售发票是发货行 iDLsID。SoLine：行上的订单行 iSOsID。
    // Added：新增行（LineId 为 0，Old 为 0，SavedLineId 在保存后核对填入），At 是请求里的下标。
    internal sealed class SaleEditRow
    {
        internal bool Added;
        internal int At;
        internal int RowNo;
        internal int SavedLineId;
        internal string OrderRow;
        internal string SoCode;
        internal decimal SoQty;
        internal decimal SoFh;
        internal int LineId;
        internal int Src;
        internal int SoLine;
        // 退货单行挂的退货申请单行 irtnappid（其余类型为 0）。
        internal int App;
        // 发货单行已开票数量 iSettleQuantity；发票行已关联出库行 AutoID（isaleoutid）。
        internal decimal Settled;
        internal int OutId;
        // 红冲生成的红字发票行所指的蓝字行 iSBVID。
        internal int BlueLine;
        internal OutLink OutLink;
        internal string Inv;
        internal string Unit;
        internal decimal Old;
        internal decimal New;
        internal decimal OldSum;
        internal bool Deleted;
        internal bool Touched;
        internal bool Qty;
        internal bool CheckSum;
        internal decimal WantSum;
        internal bool CheckNat;
        internal decimal WantNatSum;
        internal string WantPriceKey;
        internal decimal WantPriceVal;
        internal int OrigDocId;
        internal string OrigCode;
        internal string Wh;
        internal Dictionary<string, string> Fields;

        internal decimal NewSum()
        {
            if (Deleted)
            {
                return 0m;
            }
            return CheckSum ? WantSum : OldSum;
        }
    }
}
