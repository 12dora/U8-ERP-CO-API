using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 形态转换单（15）、组装单（13）、拆卸单（14）、调拨申请单（62）、盘点单（18）、不合格品记录单（45）和处理单（46）、限额领料单（39）的写路由分派和共用闸门。Dispatch.Handle 先问这里，
    // 返回 null 再走原来的路由表。读取仍走 VoucherRead → StockCo.Load，这里只在读取前挡住 AssemVouch 里别的单据类型。
    // 登录前的闸门（Creatable / Deletable / Updatable、字段拦截）照常在 Requests 里做。
    internal static class StockMisc
    {
        const string V = "/u8co/v1/vouchers/";
        // CheckVouch.cCVType。U8 审核生单按它分支：不是这个值就走倒冲盘点分支（要期间和倒冲数据），
        // 为空时报「类型不匹配生单时出错」。倒冲盘点的值是「倒冲仓库盘点」，接口不新增。
        internal const string PlainCheck = "普通仓库盘点";
        const string NoCheckType = "盘点单没有盘点类型，U8 不能审核，请删除后重新新增";

        internal static bool Handles(VoucherKind kind)
        {
            if (kind == null || kind.Family != "st")
            {
                return false;
            }
            string st = kind.StType;
            return Assem(st) || st == "62" || st == "18" || st == MaterialApp.StType || StockScrap.Is(st) || st == StockLimit.St;
        }

        // AssemVouch 里的三种单据：形态转换 15、组装 13、拆卸 14（按 cVouchType 区分）。
        internal static bool Assem(string st)
        {
            return st == "15" || st == "13" || st == "14";
        }

        // 与别的单据类型同表、按表头 cVouchType 区分的：AssemVouch 的三种、ScrapVouch 的两种。
        internal static bool SharesTable(string st)
        {
            return Assem(st) || StockScrap.Is(st);
        }

        // 审核时会生成其他出入库单（Makers 里登记）。
        internal static bool MakesVouch(string st)
        {
            return MakerOf(st) != null;
        }

        // 组装单、拆卸单：行类型是套件 / 散件（形态转换是转换前 / 转换后）。
        internal static bool Kit(string st)
        {
            return st == "13" || st == "14";
        }

        public static ApiResult Try(WorkContext ctx, string path)
        {
            if (ctx == null || ctx.Item == null)
            {
                return null;
            }
            if (Kinds.Find("transfer") == ctx.Item.Type)
            {
                return TryTransfer(ctx, path);
            }
            if (!Handles(ctx.Item.Type))
            {
                return null;
            }
            return Route(ctx, ctx.Item.Type, path);
        }

        static ApiResult Route(WorkContext ctx, VoucherKind kind, string path)
        {
            WorkItem item = ctx.Item;
            ApiResult limit = StockLimit.Handles(kind) ? StockCo.LimitRoute(ctx, kind, path) : null;
            if (limit != null)
            {
                return limit;
            }
            switch (path)
            {
                case V + "load":
                    RefuseOtherAssem(ctx.Conn, kind, item.Id);
                    return null;
                case V + "verify":
                    return StockCo.MiscVerify(ctx, kind, item.Id, item.Action);
                case V + "create":
                    return PuAppRoutes.StampNewId(ctx, StockCo.MiscCreate(ctx, kind, item.Head, item.Lines));
                case V + "update":
                    return StockEdit.MiscUpdate(ctx, kind, item.Id, item.Head, item.Lines);
                case V + "delete":
                    return StockCo.MiscDelete(ctx, kind, item.Id);
                case V + "generate":
                    return Generate(ctx, kind);
            }
            return null;
        }

        // 领料申请单参照生产订单（MfgGen.AppFromMo）；其余三类不支持生单，交回 Dispatch 报 400。
        static ApiResult Generate(WorkContext ctx, VoucherKind kind)
        {
            if (!MaterialApp.Handles(kind))
            {
                return null;
            }
            WorkItem item = ctx.Item;
            return PuAppRoutes.StampNewId(ctx, MfgGen.AppFromMo(ctx, item.Id, item.Head, item.Lines));
        }

        // 调拨单：参照调拨申请单生单（StockGenTr）；参照生成的调拨单不能修改（改数量会与申请单的累计调拨数量对不上）。
        // 其余调拨单路由返回 null，照旧走 Dispatch；删除的回退核对在 StockCo.Delete（StockGen.GuardTrUndo）。
        static ApiResult TryTransfer(WorkContext ctx, string path)
        {
            WorkItem item = ctx.Item;
            if (path == V + "generate")
            {
                return PuAppRoutes.StampNewId(ctx,
                    StockGen.TransferFromRequest(ctx, item.Type, item.Id, item.Head, item.Lines));
            }
            if (path == V + "update" && FromRequest(ctx.Conn, item.Id))
            {
                throw new BridgeException(409, "state_mismatch", "参照调拨申请单生成的调拨单不能修改，请删除后重新生成");
            }
            return null;
        }

        internal static bool FromRequest(object conn, int tvId)
        {
            string n = Rows.Scalar(conn, "select count(*) from TransVouchs where ID=? and isnull(iTRIds,0)<>0", new object[] { tvId });
            return CoRows.AsId(n) > 0;
        }

        // 预检表头（货位调整单的修改也用：只要单号、审核人、审批流标志）。同表的单据（SharesTable）只认本类型的 cVouchType，
        // 别的类型当作不存在。
        internal static Dictionary<string, object> Head(object conn, VoucherKind kind, int id)
        {
            Dictionary<string, object> row = Rows.One(conn, HeadSql(kind), new object[] { id });
            if (row != null && SharesTable(kind.StType) && StockMsg.Col(row, "cVouchType") != kind.StType)
            {
                return null;
            }
            return row;
        }

        static string HeadSql(VoucherKind kind)
        {
            if (StockLimit.Handles(kind))
            {
                return StockLimit.HeadSql();
            }
            string sql = "select " + kind.CodeColumn + ", " + kind.VerifierColumn + ", " + kind.VerifyDateColumn
                + ", iswfcontrolled, csource";
            if (SharesTable(kind.StType))
            {
                sql = sql + ", cVouchType";
            }
            else if (kind.StType == "18")
            {
                sql = sql + ", cWhCode, cCVType";
            }
            else if (kind.StType == "62")
            {
                sql = sql + ", cCloser" + RequestCols();
            }
            else if (MaterialApp.Handles(kind))
            {
                sql = sql + MaterialApp.HeadCols();
            }
            return sql + " from " + kind.HeadTable + " h where h." + kind.IdColumn + "=?";
        }

        // 调拨申请单：关闭行、已生成调拨的累计数量、调拨单行 iTRIds 指向本单（TransVouchs.iTRIds = 申请单行 autoID）。
        static string RequestCols()
        {
            return ", (select count(*) from ST_AppTransVouchs b where b.ID=h.ID"
                + " and nullif(ltrim(rtrim(b.cBCloser)), N'') is not null) as closed_lines"
                + ", (select count(*) from ST_AppTransVouchs b where b.ID=h.ID and isnull(b.iTvSumQuantity, 0)<>0) as summed"
                + ", (select count(*) from TransVouchs t inner join ST_AppTransVouchs b on b.autoID=t.iTRIds"
                + " where b.ID=h.ID) as down";
        }

        // 修改、删除、弃审共用：调拨申请单已关闭或已生成调拨单、领料申请单已关闭或已出库时拒绝。
        // 其他两类没有下游闸门（生成的 08/09 另查）。
        internal static void RefuseEdit(VoucherKind kind, Dictionary<string, object> head)
        {
            if (StockLimit.Handles(kind))
            {
                StockLimit.RefuseClosed(head);
                return;
            }
            if (kind.StType != "62" && !MaterialApp.Handles(kind))
            {
                return;
            }
            if (StockMsg.Col(head, "cCloser").Length > 0 || Count(head, "closed_lines") > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
            if (Count(head, "summed") > 0 || Count(head, "down") > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已有下游单据");
            }
        }

        // 审核前：盘点单要有盘点类型（新增时写入；缺了 U8 报「类型不匹配生单时出错」）。
        internal static void RefuseNoCheckType(VoucherKind kind, Dictionary<string, object> head)
        {
            if (kind.StType == "18" && StockMsg.Col(head, "cCVType").Trim().Length == 0)
            {
                throw new BridgeException(409, "state_mismatch", NoCheckType);
            }
        }

        // 弃审前：形态转换单、组装单、拆卸单、盘点单、不合格品记录单审核生成的其他出入库单若已审核，U8 弃审会失败，先说清楚
        // （08/09 本身也不能单独弃审）。生成的单据按表头 cBusCode = 来源单号、cSource / cBusType 认。
        internal static void RefuseUndo(object conn, VoucherKind kind, Dictionary<string, object> head)
        {
            RefuseEdit(kind, head);
            if (!MakesVouch(kind.StType))
            {
                return;
            }
            RefuseVerified(Made(conn, kind, StockMsg.Col(head, kind.CodeColumn), false));
        }

        // 弃审前和弃审事务里（锁住生成单之后）都用。
        internal static void RefuseVerified(List<StockMade> docs)
        {
            if (docs.Exists(delegate(StockMade made) { return made.Verified; }))
            {
                throw new BridgeException(409, "state_mismatch", "生成的其他出入库单已审核，请先弃审");
            }
        }

        // 来源单据（单号 code）审核生成的其他出入库单，只查该来源会生成的类型（StockMaker.Types）。
        // locked：在事务里按主键逐张加更新锁再读审核人，之后到事务结束别的会话不能审核或修改它们。
        internal static List<StockMade> Made(object conn, VoucherKind kind, string code, bool locked)
        {
            List<StockMade> docs = new List<StockMade>();
            foreach (string name in MadeTypes(kind.StType))
            {
                VoucherKind made = Kinds.Find(name);
                string ids = "select r.ID from " + made.HeadTable + " r where " + MadeFilter(kind.StType) + " and r.cBusCode=?";
                string one = "select r." + made.VerifierColumn + " from " + made.HeadTable + " r"
                    + (locked ? " with (UPDLOCK, ROWLOCK)" : "") + " where r.ID=?";
                foreach (Dictionary<string, object> row in LineCap.QueryAll(conn, ids, new object[] { code }))
                {
                    int id = CoRows.AsId(CoRows.Col(row, "ID"));
                    Dictionary<string, object> head = Rows.One(conn, one, new object[] { id });
                    if (head != null)
                    {
                        docs.Add(new StockMade(made, id, StockMsg.Col(head, made.VerifierColumn).Length > 0));
                    }
                }
            }
            return docs;
        }

        // 08/09 由哪种单据审核生成的唯一认法，按此顺序判断。MadeBy、弃审、单据追溯、来源单据筛选和排程锁键共用。
        internal const string TransferSt = "12";
        const string OutName = "other_out";
        const string InName = "other_in";
        static readonly string[] Both = new string[] { OutName, InName };

        static readonly StockMaker[] Makers = new StockMaker[]
        {
            new StockMaker(TransferSt, "调拨单", Both, "%调拨%", "%调拨%"),
            new StockMaker("15", "形态转换单", Both, "%形态转换%", "%转换%"),
            new StockMaker("13", "组装单", Both, "组装%", "组装%"),
            new StockMaker("14", "拆卸单", Both, "拆卸%", "拆卸%"),
            new StockMaker("18", "盘点单", Both, "%盘点%", "%盘盈%", "%盘亏%"),
            new StockMaker(StockScrap.RecordSt, StockScrap.RecordTitle, new string[] { OutName }, "不合格品%", "不合格品%"),
            // 分单生成材料出库单（不是审核）；MadeBy 只认其他出入库单，材料出库单的闸门由 U8 自己给。
            new StockMaker(StockLimit.St, StockLimit.Title, new string[] { "material_out" }, StockLimit.Source)
        };

        static StockMaker MakerOf(string st)
        {
            return Array.Find(Makers, delegate(StockMaker m) { return m.St == st; });
        }

        // 该来源单据审核会生成的单据类型；不生单的类型为空。
        internal static string[] MadeTypes(string st)
        {
            StockMaker maker = MakerOf(st);
            return maker == null ? new string[0] : maker.Types;
        }

        // 排程锁键 "made:<生成类型>"：来源单据弃审会删除生成单，但生成单主键入队前查不到；
        // 弃审来源单据、写入其他出入库单都持这把键，两者串行。其余请求为空。
        internal static string[] MadeLocks(WorkItem item)
        {
            if (item.Type == null || !WriteGate.IsWrite(item.Path))
            {
                return new string[0];
            }
            string name = item.Type.Name;
            string[] types = Array.IndexOf(Both, name) >= 0 ? new string[] { name }
                : item.Path == V + "verify" && item.Action == "unverify" && item.Type.Family == "st" ? MadeTypes(item.Type.StType)
                : new string[0];
            return Array.ConvertAll(types, delegate(string type) { return "made:" + type; });
        }

        // 生成的 08/09 的来源条件（别名 r）。
        internal static string MadeFilter(string st)
        {
            StockMaker maker = MakerOf(st);
            StringBuilder sql = new StringBuilder("(r.cSource like N'").Append(maker.Source).Append('\'');
            foreach (string bus in maker.BusTypes)
            {
                sql.Append(" or r.cBusType like N'").Append(bus).Append('\'');
            }
            return sql.Append(')').ToString();
        }

        static bool Matches(StockMaker maker, Dictionary<string, object> head)
        {
            string bus = StockMsg.Col(head, "cBusType");
            return Like(StockMsg.Col(head, "cSource"), maker.Source)
                || Array.Exists(maker.BusTypes, delegate(string pattern) { return Like(bus, pattern); });
        }

        static bool Like(string text, string pattern)
        {
            string part = pattern.Trim('%');
            if (text == null)
            {
                return false;
            }
            return pattern[0] == '%' ? text.IndexOf(part, StringComparison.Ordinal) >= 0
                : text.StartsWith(part, StringComparison.Ordinal);
        }

        // 读取前：同表的 id 若不是本类型，按不存在处理（不存在的 id 交给 StockCo.Load 报 404）。
        internal static void RefuseOtherAssem(object conn, VoucherKind kind, int id)
        {
            if (!SharesTable(kind.StType))
            {
                return;
            }
            string type = Rows.Scalar(conn, "select cVouchType from " + kind.HeadTable + " where ID=?", new object[] { id });
            if (type != null && type.Trim() != kind.StType)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
        }

        // 本单据（其他入库单、其他出库单）由哪种单据审核生成（Makers）。其他单据返回空串。
        internal static string MadeBy(VoucherKind kind, Dictionary<string, object> head)
        {
            if (kind == null || (kind.StType != "08" && kind.StType != "09"))
            {
                return "";
            }
            StockMaker maker = Array.Find(Makers, delegate(StockMaker m)
            {
                return Array.IndexOf(m.Types, kind.Name) >= 0 && Matches(m, head);
            });
            return maker == null ? "" : maker.Title;
        }

        static int Count(Dictionary<string, object> row, string name)
        {
            return CoRows.AsId(StockMsg.Col(row, name));
        }

        // meta 的必填字段，与 StockDom.MiscHead / MiscBody 的校验一致。
        internal static string[] RequiredHead(VoucherKind kind)
        {
            if (kind.StType == "62")
            {
                return new string[] { "cowhcode", "ciwhcode" };
            }
            if (MaterialApp.Handles(kind))
            {
                return (string[])MaterialApp.RequiredHead.Clone();
            }
            if (StockLimit.Handles(kind))
            {
                return (string[])StockLimit.RequiredHead.Clone();
            }
            if (StockScrap.Is(kind.StType))
            {
                return new string[] { "coutwhcode" };
            }
            return kind.StType == "18" ? new string[] { "cwhcode" } : new string[0];
        }

        internal static string[] RequiredLine(VoucherKind kind)
        {
            if (Assem(kind.StType))
            {
                return new string[] { "cinvcode", "cwhcode", "bavtype", "iavquantity" };
            }
            if (kind.StType == "62")
            {
                return new string[] { "cinvcode", "itvquantity" };
            }
            if (MaterialApp.Handles(kind))
            {
                return (string[])MaterialApp.RequiredLine.Clone();
            }
            if (StockLimit.Handles(kind))
            {
                return (string[])StockLimit.RequiredLine.Clone();
            }
            return new string[] { "cinvcode", StockScrap.Is(kind.StType) ? "iquantity" : "icvcquantity" };
        }
    }
}
