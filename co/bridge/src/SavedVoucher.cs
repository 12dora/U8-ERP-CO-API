using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 认一次新增 / 生单保存的新单（SavedVoucher.Settle）要的输入。
    internal sealed class SavedAsk
    {
        // 单据类型（ListKinds 的名字）：表头表、主键、单号列、类型条件、制单人列都从它来。
        internal string KindName = "";
        // U8 保存调用给的新主键（SavedVoucher.IdOf）；0 表示没给。
        internal int Id;
        // 主键从哪来：slot（by-ref 新主键槽）、dom（表头 DOM 主键属性）、fallback（兜底查询）；记进审计（Settle）。
        internal string Source = "";
        // 保存调用之前在同一连接上取的最大主键（SavedVoucher.MaxBefore）；小于 0 表示没取，不走兜底。
        internal int MaxBefore = -1;
        // 兜底时收窄：表头 DOM 上的制单人（属性名取自 ListKinds 的制单人列），空串不收窄。
        internal string Maker = "";
        // 保存的表头 DOM 是红字（breturnflag）：蓝字、红字共用一个类型的单据（销售发票）按它核对保存结果。
        internal bool Red;
        // 请求的采购发票类型（PuBillType）：三种发票同一个类型名，按它核对保存结果；其他单据为空串。
        internal string BillType = "";
        // 认定后：库里该主键的单号。
        internal string SavedCode = "";
    }

    // 新增、生单保存之后认新单（SoSave.SaveNew / SaveFresh 共用）：
    // - 主键只认 U8 保存调用给的（by-ref 新主键槽，其次表头 DOM 的主键属性），单号按主键从库里读回，不用保存前取到的号；
    // - 该主键的单据必须属于本类型（TypeCond：ListKinds 的类型条件，另加 SaveConds 里只用于保存核对的条件），
    //   不属于时 409 u8_rejected（事务还在时回滚）；
    // - 保存调用没给主键时才兜底：调用前最大主键之后、本类型、（读得到时）本制单人，恰好一张才认，否则 409。
    // 从不按保存前的单号回查：号已被占用时 U8 保存会自行改用下一个空号，而同表的两个类型（如蓝字 / 红字）共用一套编号，
    // 按旧号回查会认到另一张已有的单据。
    internal static class SavedVoucher
    {
        // 兜底查询最多等锁的毫秒数（只作用于那一条语句，之后恢复连接原值）。
        internal const int FallbackWaitMs = 5000;

        // 蓝字销售发票（cVouchType 专用 26、普通 27，bReturnFlag 为 0 或空）。sale_invoice 的列表定义同时列红蓝，没有类型条件。
        internal const string BlueInvoice = "h.cVouchType IN (N'26', N'27') AND ISNULL(h.bReturnFlag, 0) = 0";

        // 红字销售发票（先开票的红字发票，cVouchType 同蓝字）。
        internal const string RedInvoice = "h.cVouchType IN (N'26', N'27') AND ISNULL(h.bReturnFlag, 0) = 1";

        const string PurchaseInvoice = "purchase_invoice";

        // 只用于保存核对的类型条件（别名 h），{ 蓝字, 红字 }：列表定义里该类型不分（列表要同时列出两种），保存时按表头红蓝取其一。
        static readonly Dictionary<string, string[]> SaveConds = BuildSaveConds();

        static Dictionary<string, string[]> BuildSaveConds()
        {
            Dictionary<string, string[]> map = new Dictionary<string, string[]>(StringComparer.Ordinal);
            map["sale_invoice"] = new string[] { BlueInvoice, RedInvoice };
            return map;
        }

        // 保存之前调用（同一连接、同一事务）。类型没有列表定义时 -1（不兜底）。
        // 只是兜底的下界：不带锁读（NOLOCK），免得等别的会话未提交的新增。
        internal static int MaxBefore(object conn, string kindName)
        {
            ListKind kind = ListKinds.Find(kindName);
            if (kind == null)
            {
                return -1;
            }
            int id;
            if (TryInt(Rows.Scalar(conn, MaxSql(kind), new object[0]), out id) && id >= 0)
            {
                return id;
            }
            return -1;
        }

        // U8 给的新主键：by-ref 槽优先，其次表头 DOM 的主键属性（idAttr 为空不读）。读不到 0。
        internal static int IdOf(object slot, object head, string idAttr)
        {
            string source;
            return IdOf(slot, head, idAttr, out source);
        }

        static int IdOf(object slot, object head, string idAttr, out string source)
        {
            source = "slot";
            int id = CoRows.AsId(slot);
            if (id > 0 || head == null || string.IsNullOrEmpty(idAttr))
            {
                return id;
            }
            source = "dom";
            return CoRows.AsId(DomAttr(head, idAttr));
        }

        // 保存之后组一份 SavedAsk：主键见 IdOf，兜底的制单人取表头 DOM 上本类型制单人列同名的属性（MakerOf）。
        internal static SavedAsk Ask(string kindName, object slot, object head, string idAttr, int maxBefore)
        {
            SavedAsk ask = new SavedAsk();
            ask.KindName = kindName ?? "";
            string source;
            ask.Id = IdOf(slot, head, idAttr, out source);
            ask.Source = ask.Id > 0 ? source : "";
            ask.MaxBefore = maxBefore;
            ask.Maker = MakerOf(ListKinds.Find(ask.KindName), head);
            ask.Red = head != null && Values.Flag(DomAttr(head, "breturnflag"));
            return ask;
        }

        // 保存之后、提交之前调用。返回新主键，ask.SavedCode 是库里的单号。认不出或类型不符：事务还在时 409 u8_rejected
        // （调用方回滚），U8 已自行提交时 504 outcome_unknown（StockCall.AfterCheck）。
        internal static int Settle(object conn, WorkItem item, SavedAsk ask)
        {
            int id = 0;
            StockCall.AfterCheck(conn, item, delegate(object c) { id = Resolve(c, ask); }, "新单 " + ask.KindName);
            CoRows.Note(item, Note(ask, id));
            return id;
        }

        // 保存调用之后、提交之前认新单：主键属性取类型的主键列。返回值带认定的主键（Id）和库里的单号（SavedCode）。
        internal static SavedAsk Confirm(WorkContext ctx, string kindName, object slot, object head, int maxBefore)
        {
            VoucherKind kind = Kinds.Find(kindName);
            SavedAsk ask = Ask(kindName, slot, head, kind == null ? "" : kind.IdColumn, maxBefore);
            ask.Id = Settle(ctx.Conn, ctx.Item, ask);
            return ask;
        }

        // 采购发票：另按请求的发票类型核对新单，兜底查询也只找这一种。
        internal static SavedAsk ConfirmInvoice(WorkContext ctx, string billType, object slot, object head, int maxBefore)
        {
            SavedAsk ask = Ask(PurchaseInvoice, slot, head, Kinds.Find(PurchaseInvoice).IdColumn, maxBefore);
            ask.BillType = billType;
            ask.Id = Settle(ctx.Conn, ctx.Item, ask);
            return ask;
        }

        // 把认新单接到库存 Insert（USERPCO.VoucherCO，新主键槽是第 7 个参数）的事务里：调用前取最大主键，保存后、at 原有核对之前
        // 认定新单，主键写回参数槽，后面的核对、预演、幂等登记都用它。返回值在 at 执行之后带认定的主键（Id）和库里的单号（SavedCode）。
        // mark 为 false：一次请求保存多张新单，由调用方登记幂等台账。
        internal static SavedAsk Track(StockAt at, WorkItem item, VoucherKind kind, object domH, bool mark = true)
        {
            SavedAsk done = new SavedAsk();
            StockCheck before = at.Before;
            StockCheck after = at.After;
            int max = -1;
            at.Before = delegate(object conn)
            {
                max = MaxBefore(conn, kind.Name);
                if (before != null)
                {
                    before(conn);
                }
            };
            at.After = delegate(object conn)
            {
                SavedAsk ask = Ask(kind.Name, at.Args[6], domH, kind.IdColumn, max);
                done.Id = Settle(conn, item, ask);
                done.SavedCode = ask.SavedCode;
                at.Args[6] = done.Id;
                if (mark)
                {
                    IdemMark.Result(kind.Name, done.Id, done.SavedCode);
                }
                if (after != null)
                {
                    after(conn);
                }
            };
            return done;
        }

        // 审计：「新单 <类型> <主键> <单号>（主键来自 slot|dom|fallback）」。
        internal static string Note(SavedAsk ask, int id)
        {
            return "新单 " + ask.KindName + " " + Id(id) + " " + ask.SavedCode + "（主键来自 " + ask.Source + "）";
        }

        internal static int Resolve(object conn, SavedAsk ask)
        {
            ListKind kind = ListKinds.Find(ask.KindName);
            if (kind == null)
            {
                throw new BridgeException(500, "internal", "单据类型没有列表定义：" + ask.KindName);
            }
            int id = ask.Id;
            if (id <= 0)
            {
                id = Fallback(conn, kind, ask);
                ask.Source = "fallback";
            }
            if (id <= 0)
            {
                throw new BridgeException(409, "u8_rejected", "U8 保存后未能确定新单据的标识");
            }
            Dictionary<string, object> row = Rows.One(conn, ReadSql(kind, ask), new object[] { id });
            if (row == null)
            {
                throw new BridgeException(409, "u8_rejected", "U8 保存后未能读取新单据（标识 " + Id(id) + "）");
            }
            ask.SavedCode = CoRows.Col(row, "code").Trim();
            if (CoRows.Col(row, "own") != "1")
            {
                throw new BridgeException(409, "u8_rejected", "U8 保存的单据（标识 " + Id(id) + "，单号 " + ask.SavedCode
                    + "）不是本类型 " + ask.KindName);
            }
            return id;
        }

        // 兜底：调用前最大主键之后、本类型、（读得到时）本制单人，恰好一张（Pick）。
        static int Fallback(object conn, ListKind kind, SavedAsk ask)
        {
            if (ask.MaxBefore < 0)
            {
                return 0;
            }
            List<object> args = new List<object>();
            args.Add(ask.MaxBefore);
            string sql = FallbackSql(kind, ask, args);
            return Pick(QueryWait(conn, sql, args.ToArray()));
        }

        // 恰好一行才认；0 行、2 行都不认（0）。
        internal static int Pick(List<Dictionary<string, object>> rows)
        {
            return rows != null && rows.Count == 1 ? CoRows.AsId(CoRows.Col(rows[0], "id")) : 0;
        }

        // 带锁等待上限跑兜底查询：先记下连接原来的 LOCK_TIMEOUT，查完恢复。查询出错（如等锁超时 1222，只中止这一句）
        // 一律转成 409 u8_rejected，由调用方回滚（事务还在时）或改报 504（已提交时）；恢复 LOCK_TIMEOUT 失败不盖过原错误。
        static List<Dictionary<string, object>> QueryWait(object conn, string sql, object[] args)
        {
            int keep;
            if (!TryInt(Rows.Scalar(conn, LockTimeoutSql, new object[0]), out keep))
            {
                keep = -1;
            }
            GlSql.Exec(conn, "SET LOCK_TIMEOUT " + Id(FallbackWaitMs), new object[0]);
            try
            {
                return Rows.Query(conn, sql, args, 2);
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new BridgeException(409, "u8_rejected", "U8 保存后查找新单失败：" + ex.Message);
            }
            finally
            {
                Restore(conn, keep);
            }
        }

        static void Restore(object conn, int keep)
        {
            try
            {
                GlSql.Exec(conn, "SET LOCK_TIMEOUT " + keep.ToString(CultureInfo.InvariantCulture), new object[0]);
            }
            catch (Exception)
            {
                // 连接已断时恢复不了，也不必恢复；不让它盖过查询本身的错误。
            }
        }

        internal const string LockTimeoutSql = "SELECT CONVERT(varchar(20), @@LOCK_TIMEOUT) AS n";

        internal static string MaxSql(ListKind kind)
        {
            return "SELECT CONVERT(varchar(20), ISNULL(MAX(h." + kind[ListKind.Id] + "), 0)) AS n FROM " + kind[ListKind.Head]
                + " h WITH (NOLOCK)";
        }

        // 一行：单号（code）、是否属于本类型（own，类型没有任何条件时恒为 1）。
        internal static string ReadSql(ListKind kind, SavedAsk ask)
        {
            return "SELECT CONVERT(nvarchar(60), " + kind[ListKind.Code] + ") AS code, CASE WHEN " + TypeCond(kind, ask)
                + " THEN 1 ELSE 0 END AS own FROM " + kind[ListKind.Head] + " h WHERE h." + kind[ListKind.Id] + "=?";
        }

        // args 已有调用前最大主键；给了制单人时追加参数。READPAST：跳过别的会话未提交的行（不脏读，也不等它们的行锁）。
        internal static string FallbackSql(ListKind kind, SavedAsk ask, List<object> args)
        {
            string id = "h." + kind[ListKind.Id];
            string sql = "SELECT TOP 2 CONVERT(varchar(20), " + id + ") AS id FROM " + kind[ListKind.Head] + " h WITH (READPAST) WHERE "
                + id + ">? AND " + TypeCond(kind, ask);
            if (ask.Maker.Length > 0 && kind.Has(ListKind.Maker))
            {
                sql = sql + " AND " + kind[ListKind.Maker] + "=?";
                args.Add(ask.Maker);
            }
            return sql + " ORDER BY " + id;
        }

        // 本类型条件：列表定义的同表类型条件、SaveConds 里保存核对专用的条件、采购发票的发票类型同时成立；都没有时 1=1。
        internal static string TypeCond(ListKind kind, SavedAsk ask)
        {
            List<string> conds = new List<string>();
            if (kind.Has(ListKind.Cond))
            {
                conds.Add("(" + kind[ListKind.Cond] + ")");
            }
            string[] extra;
            if (SaveConds.TryGetValue(kind[ListKind.Name], out extra))
            {
                conds.Add("(" + extra[ask.Red ? 1 : 0] + ")");
            }
            if (PuBillType.Is(ask.BillType))
            {
                conds.Add("h.cPBVBillType = N'" + ask.BillType + "'");
            }
            return conds.Count > 0 ? string.Join(" AND ", conds.ToArray()) : "1=1";
        }

        // 制单人：表头 DOM 上与本类型制单人列（ListKinds，去掉别名 h.）同名的属性；类型没有制单人列或读不到时空串。
        internal static string MakerOf(ListKind kind, object head)
        {
            string attr = MakerAttr(kind);
            return head == null || attr.Length == 0 ? "" : DomAttr(head, attr);
        }

        internal static string MakerAttr(ListKind kind)
        {
            if (kind == null || !kind.Has(ListKind.Maker))
            {
                return "";
            }
            string col = kind[ListKind.Maker].Trim();
            return col.StartsWith("h.", StringComparison.Ordinal) ? col.Substring(2) : col;
        }

        static string DomAttr(object head, string attr)
        {
            try
            {
                return (SoDom.Attr(head, attr) ?? "").Trim();
            }
            catch (Exception)
            {
                return "";
            }
        }

        static bool TryInt(string text, out int value)
        {
            return int.TryParse((text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        static string Id(int id)
        {
            return id.ToString(CultureInfo.InvariantCulture);
        }
    }
}
