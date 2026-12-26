using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 变动单要变的卡片当前版本的事实（调用前查库）。
    internal sealed class FaCardNow
    {
        public string Card = "";
        public string AssetNo = "";
        public int Version;
        public string Input;
        public string Disposed;
        // 当前版本的使用状况、折旧方法、资产类别、使用年限（月）。
        public string Status = "";
        public string Method = "";
        public string TypeCode = "";
        public string Life = "";
        // 工作量信息（只在工作总量调整时读，FaChangeSql.Work）：工作总量 dblCanWork、工作量单位 sWorkUnit、累计工作量
        // fa_WorkLoad 当前年度行（iyear）的 dblWorkT<当前期间>（U8 卡片导出同取这一列），数值是去尾零的文本。
        public string WorkTotal = "";
        public string WorkUnit = "";
        public string WorkDone = "";
        public List<FaDeptRow> Depts = new List<FaDeptRow>();
        public List<FaChangeXml.Source> Sources = new List<FaChangeXml.Source>();
    }

    // 固定资产变动单的查库部分（FaChange）：调用 EAI 之前读卡片当前版本，调用后在新连接上的回读。
    // 表名列名都是常量，调用方的值只进 ? 参数。
    internal static class FaChangeSql
    {
        const string ByAssetSql = "SELECT DISTINCT TOP 3 sCardNum AS c FROM fa_Cards WHERE sAssetNum=?";
        // 同一资产编号下的卡片张数：U8 的变动单只按资产编号定位卡片（报文没有卡片编号），不唯一时可能改到别的卡片（同 FaCardSql.CheckUndo）。
        const string SharedSql = "SELECT COUNT(DISTINCT sCardNum) FROM fa_Cards WHERE sAssetNum=?";
        // 当前版本：卡片编号下 sCardID 最大的一行（每次变动新增一行）。
        const string NowSql = "SELECT TOP 1 sAssetNum AS asset, CONVERT(varchar(12), lOptID) AS opt, CONVERT(varchar(10), dInputDate, 23) AS input,"
            + " CONVERT(varchar(10), dDisposeDate, 23) AS disposed, sStatusID AS st, sDeprMethodID AS method, sTypeNum AS tn,"
            + " CONVERT(varchar(12), lLife) AS life FROM fa_Cards WHERE sCardNum=? ORDER BY sCardID DESC";
        // 折旧方法是否用工作量信息（工作量法）。
        const string NeedWorkSql = "SELECT COUNT(*) FROM fa_Depreciations WHERE sID=? AND bNeedWorkInfo=1";
        // 当前版本的工作量单位、工作总量和卡片在固定资产当前期间的累计工作量：fa_WorkLoad 按卡片、年度一行，
        // dblWorkT0（期初）到 dblWorkT12 是各期末的累计工作量，取当前期间那一列（没有工作量行为 0）。
        // 实测（2026-11-29）：第 9 期改为工作量法给 accwork 10，U8 写 iyear=2026 一行，dblWorkT0 和 dblWorkT9..12 为 10。
        // 参数：期间、年度、卡片编号、版本。
        static readonly string WorkSql = "SELECT ISNULL(c.sWorkUnit, N'') AS u, CONVERT(varchar(40), CONVERT(decimal(28, 6), ISNULL(c.dblCanWork, 0))) AS t,"
            + " CONVERT(varchar(40), CONVERT(decimal(28, 6), ISNULL((SELECT TOP 1 " + PeriodCase("w.dblWorkT")
            + " FROM fa_WorkLoad w WHERE w.sCardNum=c.sCardNum AND w.iyear=?), 0))) AS d"
            + " FROM fa_Cards c WHERE c.sCardNum=? AND c.lOptID=?";
        const string SplitSql = "SELECT sDeptNum AS d, CONVERT(varchar(30), dblScale) AS s, ISNULL(sDeprSubjectNum, N'') AS an,"
            + " ISNULL(sDeprSubjectName, N'') AS ann, ISNULL(sProjectNum, N'') AS pn, ISNULL(sProjectName, N'') AS pnn,"
            + " ISNULL(cItemclsId, N'') AS pc FROM fa_DeptScale WHERE sCardNum=? AND lOptID=? ORDER BY sID";
        const string SourceSql = "SELECT sSourceNum AS n, CONVERT(varchar(30), dblScale) AS s FROM fa_sourcescale WHERE sCardNum=? AND lOptID=? ORDER BY sID";
        const string BaseSql = "SELECT TOP 1 cexch_name AS c FROM foreigncurrency WHERE iotherused=-1";
        // 新变动单：本卡片、本类型、本期间、变动前版本正是调用前的当前版本，且新版本已落在 fa_Cards。
        const string FoundSql = "SELECT TOP 1 v.sNum AS num, CONVERT(varchar(12), v.lOptID) AS opt,"
            + " CONVERT(nvarchar(255), v.sBeforeVoucher) AS b, CONVERT(nvarchar(255), v.sAfterVoucher) AS a FROM fa_Vouchers v"
            + " WHERE v.sCardNum=? AND v.iVoucherType=? AND v.iTransPeriod=? AND v.lPreOptID=?"
            + " AND EXISTS (SELECT 1 FROM fa_Cards c WHERE c.sCardNum=v.sCardNum AND c.lOptID=v.lOptID) ORDER BY v.sNum DESC";

        // 按卡片编号或资产编号找到卡片并读当前版本；不存在 404，资产编号对应多张卡片 409。
        internal static FaCardNow Load(object conn, FaChangeAsk ask)
        {
            string card = ask.Card;
            if (card.Length == 0)
            {
                List<Dictionary<string, object>> rows = Rows.Query(conn, ByAssetSql, new object[] { ask.AssetNo }, 3);
                if (rows.Count == 0)
                {
                    throw NotFound();
                }
                card = Text(rows[0], "c");
            }
            Dictionary<string, object> row = Rows.One(conn, NowSql, new object[] { card });
            if (row == null)
            {
                throw NotFound();
            }
            FaCardNow now = new FaCardNow();
            now.Card = card;
            now.AssetNo = Text(row, "asset");
            now.Version = CoRows.AsId(Text(row, "opt"));
            now.Input = ArcRead.Cell(row, "input");
            now.Disposed = ArcRead.Cell(row, "disposed");
            Attributes(row, now);
            Split(conn, now);
            return now;
        }

        // 变动单可能改到的列（FaChangeValue 比较现值用）。
        static void Attributes(Dictionary<string, object> row, FaCardNow now)
        {
            now.Status = Text(row, "st");
            now.Method = Text(row, "method");
            now.TypeCode = Text(row, "tn");
            now.Life = Text(row, "life");
        }

        // 折旧方法用不用工作量信息。
        internal static bool NeedsWork(object conn, string method)
        {
            return Any(Rows.Scalar(conn, NeedWorkSql, new object[] { method }));
        }

        // CASE ? WHEN 1 THEN <列>1 … WHEN 12 THEN <列>12 ELSE <列>0 END（期间是 ? 参数，不拼动态 SQL）。
        static string PeriodCase(string column)
        {
            StringBuilder sb = new StringBuilder("CASE ?");
            for (int p = 1; p <= 12; p++)
            {
                string n = p.ToString(CultureInfo.InvariantCulture);
                sb.Append(" WHEN ").Append(n).Append(" THEN ").Append(column).Append(n);
            }
            return sb.Append(" ELSE ").Append(column).Append("0 END").ToString();
        }

        // 读当前版本的工作量信息到 now（工作总量调整用）；period 是固定资产当前期间。
        internal static void Work(object conn, FaCardNow now, FaPeriod period)
        {
            object[] args = new object[] { period.Period, period.Year, now.Card, now.Version };
            Dictionary<string, object> row = Rows.One(conn, WorkSql, args);
            if (row == null)
            {
                return;
            }
            now.WorkUnit = Text(row, "u");
            now.WorkTotal = Scale(Text(row, "t"));
            now.WorkDone = Scale(Text(row, "d"));
        }

        static bool Any(string count)
        {
            return count != null && count.Trim() != "0";
        }

        // 资产编号必须非空且只属于这一张卡片：否则 U8 按资产编号定位可能把变动单做到别的卡片上，409，请在 U8 客户端处理。
        // 调用前（部门数据权限之后）查，不通过什么也没做。
        internal static void CheckUnique(object conn, FaCardNow now)
        {
            string count = now.AssetNo.Length == 0 ? null : Rows.Scalar(conn, SharedSql, new object[] { now.AssetNo });
            if (count == null || count.Trim() != "1")
            {
                throw ArcGuard.State("卡片 " + now.Card + " 的资产编号为空或同时被其他卡片使用，U8 按资产编号定位变动单可能改错卡片，请在 U8 客户端处理");
            }
        }

        static BridgeException NotFound()
        {
            return new BridgeException(404, "not_found", "固定资产卡片不存在");
        }

        // 当前版本的使用部门（含折旧科目、项目）与资金来源比例。
        static void Split(object conn, FaCardNow now)
        {
            object[] args = new object[] { now.Card, now.Version };
            foreach (Dictionary<string, object> row in Rows.Query(conn, SplitSql, args, 200))
            {
                FaDeptRow d = new FaDeptRow();
                d.Dept = Text(row, "d");
                d.Scale = Scale(Text(row, "s"));
                d.DeprAccount = Text(row, "an");
                d.DeprName = Text(row, "ann");
                d.Project = Text(row, "pn");
                d.ProjectName = Text(row, "pnn");
                d.ProjectClass = Text(row, "pc");
                now.Depts.Add(d);
            }
            foreach (Dictionary<string, object> row in Rows.Query(conn, SourceSql, args, 200))
            {
                FaChangeXml.Source s = new FaChangeXml.Source();
                s.Num = Text(row, "n");
                s.Scale = Scale(Text(row, "s"));
                now.Sources.Add(s);
            }
        }

        // 比例文本规范成去尾零的十进制（读不出数时原样）。
        static string Scale(string text)
        {
            decimal n;
            return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out n) ? FaChangeReq.Plain(n) : text;
        }

        // 本位币名称（请求没给币种时用）。
        internal static string LocalCurrency(object conn)
        {
            string name = Rows.Scalar(conn, BaseSql, new object[0]);
            if (name == null || name.Trim().Length == 0)
            {
                throw ArcGuard.State("未能读取账套的本位币");
            }
            return name.Trim();
        }

        // 调用后的回读：在新连接上按卡片、变动类型、期间、变动前版本找新变动单。找不到返回 null；
        // 返回 {变动单号, 新版本, 变动前内容, 变动后内容}，后两项是 U8 在变动单上记的值。
        internal static string[] Found(object conn, FaCardNow now, int type, int period)
        {
            Dictionary<string, object> row = Rows.One(conn, FoundSql, new object[] { now.Card, type, period, now.Version });
            return row == null ? null : new string[] { Text(row, "num"), Text(row, "opt"), Text(row, "b"), Text(row, "a") };
        }

        internal static string Text(Dictionary<string, object> row, string col)
        {
            return (ArcRead.Cell(row, col) ?? "").Trim();
        }
    }
}
