using System.Collections.Generic;

namespace U8Co
{
    // 发货单参照销售订单的来源核对：一张（id + lines）或多张（GenSources）是同一条路径。每张订单已审核、未关闭，行属于所在订单、
    // 请求内不重复、未关闭，数量不超过该订单行剩余；保存的事务里锁住各订单再核对一次（LockOrders）。请求用 sources 时先核对操作员
    // 对每张订单的读取权限（PermRead）。表头只有一套，照第一张订单抄；U8 的 VoucherCO_SA.Save 不核对各行的订单是否一致
    // （实测：另一客户的订单行也照存），所以会带进表头的下列列由桥要求与第一张相同，不同 409。
    // 不在条件内、取第一张的：业务员（U8 客户端同样取第一张，各订单可以不同）、表头自定义项、联系人等；行上的税率、价格、订单号、订单行号取各行自己的订单。
    internal static partial class SaleGen
    {
        const string ErrSourceMismatch = "source_mismatch";
        const string HeadLockSql = "select cSOCode, cVerifier, cCloser from SO_SOMain with (updlock, holdlock) where ID=?";
        const string LineLockSql = "select iSOsID, iQuantity, iFHQuantity, cSCloser from SO_SODetails with (updlock, holdlock) where iSOsID=?";
        // {参照视图 sale_RefSOVouch_T 的列, 按数值比较时为 n、按是否比较时为 b, 名称}：比的就是抄进发货单表头的值。
        static readonly string[][] SoParty = new string[][] {
            new string[] { "ccuscode", "", "客户" },
            new string[] { "cexch_name", "", "币种" },
            new string[] { "iexchrate", "n", "汇率" },
            new string[] { "itaxrate", "n", "表头税率" },
            new string[] { "cbustype", "", "业务类型" },
            new string[] { "cstcode", "", "销售类型" },
            new string[] { "bcashsale", "b", "现款结算" },
            new string[] { "cdepcode", "", "部门" },
            new string[] { "cinvoicecompany", "", "开票单位" },
            new string[] { "cpaycode", "", "付款条件" },
            new string[] { "cgatheringplan", "", "收付款协议" },
            new string[] { "csccode", "", "发运方式" },
            new string[] { "caddcode", "", "收货地址编码" },
            new string[] { "ccusoaddress", "", "收货地址" }
        };

        static ShipLine[] PlanOrders(WorkContext ctx, GenSource[] sources, out string headCode)
        {
            object conn = ctx.Conn;
            WorkItem item = ctx.Item;
            bool asked = MultiSource(item);
            List<ShipLine> plan = new List<ShipLine>();
            Dictionary<int, bool> seen = new Dictionary<int, bool>();
            Dictionary<string, object> first = null;
            string firstCode = null;
            GenSources.Each(item, sources, delegate(GenSource one)
            {
                if (asked)
                {
                    PermRead.Require(ctx, item.Source, one.Id);
                }
                string code = OpenOrder(conn, HeadSql, one.Id);
                if (sources.Length > 1)
                {
                    Dictionary<string, object> party = Rows.One(conn, RefHead, new object[] { one.Id });
                    first = first ?? party;
                    RequireSameOrder(first, party);
                }
                firstCode = firstCode ?? code;
                Dictionary<int, Dictionary<string, object>> body = IndexLines(conn, one.Id);
                GenSources.EachLine(item, one.Lines, delegate(object raw)
                {
                    ShipLine line = ReadLine(raw, body, seen);
                    line.SoCode = code;
                    plan.Add(line);
                });
            });
            headCode = firstCode;
            return plan.ToArray();
        }

        // 请求用的是 sources（一张也算）；单张的 id + lines 时为 false。
        static bool MultiSource(WorkItem item)
        {
            return item != null && item.GenSources != null;
        }

        // 保存前的事务里（FreshSpec.Before）：锁住各来源订单和请求的行，重核订单仍已审核、未关闭，行未关闭、剩余数量仍够。
        // 桥自己的单据锁挡不住 U8 客户端，选项「超订单发货」放开时 Save 也不拒绝。plan 按来源顺序逐行排列（PlanOrders）。
        static StockCheck LockOrders(WorkItem item, GenSource[] sources, ShipLine[] plan)
        {
            return delegate(object conn)
            {
                int at = 0;
                GenSources.Each(item, sources, delegate(GenSource one)
                {
                    OpenOrder(conn, HeadLockSql, one.Id);
                    GenSources.EachLine(item, one.Lines, delegate(object raw)
                    {
                        ShipLine line = plan[at];
                        at++;
                        RefuseShort(Rows.One(conn, LineLockSql, new object[] { line.LineId }), line.Qty);
                    });
                });
            };
        }

        // 纯核对（--selftest 用）：加锁重读的订单行。
        internal static void RefuseShort(Dictionary<string, object> row, decimal qty)
        {
            if (row == null)
            {
                throw new BridgeException(409, "state_mismatch", "销售订单行不存在");
            }
            RefuseClosedLine(row);
            RefuseOverLeft(row, qty);
        }

        static void RefuseClosedLine(Dictionary<string, object> row)
        {
            if (CoRows.Col(row, "cSCloser").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已关闭");
            }
        }

        static void RefuseOverLeft(Dictionary<string, object> row, decimal qty)
        {
            if (StockUnits.QtyOver(qty, Remain(row, "iFHQuantity")))
            {
                throw new BridgeException(409, "state_mismatch", "超过可生单数量");
            }
        }

        // 表体核对字段的路径：请求用 sources 时是 sources.<i>.lines.<j>。
        static List<InvPinLine> SoPinLines(WorkItem item, ShipLine[] plan)
        {
            List<InvPinLine> lines = PinLines(plan);
            for (int i = 0; MultiSource(item) && i < lines.Count; i++)
            {
                lines[i].At = GenSources.RowPath(item, i);
            }
            return lines;
        }

        static bool SameParty(Dictionary<string, object> first, Dictionary<string, object> other, string col, string how)
        {
            if (how == "b")
            {
                return CoRows.FlagOf(first, col) == CoRows.FlagOf(other, col);
            }
            string a = CoRows.Col(first, col);
            string b = CoRows.Col(other, col);
            return how == "n" ? Dec(a) == Dec(b) : Same(a, b);
        }

        // 纯比较（--selftest 用）：不同的列一次列全，message 写名称，detail.fields 写列名。
        // 不带两边的值：操作员可能读不了来源单据。
        internal static void RequireSameOrder(Dictionary<string, object> first, Dictionary<string, object> other)
        {
            if (first == null || other == null)
            {
                throw new BridgeException(409, "state_mismatch", "参照视图没有该销售订单");
            }
            List<string> names = new List<string>();
            List<object> fields = new List<object>();
            for (int i = 0; i < SoParty.Length; i++)
            {
                if (!SameParty(first, other, SoParty[i][0], SoParty[i][1]))
                {
                    fields.Add(SoParty[i][0]);
                    names.Add(SoParty[i][2]);
                }
            }
            if (fields.Count == 0)
            {
                return;
            }
            Dictionary<string, object> detail = new Dictionary<string, object>();
            detail["reason"] = ErrSourceMismatch;
            detail["fields"] = fields.ToArray();
            throw new BridgeException(409, "state_mismatch",
                "来源订单的" + string.Join("、", names.ToArray()) + "须与" + PuGenSame.FirstSource + "相同").WithDetail(detail);
        }
    }
}
