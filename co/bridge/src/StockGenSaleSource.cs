using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售出库的来源单据：事务里先锁表头和全部明细行，再读一次；审核和关闭状态、仓库、可出数量、权限都以锁住的行为准，
    // 保存后按同一口径核对累计出库的数量。
    internal static partial class StockGen
    {
        // refuse：U8 参照发货单时不列出的行（同它自己的查询条件）；待检验的行 Insert 不核对，也在这里拒绝。
        // 成套件子件、待检验只对蓝字：U8 参照退货单时照样生成（MakeOutVouch 实测）。
        const string OpenLinesCols = "select convert(varchar(20), d.iDLsID) as line, isnull(d.cWhCode,'') as wh,"
            + " convert(varchar(40), isnull(d.iQuantity,0)) as qty, convert(varchar(40), isnull(d.fOutQuantity,0)) as outq,"
            + " convert(varchar(40), convert(decimal(20,6), isnull(i.fOutExcess,0))) as excess,"
            + " case when isnull(d.cSCloser,'')='' then '0' else '1' end as closed,"
            + " case when isnull(d.cWhCode,'')='' then 'wh' when isnull(i.bInvType,0)=1 or isnull(i.bService,0)=1 then 'inv'"
            + " when isnull(h.bReturnFlag,0)=0 and isnull(d.cParentCode,'')<>'' then 'kit' when isnull(h.bFirst,0)=1 and isnull(d.bIsSTQc,0)=0 then 'first'"
            + " when isnull(d.bSettleAll,0)=1 then 'settled' when isnull(h.bReturnFlag,0)=0 and isnull(d.bQANeedCheck,0)=1 then 'qa' else '' end as refuse";
        const string OpenLinesFrom = " inner join DispatchList h on h.DLID=d.DLID left join Inventory i on i.cInvCode=d.cInvCode"
            + " where d.DLID=? order by d.iDLsID";
        const string OpenLinesSql = OpenLinesCols + " from DispatchLists d with (updlock)" + OpenLinesFrom;
        // 按来源行聚合（同基线）；wrong 为该来源行上数量为正的出库明细条数（红字方向相反，见 MadeOf）。
        const string MadeSql = "select convert(varchar(20), iDLsID) as line, convert(varchar(40), sum(isnull(iQuantity,0))) as qty,"
            + " sum(case when round(isnull(iQuantity,0), 6) > 0 then 1 else 0 end) as wrong"
            + " from rdrecords32 where ID=? group by iDLsID";
        // 回读按来源行聚合的行数上限；超过时结果可能被截断，不能据此结算。
        const int MadeCap = 5000;

        // 一个来源行。Qty、Out 是剩余口径（SrcQty，红字取绝对值），Raw 是 fOutQuantity 原值，回写核对按它（OutMoved）。
        sealed class OutSrc
        {
            public decimal Qty;
            public decimal Out;
            public decimal Raw;
            // 最多可以出到的累计数量。
            public decimal Limit;
            public bool Closed;
            public string Wh = "";

            // 还没出库的数量。
            public decimal Rest
            {
                get { return Qty - Out; }
            }

            // U8 不参照的原因（RefuseText），空串为可以参照。
            public string Refuse = "";
        }

        // 事务里最先做的一步：锁住来源单据，读一次，按锁住的行解析请求、定做法，并做完取号之前的全部核对。
        // 锁先于 Floor，来源单据在别的会话并发生成的出库单不会混入 Made。
        static void LockSource(OutPart job, object[] lines)
        {
            WorkContext ctx = job.Ctx;
            object conn = ctx.Conn;
            Dictionary<string, object> header = Rows.One(conn, DispSql, new object[] { job.DlId });
            job.Before = OpenLines(conn, job);
            if (job.Sign < 0)
            {
                // 开始事务之前查过一次；单据和授权在等锁期间都可能改过：重读授权，按锁住的单据再查，然后才带出来源信息。
                PermCheck.Reload(ctx);
                PermRead.Require(ctx, job.Src, job.DlId);
            }
            RefuseDispatch(header, job.Sign);
            job.Info = OutLineInfo(conn, job.DlId);
            job.Whole = lines == null || lines.Length == 0;
            job.ByRow = !job.Whole || Touched(job.Before);
            OutAsk sent = job.Whole ? null : ParseOut(job.Before, lines, ctx.Item.Positions);
            job.Want = job.Whole ? WholeWant(job.Before, job.Sign) : sent.Want;
            CheckGenOutExtras(conn, sent);
            RefuseRed(job, sent);
            if (job.ByRow)
            {
                job.Ask = sent ?? AskOf(job.Want, job.Before);
                CheckOutRows(job);
            }
            job.Floor = MaxOut(conn, job.Kind, job.DlId);
        }

        // 按来源行新增的核对：日期所在月份、序列号、现存量按哪条结存算、批号货位。红字入库不查可用量。
        static void CheckOutRows(OutPart job)
        {
            if (job.Head.Date == null)
            {
                RequireOutMonth(job.Ctx, OutDate(job));
            }
            CheckOutSerials(job);
            CheckOutStock(job);
        }

        // 有行出过一部分（含全部）或已关闭：MakeOutVouch 会照整行再出一次，不能用。
        static bool Touched(Dictionary<int, OutSrc> open)
        {
            foreach (OutSrc src in open.Values)
            {
                if (src.Raw != 0m || src.Closed)
                {
                    return true;
                }
            }
            return false;
        }

        static void RefuseSource(OutSrc src)
        {
            if (src.Closed)
            {
                throw new BridgeException(409, "state_mismatch", "明细行已关闭");
            }
            if (src.Refuse.Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", RefuseText(src.Refuse));
            }
        }

        static string RefuseText(string why)
        {
            switch (why)
            {
                case "wh": return "发货单行没有仓库，不能生成销售出库单";
                case "inv": return "该行存货不管库存（折扣或应税劳务），不能生成销售出库单";
                case "kit": return "该行是成套件的子件，U8 不按它生成销售出库单";
                case "first": return "期初发货单的该行不是库存期初，不能生成销售出库单";
                case "settled": return "该行已结算完毕，不能再生成销售出库单";
                default: return "该行需要发货检验，可出数量以检验合格数量为准，请在 U8 客户端参照生成销售出库单";
            }
        }

        static void RefuseOver(decimal want, OutSrc src)
        {
            if (StockUnits.QtyOver(want, src.Limit - src.Out))
            {
                throw new BridgeException(409, "state_mismatch", "超过可生单数量");
            }
        }

        // 可出的累计数量：发货数量；请求 allow_over_dispatch 且选项 ST.bOverDispOut 打开时是发货数量 ×（1 + 存货的出库超额上限 fOutExcess）。
        static decimal OutLimit(decimal qty, decimal excess, bool over)
        {
            return over && excess > 0m ? qty * (1m + excess) : qty;
        }

        static Dictionary<int, OutSrc> OpenLines(object conn, OutPart job)
        {
            int sign = job.Sign;
            bool over = job.Ctx.Item.AllowOverDispatch && AccOption.Bool(conn, "ST", "bOverDispOut", false);
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, OpenLinesSql, new object[] { job.DlId });
            Dictionary<int, OutSrc> map = new Dictionary<int, OutSrc>();
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                OutSrc src = new OutSrc();
                src.Qty = SrcQty(DecOf(CoRows.Col(rows[i], "qty")), sign);
                src.Raw = DecOf(CoRows.Col(rows[i], "outq"));
                src.Out = SrcQty(src.Raw, sign);
                src.Limit = OutLimit(src.Qty, DecOf(CoRows.Col(rows[i], "excess")), over);
                src.Closed = CoRows.Col(rows[i], "closed") == "1";
                src.Wh = CoRows.Col(rows[i], "wh");
                src.Refuse = CoRows.Col(rows[i], "refuse");
                map[CoRows.AsId(CoRows.Col(rows[i], "line"))] = src;
            }
            return map;
        }

        // 整单应出：一次都没出过时是 MakeOutVouch 要出的全部；否则蓝字只含 U8 可以参照的行，红字有剩余而不能参照的行使整张请求失败。没有可出的 409。
        static Dictionary<int, decimal> WholeWant(Dictionary<int, OutSrc> open, int sign)
        {
            bool touched = Touched(open);
            Dictionary<int, decimal> want = Remaining(open, touched && sign > 0);
            if (touched && sign < 0)
            {
                foreach (int line in want.Keys)
                {
                    RefuseSource(open[line]);
                }
            }
            if (want.Count == 0)
            {
                throw new BridgeException(409, "state_mismatch", "没有可出库数量");
            }
            return want;
        }

        // 每行 iQuantity − fOutQuantity，不大于 0 的行和已关闭的行不出；skip 时 U8 不参照的行也不出。
        static Dictionary<int, decimal> Remaining(Dictionary<int, OutSrc> open, bool skip)
        {
            Dictionary<int, decimal> want = new Dictionary<int, decimal>();
            foreach (KeyValuePair<int, OutSrc> kv in open)
            {
                if (kv.Value.Rest > 0m && !kv.Value.Closed && !(skip && kv.Value.Refuse.Length > 0))
                {
                    want[kv.Key] = kv.Value.Rest;
                }
            }
            return want;
        }

        // 新出库单按发货行汇总的数量（请求连接，同一事务内读），按出库方向（OutQty）：方向与来源一致时为正。
        // 在 SQL 里按来源行聚合；红字同一来源行上有方向相反的明细（wrong）即拒绝，正、负明细不能互相抵消。
        // 聚合行数超过 MadeCap 时不据截断的数据结算，直接失败回滚。
        static Dictionary<int, decimal> MadeOf(object conn, List<int> ids, int sign)
        {
            Dictionary<int, decimal> made = new Dictionary<int, decimal>();
            for (int i = 0; i < ids.Count; i++)
            {
                List<Dictionary<string, object>> rows = Rows.Query(conn, MadeSql, new object[] { ids[i] }, MadeCap + 1);
                if (rows != null && rows.Count > MadeCap)
                {
                    throw new BridgeException(409, "u8_rejected", "销售出库单的来源行数超过回读上限，无法核对生成数量");
                }
                for (int j = 0; rows != null && j < rows.Count; j++)
                {
                    if (sign < 0 && DecOf(CoRows.Col(rows[j], "wrong")) > 0m)
                    {
                        throw new BridgeException(409, "u8_rejected", "U8 生成的销售出库单数量方向与退货单不符");
                    }
                    int line = CoRows.AsId(CoRows.Col(rows[j], "line"));
                    decimal have;
                    made.TryGetValue(line, out have);
                    made[line] = have + OutQty(DecOf(CoRows.Col(rows[j], "qty")), sign);
                }
            }
            return made;
        }

        // 每个来源行：带符号的 fOutQuantity = 基线 + 方向 × 应出。累计件数 fOutNum 不核对：U8 按每张出库单取四位小数累加（u8-notes §8）。
        static void CheckLines(OutPart job, object conn)
        {
            Dictionary<int, OutSrc> now = OpenLines(conn, job);
            foreach (KeyValuePair<int, OutSrc> kv in job.Before)
            {
                decimal plus;
                job.Want.TryGetValue(kv.Key, out plus);
                OutSrc cur;
                if (!now.TryGetValue(kv.Key, out cur) || !OutMoved(cur.Raw, kv.Value.Raw, plus, job.Sign))
                {
                    throw new BridgeException(409, "u8_rejected",
                        job.Title() + "行 " + kv.Key.ToString(CultureInfo.InvariantCulture) + " 的累计出库数量与请求不符");
                }
            }
        }
    }
}
