using System;
using System.Collections.Generic;

namespace U8Co
{
    // 限额领料单（卡片 0310，单据类型短码 39，表 MatchVouch / MatchVouchs，视图 MatchVouchM / MatchVouchD）。
    // 同走 USERPCO.VoucherCO，由 StockMisc 分派；这里放字段、必填、状态和修改闸门，删除与结束本轮在 StockLimitCo。
    // 先定每行的计划出库数量，再分几轮领料，每轮由 U8 分单生成未审核的材料出库单，审核（VouchCheck）结束本轮、清空本次数量。
    // 表头没有审核人和审批流列：本轮是否已分单看行上的出库单号 cCode，已出库数量看 iSumActiQuantity，关闭人是 cCloser。
    // 生成的材料出库单：cSource = cBusType = 限额领料，cBusCode = 本单单号，rdrecords11.iTrIds = 本单行 AutoID。
    internal static class StockLimit
    {
        internal const string KindName = "limit_issue";
        internal const string Title = "限额领料单";
        internal const string St = "39";
        internal const string Card = "0310";
        // 卡片 0310 的缺省显示模板。
        internal const string VtId = "101";
        internal const string Source = "限额领料";
        internal const string QtyCol = "iPlanQuantity";
        internal const string NumCol = "iPlanNum";
        internal const string DateCol = "PlanDate";
        // Update 的 sState：空串是「计划」，领料是 OUTQUANTITY（写本次出库数量 iActiQuantity）。
        internal const string StateOut = "OUTQUANTITY";

        internal static readonly string[] HeadNames = new string[]
        {
            "plandate", "arrivedate", "cpspcode", "quantity", "crdcode", "cprobatch", "bomid", "cversion", "citem_class",
            "ccodeobject", "cmpid", "iproorderid", "cmemory"
        };

        internal static readonly string[] BodyNames = new string[]
        {
            "cinvcode", "cwhcode", "iplanquantity", "iplannum", "cassunit", "cbatch", "cdepcode", "cprocedurename",
            "cmanager", "impoids", "cbmemo"
        };

        internal static readonly string[] RequiredHead = new string[] { "cpspcode", "quantity" };
        internal static readonly string[] RequiredLine = new string[] { "cinvcode", "cwhcode" };

        internal static VoucherKind Kind()
        {
            VoucherKind kind = Kinds.Blank(KindName, Title, "st", "ST");
            Kinds.Fill(kind, "MatchVouch", "ID", "cVouchCode", "MatchVouchs", "ID");
            Kinds.Mark(kind, "", "");
            kind.StType = St;
            kind.LineIdColumn = "AutoID";
            kind.Creatable = true;
            kind.Deletable = true;
            kind.Updatable = true;
            kind.Verifiable = true;
            kind.Closable = VoucherCloseSpec.IsClosable(KindName);
            return kind;
        }

        internal static bool Handles(VoucherKind kind)
        {
            return kind != null && kind.Family == "st" && kind.StType == St;
        }

        internal static bool Allowed(bool head, string low)
        {
            return Array.IndexOf(head ? HeadNames : BodyNames, low) >= 0 || StockDom.Span(low, "cfree", 1, 10)
                || (head ? StockDom.Span(low, "cdefine", 1, 16) : StockDom.Span(low, "cdefine", 22, 37));
        }

        // 登录前：U8 的限额领料单没有弃审。
        internal static void CheckAction(WorkItem item)
        {
            if (Handles(item.Type) && item.Action != "verify")
            {
                throw BridgeException.BadField("action", "限额领料单没有弃审");
            }
        }

        // 登录前：新增、修改的日期须是 yyyy-MM-dd。
        internal static void CheckRequest(WorkItem item, string path)
        {
            if (item == null || !Handles(item.Type))
            {
                return;
            }
            if (path == "/u8co/v1/vouchers/create" || path == "/u8co/v1/vouchers/update")
            {
                MaterialApp.CheckDate(item.Head, "plandate", "head");
                MaterialApp.CheckDate(item.Head, "arrivedate", "head");
            }
        }

