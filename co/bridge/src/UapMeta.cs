using System;
using System.Collections.Generic;

namespace U8Co
{
    // 一张 UAP 报表（UFMeta_<账套>..UAP_Report）。
    internal sealed class UapReport
    {
        public string Id;
        public string Menu;
        public string Sub;
        public string Name;
        public string ClassName;
        public string FilterId;
        public string FilterClass;
        // 报表级的功能权限前缀（UAP_ReportView_AuthId.ReportId，按 ReportGuid 取；没有时取 Rpt_GlbDef_Base.WhereEx）。
        public string AuthPrefix;
        // UAP_ReportView_AuthId.IsReportApplyAuthControl 不是 0（没有这一行时按受控）。
        public bool AuthControl = true;
    }

    internal sealed class UapView
    {
        public string Id;
        public string Name;
        public string ViewIndex;
        public string AuthPrefix;
        public bool Default;
    }

    // UFMeta 与账套库里的报表元数据：全是只读 SQL，跑在请求连接（账套库）上，UFMeta 用三段名。调用方的值只进参数；
    // 库名只由三位数字的账套号拼出。
    internal static class UapMeta
    {
        const string ReportCols = "r.ID AS id, r.MappingMenuId AS menu, r.SubID AS sub, r.ClassName AS cls, r.FilterID AS fid,"
            + " r.FilterClass AS fcls, l.Name AS name, a.ReportId AS auth, a.IsReportApplyAuthControl AS ctl, g.WhereEx AS gauth";

        // {0} = UFMeta_<账套>..
        const string ReportFrom = " FROM {0}UAP_Report r"
            + " OUTER APPLY (SELECT TOP 1 x.Name FROM {0}UAP_Report_Lang x WHERE x.ReportID=r.ID AND x.LocaleID=N'zh-CN') l"
            + " OUTER APPLY (SELECT TOP 1 y.ReportId, y.IsReportApplyAuthControl FROM {0}UAP_ReportView_AuthId y"
            + " WHERE y.ReportGuid=r.ID ORDER BY y.ViewIndex) a"
            + " OUTER APPLY (SELECT TOP 1 z.WhereEx FROM Rpt_GlbDef_Base z WHERE a.ReportId IS NULL"
            + " AND z.SystemID=LEFT(r.ID, CHARINDEX(N'[__]', r.ID + N'[__]') - 1) AND z.SystemID+N'[__]'+z.Name=r.ID) g";

        const string ViewSql = "SELECT v.ID AS id, l.Name AS name, a.ViewIndex AS idx, a.ReportId AS auth"
            + " FROM {0}UAP_ReportView v"
            + " OUTER APPLY (SELECT TOP 1 x.Name FROM {0}UAP_ReportView_Lang x WHERE x.ViewID=v.ID AND x.LocaleID=N'zh-CN') l"
            + " OUTER APPLY (SELECT TOP 1 y.ViewIndex, y.ReportId FROM {0}UAP_ReportView_AuthId y WHERE y.ViewGuid=v.ID) a"
            + " WHERE v.ReportID=? ORDER BY v.ViewClass, v.cViewOrder, v.ID";

        const string UserViewSql = "SELECT TOP 1 u.ViewID AS v FROM {0}UAP_ReportUserView u WHERE u.ReportID=? AND u.UserID=?";

        const string FilterSql = "SELECT b.XMLExpression AS x FROM {0}flt_DefineMeta_Base b WHERE b.FilterID=?";

        const string LangSql = "SELECT TOP 1 b.XMLExpression AS x FROM {0}flt_DefineMeta_lang b WHERE b.FilterID=?"
            + " AND b.LocaleID=N'zh-cn'";

        const string EnumSql = "SELECT e.EnumCode AS c, e.EnumName AS n FROM AA_Enum e WHERE e.EnumType=? AND e.LocaleId=N'zh-cn'"
            + " ORDER BY e.EnumIndex, e.EnumCode";

        const string CaptionSql = "SELECT d.cFld AS f, d.cCaption AS c FROM {0}AA_ColumnDic_Base d WHERE d.cKey=?"
            + " AND d.LocaleID=N'zh-CN' ORDER BY d.iColPos, d.cFld";

