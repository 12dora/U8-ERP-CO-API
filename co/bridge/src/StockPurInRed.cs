using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 红字采购入库单（退库）无来源新增（未经实测）：vouchers/create type=purchase_in，表头 red=true。
    // 请求里数量填正数，桥按蓝字的规则建 DOM（StockDom.PurHead / PurBody：供应商、采购类型、批号、货位、单价）后
    // 表头写 bredvouch=1，表体数量、件数和各金额列取负（单价不变，同账套里 U8 自己录的手工红字退库），
    // Insert("01") 第 11 个参数 bIsRedVouch 传 true。「普通业务必有订单」（PU.bPTHavePO）只拦蓝字：
    // 选项打开的账套里仍有 U8 客户端录入的无来源红字退库（cSource=库存、bredvouch=1），红字照 U8 放行。
    // 没有来源，不回写。删除、审核、弃审走普通路径（不拒绝红字）。
    internal static partial class StockCo
    {
        const string RedKey = "red";
        static readonly string[] RedNegative = new string[]
        {
            "iQuantity", "iNum", "iOriMoney", "iOriTaxPrice", "ioriSum", "iPrice", "iTaxPrice", "iSum"
        };

        // 表头 red：true 红字，false 或没有是蓝字；其它值 400。收 red 的表头，字段名不分大小写只能给一次，统一在这里核对。
        internal static bool RedHead(Dictionary<string, object> head)
        {
            FieldPath.RequireDistinct(head ?? new Dictionary<string, object>(), "head");
            object value = MfgReq.Raw(head, RedKey);
            if (value == null)
            {
                return false;
            }
            if (!(value is bool))
            {
                throw new BridgeException(400, "bad_request", "red 必须是布尔");
            }
            return (bool)value;
        }

        // meta：采购入库、材料出库、产成品入库、采购发票新增（及发票参照订单生单）的表头 exact 名单加上 red（MetaFields 的字段全集里没有这个控制键）。
        internal static void RedMeta(VoucherKind kind, Dictionary<string, object> spec)
        {
            if (kind != null && (kind.Name == "purchase_in" || SrcLessReq.IsSt(kind.Name) || kind.Name == "purchase_invoice"))
            {
                RedMeta(spec);
            }
        }

        internal static void RedMeta(Dictionary<string, object> spec)
        {
            ControlMeta(spec, RedKey);
        }

        // 表头 exact 名单加上字段全集里没有的控制键。
        internal static void ControlMeta(Dictionary<string, object> spec, string key)
        {
            if (spec == null)
            {
                return;
            }
            Dictionary<string, object> head = spec.ContainsKey("head") ? spec["head"] as Dictionary<string, object> : null;
            string[] exact = head == null ? null : head["exact"] as string[];
            if (exact == null || Array.IndexOf(exact, key) >= 0)
            {
                return;
            }
            List<string> all = new List<string>(exact);
            all.Add(key);
            head["exact"] = all.ToArray();
        }

        // 去掉 red 之后的表头（其余字段照原样交给 StockDom 的白名单）。
        internal static Dictionary<string, object> WithoutRed(Dictionary<string, object> head)
        {
            if (head == null)
            {
                return null;
            }
            Dictionary<string, object> rest = new Dictionary<string, object>();
            foreach (KeyValuePair<string, object> kv in head)
            {
                if (!string.Equals(kv.Key, RedKey, StringComparison.OrdinalIgnoreCase))
                {
                    rest[kv.Key] = kv.Value;
                }
            }
            return rest;
        }

        internal static ApiResult CreateRedPurIn(WorkContext ctx, VoucherKind kind,
            Dictionary<string, object> head, object[] lines)
        {
            RequireSt(kind);
            StockPurInPos.CheckCreate(ctx.Conn, head, lines);
            StockGen.CheckRedIn(ctx.Conn, head, lines, ctx.Item.Positions);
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
                StockDom.SetHeadValue(domH, "bredvouch", "1");
                domB = StockDom.RedPurBody(ctx.Conn, kind, lines);
                StockLotDates.Body(ctx.Conn, kind, true, domH, domB);
                StockProject.Stamp(ctx, domB, lines);
                NegateBody(domB);
                pos = Rows.NewDom();
                msg = Rows.NewDom();
                co = StockCall.OpenCo(ctx);
                string code = StockCall.NewCode(ctx, co, kind, HeadSeeds(domH), domB);
                StockDom.SetHeadValue(domH, "cCode", code);
                int[] refs;
                object[] args = StockCall.InsertArgs(kind, StockCall.Forms(domH, domB, pos, ctx.Conn, msg), out refs);
                args[10] = true;
                ApiResult made = InsertNew(ctx, co, kind,
                    StockCall.NewLines(ctx, co, kind, StockCall.AtFor("Insert", args, refs, null)), domH);
                ConfirmRed(ctx, made);
                return made;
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

        // 一张单据各行（表体别名 d）的最大数量：小于 0 就是每行都为负，没有行时为空。U8 的红字材料出库、红字产成品入库
        // 表头不标 bredvouch，写入核对和单据列表（ListKinds.StRows）都按它认红字。
        internal const string TopQty = "MAX(ISNULL(d.iQuantity, 0))";

        // 表名取自 VoucherKind。plus：件数或金额为正的行数。
        const string RedStateSql = "select convert(varchar(5), isnull(h.bredvouch,0)) as red,"
            + " (select convert(varchar(40), " + TopQty + ") from {1} d where d.ID=h.ID) as top_qty,"
            + " (select count(*) from {1} b where b.ID=h.ID and (isnull(b.iNum,0)>0 or isnull(b.iPrice,0)>0)) as plus"
            + " from {0} h where h.ID=?";

        static Dictionary<string, object> RedState(object conn, VoucherKind kind, int id)
        {
            return Rows.One(conn, string.Format(CultureInfo.InvariantCulture, RedStateSql, kind.HeadTable, kind.BodyTable), new object[] { id });
        }

        // 退料的材料出库单、退回的产成品入库单：表头不标 bredvouch，按每行数量都为负认。
        internal static bool IsReturnOut(object conn, VoucherKind kind, int id)
        {
            return SrcLessReq.IsSt(kind.Name) && RedOk(kind, RedState(conn, kind, id));
        }

        // 修改事务内提交前核对仍是红字、每行数量为负、件数和金额不为正（StockAt.After）；不符回滚 409，U8 已自行提交时由 AfterCheck 转 504。
        internal static void RequireRedInTran(object conn, WorkItem item, VoucherKind kind, int id)
        {
            Dictionary<string, object> state = RedState(conn, kind, id);
            if (RedOk(kind, state) && CoRows.Col(state, "plus") != "0")
            {
                throw new BridgeException(409, "u8_rejected", "保存后红字" + kind.Title + "的件数或金额为正");
            }
            if (!RedOk(kind, state))
            {
                CoRows.Note(item, "红字" + kind.Title + "修改 " + id.ToString(CultureInfo.InvariantCulture) + " 保存后不是红字或数量不全为负");
                throw new BridgeException(409, "u8_rejected", "保存后红字" + kind.Title + "不是红字或数量不全为负");
            }
        }

        // 提交后在新连接上确认是红字（bredvouch=1）、每行数量为负；否则 504，带上新主键。
        static void ConfirmRed(WorkContext ctx, ApiResult made)
        {
            ConfirmRedId(ctx, MadeId(made));
        }

        internal static void ConfirmRedId(WorkContext ctx, int id)
        {
            string why = "";
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                VoucherKind kind = Kinds.Find("purchase_in");
                if (!RedOk(kind, RedState(conn, kind, id)))
                {
                    why = "保存后不是红字或数量不全为负";
                }
            }
            catch (Exception ex)
            {
                why = "回读失败：" + ex.Message;
            }
            finally
            {
                AdoXml.Close(conn);
            }
            if (why.Length > 0)
            {
                CoRows.Note(ctx.Item, "红字采购入库 " + id.ToString(CultureInfo.InvariantCulture) + " " + why);
                throw new BridgeException(504, "outcome_unknown",
                    "红字采购入库单已保存（id " + id.ToString(CultureInfo.InvariantCulture) + "），但回读未确认是红字，请到 U8 核对");
            }
        }

        static int MadeId(ApiResult made)
        {
            if (made == null || made.Body == null || !made.Body.ContainsKey("id"))
            {
                return 0;
            }
            return CoRows.AsId(Values.Text(made.Body["id"]));
        }

        // 采购入库另要求表头 bredvouch=1。
        internal static bool RedOk(VoucherKind kind, Dictionary<string, object> row)
        {
            decimal top;
            return row != null && (kind.Name != "purchase_in" || CoRows.FlagOf(row, "red"))
                && StockUnits.Dec(CoRows.Col(row, "top_qty"), out top) && top < 0m;
        }

        // 数量、件数、原币与本币的无税金额、税额、价税合计取负；空的列不动。
        static void NegateBody(object dom)
        {
            List<object> rows = DomRows.RowsOf(dom);
            try
            {
                List<string> names = DomRows.Schema(dom);
                for (int i = 0; i < rows.Count; i++)
                {
                    NegateRow(dom, rows[i], names);
                }
            }
            finally
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    ComUtil.ReleaseOne(rows[i]);
                }
            }
        }

        internal static void NegateRow(object dom, object row, List<string> names)
        {
            for (int j = 0; j < RedNegative.Length; j++)
            {
                NegateCell(dom, row, RedNegative[j], names);
            }
        }

        static void NegateCell(object dom, object row, string name, List<string> names)
        {
            decimal value;
            if (!StockUnits.Dec(DomRows.Get(row, name), out value) || value == 0m)
            {
                return;
            }
            StockDom.SetCell(dom, row, name, (-Math.Abs(value)).ToString(CultureInfo.InvariantCulture), names);
        }
    }
}