        // 新增的表头：U8 对缺产品、产量不分开报，先说清楚。
        internal static void RequireNew(string product, string quantity)
        {
            if (product.Length == 0)
            {
                throw new BridgeException(400, "bad_request", "必须指定产品 cpspcode");
            }
            StockDom.MiscQtyOk(quantity, false);
        }

        // 表头项目：U8 只在大类名称、项目名称一起给时保存项目，按档案补齐。row 是修改前的表头行；新增传 null。
        internal static Dictionary<string, string> ProjectCells(StockProject project, VoucherKind kind, Dictionary<string, object> head, object row)
        {
            if (!Handles(kind))
            {
                return null;
            }
            return project.ResolveHead(head, "ccodeobject", row == null ? "" : DomRows.Get(row, "citem_class"),
                row == null ? "" : DomRows.Get(row, "ccodeobject"));
        }

        // 计划出库数量可以不给（之后再改计划），给了须大于或等于 0。
        internal static void PlanOk(string text)
        {
            decimal quantity;
            if (text.Length > 0 && !(StockUnits.Dec(text, out quantity) && quantity == 0m))
            {
                StockDom.MiscQtyOk(text, false);
            }
        }

        // 表头状态列（StockMisc.Head 预检与提交后回读共用）：关闭人、本轮已分单的行数、分过单的行数。
        internal static string HeadSql()
        {
            return "select cVouchCode, cCloser"
                + ", (select count(*) from MatchVouchs b where b.ID=MatchVouch.ID and nullif(ltrim(rtrim(b.cCode)), N'') is not null) as round_lines"
                + ", intMaxCode as splits from MatchVouch where ID=?";
        }

        internal static bool Closed(Dictionary<string, object> head)
        {
            return StockMsg.Col(head, "cCloser").Length > 0;
        }

        // 本轮已分单、还没有审核。
        internal static bool RoundOpen(Dictionary<string, object> head)
        {
            return CoRows.AsId(StockMsg.Col(head, "round_lines")) > 0;
        }

        // 分过单：不论是否已结束。
        internal static bool Split(Dictionary<string, object> head)
        {
            return CoRows.AsId(StockMsg.Col(head, "splits")) > 0;
        }

        // vouchers/load 的状态：按整单的 HeadSql 算，不受响应的明细行数限制。
        internal static void AddState(object conn, VoucherKind kind, int id, ApiResult result)
        {
            if (Handles(kind))
            {
                AddState((Dictionary<string, object>)result.Body["state"], StockMisc.Head(conn, kind, id));
            }
        }

        internal static void AddState(Dictionary<string, object> state, Dictionary<string, object> head)
        {
            state["closed"] = Closed(head);
            state["round_open"] = RoundOpen(head);
        }

        // 读取权限（功能和数据，PermRead）：修改、领料、撤回、审核、删除、关闭、打开之前都查。其他类型不管。
        internal static void Permit(WorkContext ctx, VoucherKind kind, int id)
        {
            if (Handles(kind))
            {
                PermRead.Require(ctx, kind, id);
            }
        }

        // 新增、修改保存后、提交前：保存出来的单据要在操作员的数据权限内，否则回滚。
        internal static void GuardSaved(WorkContext ctx, VoucherKind kind, StockAt at, Func<int> saved)
        {
            if (!Handles(kind))
            {
                return;
            }
            StockCheck inner = at.After;
            at.After = delegate(object conn)
            {
                if (inner != null)
                {
                    inner(conn);
                }
                PermCheck.Reload(ctx);
                RequireData(ctx, conn, kind, saved());
            };
        }