        internal static string Db(string acc)
        {
            if (acc == null || acc.Length != 3 || !char.IsDigit(acc[0]) || !char.IsDigit(acc[1]) || !char.IsDigit(acc[2]))
            {
                throw new BridgeException(400, "bad_request", "账套号必须是 3 位数字");
            }
            return "UFMeta_" + acc + "..";
        }

        // 目录一页：按 ID 键集翻页；sub 精确，q 在名称、菜单编码、标识里找（LIKE，通配符已转义）。
        internal static string CatalogSql(string acc, bool bySub, bool byText)
        {
            string sql = "SELECT TOP (?) " + ReportCols + string.Format(ReportFrom, Db(acc)) + " WHERE r.ID > ?";
            if (bySub)
            {
                sql += " AND r.SubID=?";
            }
            if (byText)
            {
                sql += " AND (l.Name LIKE ? ESCAPE N'\\' OR r.MappingMenuId LIKE ? ESCAPE N'\\' OR r.ID LIKE ? ESCAPE N'\\')";
            }
            return sql + " ORDER BY r.ID";
        }

        internal static List<UapReport> Catalog(object conn, string acc, UapArgs a, string after)
        {
            List<object> args = new List<object>();
            args.Add(a.Limit + 1);
            args.Add(after ?? "");
            if (a.Sub != null)
            {
                args.Add(a.Sub);
            }
            if (a.Query != null)
            {
                string like = "%" + Escape(a.Query) + "%";
                args.Add(like);
                args.Add(like);
                args.Add(like);
            }
            string sql = CatalogSql(acc, a.Sub != null, a.Query != null);
            return ToReports(Rows.Query(conn, sql, args.ToArray(), a.Limit + 1));
        }

        internal static string Escape(string text)
        {
            return text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");
        }

        // 报表可以用 UAP 标识、菜单编码（MappingMenuId）或功能权限前缀（SA040405）指定，按这个顺序找；菜单编码对上多张时取有组件的那张。
        // where 是一段带 ? 的条件；{0} 换成 UFMeta 库前缀。
        internal static string FindSql(string acc, string where)
        {
            string db = Db(acc);
            return "SELECT TOP 2 " + ReportCols + string.Format(ReportFrom, db) + " WHERE " + string.Format(where, db)
                + " ORDER BY CASE WHEN r.ClassName IS NULL OR r.ClassName=N'' THEN 1 ELSE 0 END, r.ID";
        }

        // 功能权限前缀：报表任一视图的 ReportId，或 Rpt_GlbDef_Base 的前缀（g 是 ReportFrom 里的 OUTER APPLY）。
        internal const string ByPrefix = "(EXISTS (SELECT 1 FROM {0}UAP_ReportView_AuthId w WHERE w.ReportGuid=r.ID AND w.ReportId=?)"
            + " OR g.WhereEx=?)";

        internal static UapReport Find(object conn, string acc, string report)
        {
            string[] wheres = new string[] { "r.ID=?", "r.MappingMenuId=?", ByPrefix };
            for (int i = 0; i < wheres.Length; i++)
            {
                object[] args = i < 2 ? new object[] { report } : new object[] { report, report };
                List<UapReport> hits = ToReports(Rows.Query(conn, FindSql(acc, wheres[i]), args, 2));
                if (hits.Count > 0)
                {
                    return hits[0];
                }
            }
            throw new BridgeException(404, "report_not_found", "没有这张报表");
        }

        static List<UapReport> ToReports(List<Dictionary<string, object>> rows)
        {
            List<UapReport> list = new List<UapReport>();
            for (int i = 0; i < rows.Count; i++)
            {
                Dictionary<string, object> r = rows[i];
                UapReport rep = new UapReport();
                rep.Id = Reports.Text(r, "id");
                rep.Menu = Reports.Text(r, "menu");
                rep.Sub = Trim(Reports.Text(r, "sub"));
                rep.Name = Reports.Text(r, "name");
                rep.ClassName = Trim(Reports.Text(r, "cls"));
                rep.FilterId = Trim(Reports.Text(r, "fid"));
                rep.FilterClass = Trim(Reports.Text(r, "fcls"));
                rep.AuthPrefix = Trim(Reports.Text(r, "auth")) ?? Trim(Reports.Text(r, "gauth"));
                rep.AuthControl = Reports.Text(r, "ctl") != "0";
                list.Add(rep);
            }
            return list;
        }

