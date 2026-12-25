using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 生单来的库存单据修改：销售出库（32，来源发货单；来源库存的转 StockEdit.Update，见 StockEditSrcSale）、
    // 产成品入库（10，产品检验单含合并检验 / 生产订单 / 产品不良品处理单；来源库存的转 StockEdit.Update，见 StockEditSrcMat）、
    // 材料出库（11，生产订单；来源库存且未开领料必有订单时转 StockEdit.Update，见 StockEditSrcMat）、
    // 有来源的采购入库（01，采购订单 / 来料检验单 / 采购到货单，含参照采购退货单的红字 / 来料不良品处理单；来源库存的蓝红字走 StockEdit）。
    // 只收未审核单据，闸门照该类型的删除。不良品处理单来源的入库锁数量；
    // 有来源采购入库可改单价与税率；除锁数量的以外都可加量；可新增行的来源见 StockEditSrcAdd 的规则表。
    // 事务里先带 UPDLOCK 读来源累计数和本单各行，保存后按实际变化核对来源累计数（StockEditSrcCheck），不符回滚 409。
    internal static partial class StockEditSrc
    {
        const string StateSql = "select convert(varchar(5), isnull(bredvouch,0)) as red,"
            + " convert(varchar(5), isnull(bIsSTQc,0)) as qc from {0} where ID=?";

        internal static ApiResult Update(WorkContext ctx, VoucherKind kind, int id,
            Dictionary<string, object> head, object[] lines)
        {
            Require(kind);
            head = head == null ? new Dictionary<string, object>() : new Dictionary<string, object>(head);
            if (lines == null)
            {
                lines = new object[0];
            }
            Dictionary<string, object> before = StockCo.ReadHead(ctx.Conn, kind, id, true, true);
            if (before == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            string source = StockMsg.Col(before, "cSource");
            // 销售出库单表头扩展自定义项 chdefineN 与表体扩展自定义项 cbdefineN：不进 DOM，Update 之后同一事务写入并回读。
            Dictionary<string, object> extra = SaleEditMore.SplitExtra(kind, head, null);
            List<OutLineExtra> lineExtras;
            lines = SplitLineExtras(kind, lines, out lineExtras);
            RefuseStockExtra(source, extra, lineExtras);
            // 改单号（CodeKeep，只收来源为发货单的销售出库单）：从表头拆出，不进 SrcField 名单。
            CodeKeepAsk keep = CodeKeep.Take(kind, id, head, out head);
            RefuseStockCode(source, keep);
            CodeKeep.Peek(ctx.Conn, keep);
            // 复合修改（带改发货单、重新审核，SaleOutJointReq）：来源不是发货单的 409。
            SaleOutJoint joint = JointOf(ctx, kind, source);
            if (CodeKeep.NoOp(keep, OtherChange(head, lines, extra, lineExtras, joint)))
            {
                // 只给了与现在相同的单号：不调用 U8，直接回读（已审核的单据同样 200）。
                return AfterSaved(ctx, kind, id);
            }
            ApiResult stockRoute = RouteStockEdit(ctx, kind, id, before, head, lines);
            if (stockRoute != null)
            {
                return stockRoute;
            }
            bool blockedOps = lineExtras.Count > 0 || keep != null || joint.Active;
            string checkSource = Gate(ctx, kind, id, GateView(kind, before, joint), source, HeadCustomOnly(kind, head, lines, extra, blockedOps));
            CodeKeep.Gate(ctx.Conn, keep);
            EditReq req = new EditReq();
            req.Kind = kind;
            req.Id = id;
            req.Source = checkSource;
            req.Head = head;
            req.Lines = lines;
            req.QtyLocked = source == RejSrc.Product.Title || source == RejSrc.Incoming.Title;
            req.Keep = keep;
            req.Joint = joint;
            req.Mfg = MfgContext(ctx, kind, id, source);
            PrepJoint(ctx, req, before);
            req.Pins = PinsOf(ctx, req, extra, lineExtras);
            return Save(ctx, req);
        }

        static ApiResult RouteStockEdit(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> before,
            Dictionary<string, object> head, object[] lines)
        {
            string source = StockMsg.Col(before, "cSource");
            if (PurchaseFromStock(kind, source))
            {
                // 来源库存（以及其他来源的拒绝口径）保持原有的修改路径。
                return StockEdit.Update(ctx, kind, id, head, lines);
            }
            if (SrcLessReq.IsSt(kind.Name) && source == "库存")
            {
                // 无来源材料出库单、产成品入库单：走 StockEdit 自由修改（StockEditSrcMat）。
                return FreeStock(ctx, kind, id, before, head, lines);
            }
            if (kind.Name == "sale_out" && source != "发货单")
            {
                // 来源库存的销售出库单走 StockEdit（可增删行），其他来源 409（StockEditSrcSale）。
                return SaleOutStock(ctx, kind, id, before, head, lines);
            }
            return null;
        }

        // 销售出库单表头 chdefineN 与表体 cbdefineN 按账套列目录校验（SalePins.ForSaleOutEdit）；
        // 全是空值且没有别的修改时 400。没有时 null。
        static SalePins PinsOf(WorkContext ctx, EditReq req, Dictionary<string, object> extra, List<OutLineExtra> lineExtras)
        {
            if (extra.Count == 0 && lineExtras.Count == 0)
            {
                return null;
            }
            bool other = req.Head.Count > 0 || HasNonEmptyDomLines(req.Lines) || CodeKeep.Active(req.Keep) || req.Date != null
                || ctx.Item.Serials != null;
            return SalePins.ForSaleOutEdit(ctx.Conn, req.Id, extra, lineExtras, other);
        }

        static bool HasNonEmptyDomLines(object[] lines)
        {
            for (int i = 0; lines != null && i < lines.Length; i++)
            {
                Dictionary<string, object> line = lines[i] as Dictionary<string, object>;
                if (line != null && (OpOf(line) == "delete" || FieldsOf(line).Count > 0))
                {
                    return true;
                }
            }
            return false;
        }

        static object[] SplitLineExtras(VoucherKind kind, object[] lines, out List<OutLineExtra> extras)
        {
            extras = new List<OutLineExtra>();
            if (kind == null || kind.Name != "sale_out" || lines == null || lines.Length == 0)
            {
                return lines;
            }
            object[] copy = new object[lines.Length];
            for (int i = 0; i < lines.Length; i++)
            {
                copy[i] = SplitOneLineExtra(lines[i], i, extras);
            }
            return copy;
        }

        static object SplitOneLineExtra(object raw, int index, List<OutLineExtra> extras)
        {
            Dictionary<string, object> line = raw as Dictionary<string, object>;
            if (line == null)
            {
                return raw;
            }
            Dictionary<string, object> kept = new Dictionary<string, object>();
            Dictionary<string, object> found = new Dictionary<string, object>();
            string op = Values.Text(Raw(line, "op")).Trim().ToLowerInvariant();
            foreach (KeyValuePair<string, object> kv in line)
            {
                string low = kv.Key == null ? "" : kv.Key.ToLowerInvariant();
                if (!SalePins.LineEditExtra("sale_out", low))
                {
                    kept[kv.Key] = kv.Value;
                    continue;
                }
                if (op == "delete")
                {
                    throw BridgeException.BadField(FieldPath.Item("lines", index) + "." + low, "删除行不能设置扩展自定义项");
                }
                if (found.ContainsKey(low))
                {
                    throw BridgeException.BadField(FieldPath.Item("lines", index) + "." + low, "字段重复 " + kv.Key);
                }
                if (kv.Value is bool)
                {
                    throw BridgeException.BadField(FieldPath.Item("lines", index) + "." + low, "字段 " + kv.Key + " 只能是字符串或数字");
                }
                found[low] = kv.Value;
            }
            if (found.Count > 0)
            {
                OutLineExtra one = new OutLineExtra();
                one.At = index;
                one.LineId = CoRows.AsId(Raw(line, "line_id"));
                one.Fields = found;
                extras.Add(one);
            }
            return kept;
        }

        // true：该字段在修改时可写。采购入库、材料出库、产成品入库按单据来源分两套：meta 给来源库存那一套（更宽），
        // 有来源的单据在运行时只收下面这一套，名单外 400。
        internal static bool MetaAllowed(VoucherKind kind, bool head, string lowerField)
        {
            if (kind == null)
            {
                return false;
            }
            if (kind.Name == "purchase_in" || SrcLessReq.IsSt(kind.Name))
            {
                return StockDom.MetaAllowed(kind, head, lowerField);
            }
            if (kind.Name == "sale_out")
            {
                // 同采购入库：meta 给来源库存那一套；来源发货单的在运行时只收 SrcField。
                return SaleOutMeta(kind, head, lowerField);
            }
            return SrcField(kind, head, lowerField);
        }

        // 采购入库单的来源不在回写核对表里（来源库存等）：走原有的 StockEdit 修改路径。
        static bool PurchaseFromStock(VoucherKind kind, string source)
        {
            return kind.Name == "purchase_in" && ChecksOf(kind.Name, source).Count == 0;
        }

        static bool OtherChange(Dictionary<string, object> head, object[] lines, Dictionary<string, object> extra,
            List<OutLineExtra> lineExtras, SaleOutJoint joint)
        {
            // unverify：只给了与现在相同的单号也要弃审（不能当成没有修改直接返回）。
            return head.Count > 0 || lines.Length > 0 || extra.Count > 0 || lineExtras.Count > 0 || joint.DispatchId > 0 || joint.Unverify;
        }

        // 改单号只收来源为发货单的销售出库单（来源库存的走 StockEdit，不经 CodeKeep）。
        static void RefuseStockCode(string source, CodeKeepAsk keep)
        {
            if (keep != null && source != "发货单")
            {
                throw BridgeException.BadField(FieldPath.Join(FieldPath.Side(true), keep.Spec[1]),
                    "只有来源为发货单的销售出库单能改单号");
            }
        }

        static void Require(VoucherKind kind)
        {
            string name = kind == null ? "" : kind.Name;
            if (name != "sale_out" && name != "product_in" && name != "material_out" && name != "purchase_in")
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持修改");
            }
        }

        // 扩展自定义项（表头 chdefineN / 表体 cbdefineN）只收来源为发货单的销售出库单（来源库存的走 StockEdit，不补写扩展表）。
        internal static void RefuseStockExtra(string source, Dictionary<string, object> extra)
        {
            RefuseStockExtra(source, extra, null);
        }

        internal static void RefuseStockExtra(string source, Dictionary<string, object> extra, List<OutLineExtra> lineExtras)
        {
            if (extra.Count > 0 && source != "发货单")
            {
                string key = new List<string>(extra.Keys)[0].ToLowerInvariant();
                throw BridgeException.BadField(FieldPath.Join(FieldPath.Side(true), key),
                    "只有来源为发货单的销售出库单能修改表头扩展自定义项");
            }
            if (lineExtras != null && lineExtras.Count > 0 && source != "发货单")
            {
                OutLineExtra first = lineExtras[0];
                string key = new List<string>(first.Fields.Keys)[0].ToLowerInvariant();
                throw BridgeException.BadField(FieldPath.Item("lines", first.At) + "." + key,
                    "只有来源为发货单的销售出库单能修改表体扩展自定义项");
            }
        }

        // 闸门：未审核、非期初、未记账，再按类型走删除的来源和下游闸门，最后查审批流。
        // 返回回写核对用的来源（EditReq.Source）：红字采购入库单是「来源/红字」，其余就是表头 cSource。
        static string Gate(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> before, string source,
            bool headCustomOnly)
        {
            object conn = ctx.Conn;
            RefuseDone(kind, before);
            RefuseState(conn, kind, id);
            if (kind.Name == "product_in" || kind.Name == "material_out")
            {
                MfgGen.RefuseEdit(conn, kind, id, source);
            }
            else
            {
                StockCo.RefuseDelete(conn, kind, id, before, headCustomOnly);
            }
            bool red = kind.Name == "purchase_in" && StockPurIn.RefuseSourcedEdit(ctx, id);
            StockCo.Gate(conn, kind, before);
            string checkSource = CheckSource(source, red);
            if (red && ChecksOf(kind.Name, checkSource).Count == 0)
            {
                throw new BridgeException(409, "state_mismatch", "来源为" + source + "的红字采购入库单不支持修改");
            }
            return checkSource;
        }

        // 已审核（审核人列非空）、已记账的不能修改。
        internal static void RefuseDone(VoucherKind kind, Dictionary<string, object> before)
        {
            if (StockMsg.Col(before, kind.VerifierColumn).Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已审核");
            }
            if (StockMsg.Col(before, "cbaccounter").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已记账，不能修改");
            }
        }

        static void RefuseState(object conn, VoucherKind kind, int id)
        {
            string sql = string.Format(CultureInfo.InvariantCulture, StateSql, kind.HeadTable);
            Dictionary<string, object> state = Rows.One(conn, sql, new object[] { id });
            if (state == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            // 材料出库、产成品入库、采购入库的红字按行上的符号改（StockEditSrcApply.NewQty）。
            bool signed = kind.Name != "sale_out";
            if (!signed && CoRows.FlagOf(state, "red"))
            {
                throw new BridgeException(409, "state_mismatch", "红字单据不支持修改");
            }
            if (CoRows.FlagOf(state, "qc"))
            {
                throw new BridgeException(409, "state_mismatch", "期初单据不支持修改");
            }
        }

        static ApiResult Save(WorkContext ctx, EditReq req)
        {
            object co = null;
            object msg = null;
            StockLoaded loaded = new StockLoaded();
            try
            {
                co = StockCall.OpenCo(ctx);
                loaded.Head = Rows.NewDom();
                loaded.Body = Rows.NewDom();
                loaded.Pos = Rows.NewDom();
                StockCall.CallLoad(ctx, co, req.Kind, req.Id, loaded);
                if (loaded.Pos == null)
                {
                    loaded.Pos = Rows.NewDom();
                }
                msg = Rows.NewDom();
                req.Bins = StockPosGuard.BinnedLines(ctx.Conn, req.Kind, req.Id);
                req.Adds = new List<SrcNewLine>();
                Dictionary<string, decimal> plan = Apply(ctx, req, loaded);
                CodeKeep.ApplyDom(req.Keep, loaded.Head, loaded.Body);
                int[] refs;
                object[] args = StockCall.UpdateArgs(req.Kind,
                    StockCall.Forms(loaded.Head, loaded.Body, loaded.Pos, ctx.Conn, msg), out refs);
                StockAt at = StockCall.AtFor("Update", args, refs, null);
                SrcGuard guard = GuardOf(ctx, req, plan);
                at.Before = CodeKeep.Before(req.Keep, guard.Before);
                at.After = CodeKeep.After(ctx.Item, req.Keep, AfterOf(ctx, req, guard));
                SaleOutWhRule.WrapMove(at, ctx.Item, req.Id, req.OldWh, req.NewWh, loaded.Body);
                StockSnEdit.Run(ctx, req.Kind, req.Id, StockPosLines.WrapEdit(ctx, co, req.PosEdit, at), delegate(StockAt all)
                {
                    if (req.Joint != null && req.Joint.Active)
                    {
                        RunJoint(ctx, co, req, all, loaded.Head);
                    }
                    else
                    {
                        StockCall.RunAt(ctx, co, all);
                    }
                });
                return AfterSaved(ctx, req.Kind, req.Id);
            }
            finally
            {
                ComUtil.Final(msg);
                ComUtil.Final(loaded.Pos);
                ComUtil.Final(loaded.Body);
                ComUtil.Final(loaded.Head);
                ComUtil.Final(co);
            }
        }

        // 来源累计数核对之前，先补写并回读表头 / 表体扩展自定义项（SalePins.Settle），再核对日期。
        static StockCheck AfterOf(WorkContext ctx, EditReq req, SrcGuard guard)
        {
            StockCheck after = guard.After;
            WorkItem item = ctx.Item;
            if (IsRed(req.Source))
            {
                return delegate(object conn)
                {
                    guard.After(conn);
                    StockCo.RequireRedInTran(conn, item, req.Kind, req.Id);
                };
            }
            if (req.Pins == null && req.Date == null)
            {
                return after;
            }
            return delegate(object conn)
            {
                SalePins.Settle(conn, item, req.Pins, req.Id, null);
                after(conn);
                RequireDate(conn, item, req);
            };
        }

        // 已提交。回读失败一律 504，不让调用方重投。
        static ApiResult AfterSaved(WorkContext ctx, VoucherKind kind, int id)
        {
            try
            {
                return EditMsg.Saved(ctx, kind, id, null, 0);
            }
            catch (Exception ex)
            {
                throw EditMsg.Lost(ctx, ex, "已保存但未能回读单据，标识 " + id.ToString(CultureInfo.InvariantCulture));
            }
        }

        sealed class EditReq
        {
            public VoucherKind Kind;
            public int Id;
            // 回写核对表的来源（Gate 的返回值）。
            public string Source;
            public Dictionary<string, object> Head;
            public object[] Lines;
            // 不良品处理单来源的产成品入库、采购入库：U8 只收一次入库全部处理后数量，数量不能改（给了与现在相同的数量当作没给）。
            public bool QtyLocked;
            public HashSet<int> Bins;
            // 带 positions 的行（StockPosLines）。
            public StockPosEdit PosEdit;
            // 销售出库单表头扩展自定义项；没有时 null。
            public SalePins Pins;
            // 改单号（来源为发货单的销售出库单）；没有时 null。
            public CodeKeepAsk Keep;
            // 来源为发货单的销售出库单：复合修改参数（StockEditSrcJoint）、原已审核且要重新审核、新出库日期（没改为 null）。
            public SaleOutJoint Joint;
            public bool Audited;
            public string Date;
            // 来源为发货单的销售出库单改仓库时的旧 / 新仓库编码（不改为 null）。
            public string OldWh;
            public string NewWh;
            // 发货单新日期（dispatch.ddate 与现日期不同；不改为 null），在出库单之前那一步改。
            public string DispDate;
            // 修改新增的行（StockEditSrcAdd），交给 SrcGuard 核对剩余和回写。
            public List<SrcNewLine> Adds;
            // 材料出库、产成品入库新增行的来源上下文（MfgGenAdd）；其他类型 null。
            public MfgGen.MfgAddCtx Mfg;
        }
    }
}