        // 记录级数据权限，在 conn 上查。拿到锁之后的调用方先 PermCheck.Reload，等锁期间收回的权限同样生效。
        static void RequireData(WorkContext ctx, object conn, VoucherKind kind, int id)
        {
            if (!PermHook.Readable(conn, PermCheck.Of(ctx), PermRegistry.ForKey("voucher:" + kind.Name), kind, id))
            {
                throw new BridgeException(403, "no_permission", PermCheck.DeniedData);
            }
        }

        internal static void RefuseClosed(Dictionary<string, object> head)
        {
            if (Closed(head))
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
        }

        // 分单后 U8 客户端的「计划」只能改计划出库数量，不能增删行、改表头。
        internal static void RefuseUpdate(Dictionary<string, object> before, Dictionary<string, object> head, object[] lines)
        {
            if (!Split(before))
            {
                return;
            }
            bool plan = head == null || head.Count == 0;
            foreach (object raw in lines ?? new object[0])
            {
                plan = plan && OnlyPlan(raw as Dictionary<string, object>);
            }
            if (!plan)
            {
                throw new BridgeException(409, "state_mismatch", "已分单的限额领料单只能修改计划出库数量 iplanquantity、iplannum");
            }
        }

        static bool OnlyPlan(Dictionary<string, object> line)
        {
            if (line == null)
            {
                return true;
            }
            foreach (KeyValuePair<string, object> kv in line)
            {
                string low = kv.Key.ToLowerInvariant();
                bool ok = low == "line_id" || low == "iplanquantity" || low == "iplannum"
                    || (low == "op" && Values.Text(kv.Value).Trim() == "update");
                if (!ok)
                {
                    return false;
                }
            }
            return true;
        }

        // 锁住本单表头到事务结束，返回本单单号（生成的材料出库单按它对应，本单删除之后仍要用）。
        internal static string LockSource(object conn, int id)
        {
            return Values.Text(Rows.Scalar(conn, "select cVouchCode from MatchVouch with (updlock, holdlock) where ID=?", new object[] { id }));
        }

        // 本单（单号 code）生成的材料出库单。round 为 true 时只取本轮的（行上的出库单号）；在事务里读，加更新锁和范围锁：
        // 之后到事务结束别的会话不能审核或修改它们，也不能再为本单新增。
        internal static List<Dictionary<string, object>> Outs(object conn, int id, string code, bool round)
        {
            return LineCap.QueryAll(conn, OutsSql(round), round ? new object[] { code, id } : new object[] { code });
        }

        internal static string OutsSql(bool round)
        {
            return "select r.ID, r.cCode, r.cHandler from rdrecord11 r with (UPDLOCK, HOLDLOCK, ROWLOCK)"
                + " where r.cSource=N'" + Source + "' and r.cBusCode=?"
                + (round ? " and exists (select 1 from MatchVouchs b where b.ID=? and b.cCode=r.cCode)" : "") + " order by r.ID";
        }

        // U8 删除本单生成的材料出库单之前（撤回分单、删除限额领料单）：在同一事务里清掉它们的序列号和货位（次序同 StockPosGuard.RunDelete）。outs 是 Outs 锁住的清单。
        // 不清货位 U8 拒绝；有序列号明细时 U8 的删除会停在界面上（StockSnDel）。材料出库单和其中的货位不在操作员的数据权限内时 403。
        // writing 在每次清除之前调用。
        internal static void ClearOuts(WorkContext ctx, object co, List<Dictionary<string, object>> outs, Action writing)
        {
            object conn = ctx.Conn;
            VoucherKind made = Kinds.Find("material_out");
            StockSnSpec spec = StockSn.Find(made);
            foreach (int outId in outs.ConvertAll<int>(IdOf))
            {
                RequireData(ctx, conn, made, outId);
                DryRun.Touched(made, outId);
                PermitBins(ctx, conn, made, outId);
                if (StockSnRead.Count(conn, spec, outId) > 0)
                {
                    writing();
                    StockSnSave.DropAll(ctx, conn, spec, outId, StockCall.Ufts(conn, made, outId));
                }
                if (StockPosGuard.Count(conn, made, outId) > 0)
                {
                    writing();
                    StockPosGuard.Clear(ctx, co, made, outId);
                }
            }
        }