        static string Trim(string text)
        {
            if (text == null)
            {
                return null;
            }
            text = text.Trim();
            return text.Length == 0 ? null : text;
        }

        // 视图：按 ViewClass、cViewOrder 排；缺省视图是该操作员在 U8 里选过的（UAP_ReportUserView），没有时第一个。
        internal static List<UapView> Views(object conn, string acc, string reportId, string user)
        {
            string db = Db(acc);
            List<Dictionary<string, object>> rows = Rows.Query(conn, string.Format(ViewSql, db), new object[] { reportId }, 200);
            string mine = Rows.Scalar(conn, string.Format(UserViewSql, db), new object[] { reportId, user ?? "" });
            List<UapView> views = new List<UapView>();
            for (int i = 0; i < rows.Count; i++)
            {
                UapView v = new UapView();
                v.Id = Reports.Text(rows[i], "id");
                v.Name = Reports.Text(rows[i], "name");
                v.ViewIndex = Trim(Reports.Text(rows[i], "idx"));
                v.AuthPrefix = Trim(Reports.Text(rows[i], "auth"));
                views.Add(v);
            }
            MarkDefault(views, mine);
            return views;
        }

        internal static void MarkDefault(List<UapView> views, string mine)
        {
            int pick = 0;
            for (int i = 0; i < views.Count; i++)
            {
                if (mine != null && string.Equals(views[i].Id, mine.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    pick = i;
                }
            }
            if (views.Count > 0)
            {
                views[pick].Default = true;
            }
        }

        // 请求的视图（不区分大小写）或缺省视图；报表没有视图时 404，视图不属于该报表时 400。
        internal static UapView PickView(List<UapView> views, string wanted)
        {
            if (views.Count == 0)
            {
                throw new BridgeException(422, "report_not_runnable", "该报表没有视图");
            }
            for (int i = 0; i < views.Count; i++)
            {
                bool hit = wanted == null ? views[i].Default : string.Equals(views[i].Id, wanted, StringComparison.OrdinalIgnoreCase);
                if (hit)
                {
                    return views[i];
                }
            }
            throw BridgeException.BadField("view", "该报表没有这个视图");
        }

        internal static string FilterXml(object conn, string acc, string filterId)
        {
            return Rows.Scalar(conn, string.Format(FilterSql, Db(acc)), new object[] { filterId ?? "" });
        }

        internal static string LangXml(object conn, string acc, string filterId)
        {
            return Rows.Scalar(conn, string.Format(LangSql, Db(acc)), new object[] { filterId ?? "" });
        }

        internal static List<string[]> EnumRows(object conn, string enumType)
        {
            List<Dictionary<string, object>> rows = Rows.Query(conn, EnumSql, new object[] { enumType }, 500);
            List<string[]> list = new List<string[]>();
            for (int i = 0; i < rows.Count; i++)
            {
                string code = Reports.Text(rows[i], "c");
                list.Add(new string[] { code ?? "", Reports.Text(rows[i], "n") ?? code ?? "" });
            }
            return list;
        }

        // 视图列的显示名称（AA_ColumnDic_Base，cKey = 视图 ID），列名 → 名称，保持 U8 的列序。
        internal static List<string[]> Captions(object conn, string acc, string viewId)
        {
            List<Dictionary<string, object>> rows = Rows.Query(conn, string.Format(CaptionSql, Db(acc)), new object[] { viewId }, 2000);
            List<string[]> list = new List<string[]>();
            for (int i = 0; i < rows.Count; i++)
            {
                string f = Trim(Reports.Text(rows[i], "f"));
                if (f != null)
                {
                    list.Add(new string[] { f, Reports.Text(rows[i], "c") });
                }
            }
            return list;
        }
    }
}
