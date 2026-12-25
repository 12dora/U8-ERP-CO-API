using System.Collections.Generic;

namespace U8Co
{
    // 供应商存货调价单用到的查询：所指价格行、档案存在、审核前后的价格表。价格表 Ven_Inv_Price 只由 U8 组件写。
    internal static class PuPriceSql
    {
        const string LockSql = "select count(*) from PU_PriceJustMain with (updlock, holdlock) where id=?";

        const string PriceSql = "select cVenCode as cvencode, cInvCode as cinvcode, convert(varchar(10), dEnableDate, 23) as dstartdate, "
            + "convert(varchar(10), dDisableDate, 23) as denddate, cExch_Name as cexch_name, convert(varchar(5), bPromotion) as bsales, "
            + "cMemo as cbodymemo, cTermCode as ctermcode, convert(varchar(40), convert(decimal(28,6), iLowerLimit)) as fminquantity, "
            + "convert(varchar(40), convert(decimal(28,10), iUnitPrice)) as iunitprice, "
            + "convert(varchar(40), convert(decimal(28,6), iTaxRate)) as itaxrate, "
            + "convert(varchar(40), convert(decimal(28,10), iTaxUnitPrice)) as itaxunitprice, "
            + "convert(varchar(5), iSupplyType) as isupplytype, convert(varchar(5), btaxcost) as btaxcost, "
            + "cfree1, cfree2, cfree3, cfree4, cfree5, cfree6, cfree7, cfree8, cfree9, cfree10 from Ven_Inv_Price where Autoid=?";

        // 审核前锁住本单涉及的价格：各行供应商、存货的价格范围（含还没有价格的），以及变价、删除行所指的价格行。
        // 锁到事务结束，别的连接在此期间不能新增、改动、删除这些价格，审核前后的差异只来自本单。
        const string LockPairSql = "select count(isnull(v.iUnitPrice, 0)) from Ven_Inv_Price v with (updlock, holdlock) "
            + "where exists (select 1 from PU_PriceJustDetail d where d.id=? and d.cinvcode=v.cInvCode and d.cvencode=v.cVenCode)";

        const string LockHitSql = "select count(isnull(v.iUnitPrice, 0)) from Ven_Inv_Price v with (updlock, holdlock) "
            + "where v.Autoid in (select d.ipriceid from PU_PriceJustDetail d where d.id=?)";

        // 由本单明细行插入的价格行（ipriceautoid 记明细 autoid），含以前审核插入后保留下来的。
        const string MadeSql = "select convert(varchar(20), n.ipriceautoid) as line_id, convert(varchar(20), n.Autoid) as price_id "
            + "from Ven_Inv_Price n where n.ipriceautoid in (select d.autoid from PU_PriceJustDetail d where d.id=?) "
            + "order by n.Autoid";

        // 变价、删除行所指的价格行已不在价格表里：组件照样审核成功但什么都不做，由桥先拒绝。
        const string LostSql = "select top 1 convert(varchar(20), d.ivouchrowno) as row_no, convert(varchar(20), d.ipriceid) as price_id "
            + "from PU_PriceJustDetail d where d.id=? and d.operationtype in (N'1', N'2') "
            + "and not exists (select 1 from Ven_Inv_Price v where v.Autoid=d.ipriceid) order by d.autoid";

        const string EffectSql = "select convert(varchar(20), d.autoid) as line_id, d.operationtype as op, "
            + "convert(varchar(20), v.Autoid) as kept, convert(varchar(20), d.ipriceid) as price_id "
            + "from PU_PriceJustDetail d left join Ven_Inv_Price v on v.Autoid=d.ipriceid where d.id=? order by d.autoid";

        // 勾了自动失效的新增行所对供应商、存货的未失效价格。
        const string OpenSql = "select convert(varchar(20), v.Autoid) as price_id from Ven_Inv_Price v where v.dDisableDate is null "
            + "and exists (select 1 from PU_PriceJustDetail d where d.id=? and d.bEndPriceList=1 and d.operationtype=N'0' "
            + "and d.cvencode=v.cVenCode and d.cinvcode=v.cInvCode) order by v.Autoid";

        const string EndedSql = "select convert(varchar(20), v.Autoid) as price_id from Ven_Inv_Price v where v.dDisableDate is not null "
            + "and exists (select 1 from PU_PriceJustDetail d where d.id=? and d.bEndPriceList=1 "
            + "and d.cvencode=v.cVenCode and d.cinvcode=v.cInvCode) order by v.Autoid";

        // {字段, 名称, 存在性查询}
        static readonly string[][] Refs = new string[][]
        {
            new string[] { "cvencode", "供应商", "select top 1 cVenCode from Vendor where cVenCode=?" },
            new string[] { "cinvcode", "存货", "select top 1 cInvCode from Inventory where cInvCode=?" },
            new string[] { "cexch_name", "币种", "select top 1 cexch_name from foreigncurrency where cexch_name=?" }
        };

        internal static void Lock(object conn, int id)
        {
            Rows.Scalar(conn, LockSql, new object[] { id });
        }

        internal static void LockPrices(object conn, int id)
        {
            Rows.Scalar(conn, LockPairSql, new object[] { id });
            Rows.Scalar(conn, LockHitSql, new object[] { id });
        }

        internal static List<Dictionary<string, object>> Made(object conn, int id)
        {
            return LineCap.QueryAll(conn, MadeSql, new object[] { id });
        }

        internal static Dictionary<string, object> PriceRow(object conn, string priceId)
        {
            Dictionary<string, object> row = Rows.One(conn, PriceSql, new object[] { CoRows.AsId(priceId) });
            if (row == null)
            {
                throw new BridgeException(409, "state_mismatch", "供应商存货价格行 " + priceId + " 不存在", "lines.ipriceid");
            }
            return row;
        }

        // 调用方送来的供应商、存货、币种必须在档案里。
        internal static void RequireRefs(object conn, Dictionary<string, string> fields)
        {
            for (int i = 0; i < Refs.Length; i++)
            {
                if (fields.ContainsKey(Refs[i][0])
                    && Rows.Scalar(conn, Refs[i][2], new object[] { fields[Refs[i][0]].Trim() }) == null)
                {
                    throw BridgeException.BadField("lines." + Refs[i][0], Refs[i][1] + " " + fields[Refs[i][0]].Trim() + " 不存在");
                }
            }
        }

        internal static void RequirePrices(object conn, int id)
        {
            Dictionary<string, object> lost = Rows.One(conn, LostSql, new object[] { id });
            if (lost != null)
            {
                throw new BridgeException(409, "state_mismatch", "第 " + CoRows.Col(lost, "row_no") + " 行所指的供应商存货价格行 "
                    + CoRows.Col(lost, "price_id") + " 已不存在，不能审核");
            }
        }

        internal static List<Dictionary<string, object>> Effects(object conn, int id)
        {
            return LineCap.QueryLines(conn, EffectSql, new object[] { id });
        }

        internal static List<int> Open(object conn, int id)
        {
            return Ids(LineCap.QueryAll(conn, OpenSql, new object[] { id }));
        }

        internal static List<int> Ended(object conn, int id)
        {
            return Ids(LineCap.QueryAll(conn, EndedSql, new object[] { id }));
        }

        static List<int> Ids(List<Dictionary<string, object>> rows)
        {
            List<int> ids = new List<int>();
            for (int i = 0; rows != null && i < rows.Count; i++)
            {
                ids.Add(CoRows.AsId(CoRows.Col(rows[i], "price_id")));
            }
            return ids;
        }
    }
}