        static void PermitBins(WorkContext ctx, object conn, VoucherKind made, int outId)
        {
            List<Dictionary<string, object>> bins = LineCap.QueryAll(conn,
                "select distinct cWhCode, cPosCode from InvPosition where RdID=? and cvouchtype=?", new object[] { outId, made.StType });
            foreach (Dictionary<string, object> bin in bins)
            {
                StockPosCheck.Permit(ctx, StockMsg.Col(bin, "cWhCode"), new string[] { StockMsg.Col(bin, "cPosCode") });
            }
        }

        // U8 删除之后、提交之前：清单里的材料出库单、货位记录、序列号明细都已不在，也没有别的本单生成的材料出库单。
        internal static void RequireGone(object conn, int id, string code, List<Dictionary<string, object>> outs)
        {
            VoucherKind made = Kinds.Find("material_out");
            StockSnSpec spec = StockSn.Find(made);
            bool left = Outs(conn, id, code, false).Count > 0 || outs.ConvertAll<int>(IdOf).Exists(delegate(int outId)
            {
                return Rows.One(conn, "select ID from rdrecord11 where ID=?", new object[] { outId }) != null
                    || StockPosGuard.Count(conn, made, outId) > 0 || StockSnRead.Count(conn, spec, outId) > 0;
            });
            if (left)
            {
                throw new BridgeException(409, "u8_rejected", "U8 删除后仍有本单生成的材料出库单，或它的货位记录、序列号");
            }
        }

        internal static int IdOf(Dictionary<string, object> row)
        {
            return CoRows.AsId(StockMsg.Col(row, "ID"));
        }

        // 操作员能看到的材料出库单号：没有读取权限、数据权限或单号的字段权限时为空串。
        internal static string SeenCode(WorkContext ctx, Dictionary<string, object> row)
        {
            VoucherKind made = Kinds.Find("material_out");
            PermContext perm = PermCheck.Of(ctx);
            bool seen = PermRead.CanRead(ctx.Conn, perm, made, IdOf(row)) && !PermColumnMap.FieldDenied(perm, made.Name, made.CodeColumn);
            return seen ? StockMsg.Col(row, "cCode") : "";
        }

        // 删除本单之前：U8 不删除已审核的材料出库单。
        internal static void RefuseVerified(List<Dictionary<string, object>> outs)
        {
            if (outs.Exists(delegate(Dictionary<string, object> row) { return StockMsg.Col(row, "cHandler").Length > 0; }))
            {
                throw new BridgeException(409, "state_mismatch", "生成的材料出库单已审核，请先弃审");
            }
        }

        // 结束本轮前：本轮的材料出库单都要已审核（组件不查，结束后这一轮就不能再撤回）。code 给出能显示的单号（SeenCode）。
        internal static void RequireRoundDone(List<Dictionary<string, object>> outs, Converter<Dictionary<string, object>, string> code)
        {
            Dictionary<string, object> open = outs.Find(delegate(Dictionary<string, object> row) { return StockMsg.Col(row, "cHandler").Length == 0; });
            if (open != null)
            {
                string seen = code(open);
                throw new BridgeException(409, "state_mismatch",
                    (seen.Length > 0 ? "本轮的材料出库单 " + seen + " 未审核" : "本轮有材料出库单未审核") + "，不能结束本轮");
            }
        }

        // 响应里的单据清单：类型、主键、单号（SeenCode）。
        internal static List<Dictionary<string, object>> Docs(List<Dictionary<string, object>> outs, Converter<Dictionary<string, object>, string> code)
        {
            return outs.ConvertAll(delegate(Dictionary<string, object> row)
            {
                Dictionary<string, object> doc = new Dictionary<string, object>();
                doc["type"] = "material_out";
                doc["id"] = IdOf(row);
                doc["code"] = code(row);
                return doc;
            });
        }
    }
}
