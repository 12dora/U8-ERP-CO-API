using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 视图与目标表交集里的一列及其两侧 SQL 类型。
    internal sealed class ProfileColMeta
    {
        public string Name;
        public string ViewType;
        public string TargetType;
    }

    // 单据画像的服务器端 SQL 聚合（meta/parity_profile）与单张单据画像告警核对（写后与 vouchers/parity 共用）。
    internal static class SaleParityProfileSql
    {
        const int BatchCols = 10;
        const int ExcludeChunk = 500;
        const int MaxLines = 500;

        const string IntersectSql =
            "SELECT LOWER(v.name) AS c, LOWER(vt.name) AS vt, LOWER(tt.name) AS tt "
            + "FROM sys.columns v "
            + "JOIN sys.columns t ON t.object_id=OBJECT_ID(?) AND LOWER(t.name)=LOWER(v.name) "
            + "JOIN sys.types vt ON vt.user_type_id=v.user_type_id "
            + "JOIN sys.types tt ON tt.user_type_id=t.user_type_id "
            + "WHERE v.object_id=OBJECT_ID(?) "
            + "AND LOWER(vt.name) NOT IN (N'timestamp',N'binary',N'varbinary',N'image',N'text',N'ntext',N'xml') "
            + "AND LOWER(tt.name) NOT IN (N'timestamp',N'binary',N'varbinary',N'image',N'text',N'ntext',N'xml') "
            + "ORDER BY LOWER(v.name)";

        static readonly HashSet<string> NumTypes = Set(new string[]
        {
            "int", "bigint", "smallint", "tinyint", "decimal", "numeric", "money", "smallmoney", "float", "real", "userdecimal"
        });
        static readonly HashSet<string> DateTypes = Set(new string[]
        {
            "datetime", "smalldatetime", "date", "datetime2"
        });

        // meta/parity_profile：在 SQL Server 上一次性按批聚合窗口内手工单据的表头与表体全部复制列。
        public static ParityProfile Build(object conn, ParityProfileAsk ask)
        {
            ParityProfile profile = new ParityProfile();
            profile.Route = ask.Spec.Route;
            profile.DateFrom = ask.DateFrom;
            profile.DateTo = ask.DateTo;
            int nDocs = MeasureSide(conn, ask, true, profile);
            MeasureSide(conn, ask, false, profile);
            profile.NDocs = nDocs;
            return profile;
        }

        // 单张单据的画像告警检查（绝不返回违规，绝不改变 P0x 行为）。
        public static List<ParityViolation> CheckDoc(object conn, ParityProfile profile, string kind, int id)
        {
            List<ParityViolation> warnings = new List<ParityViolation>();
            if (profile == null || id <= 0)
            {
                return warnings;
            }
            ProfileRouteSpec spec = SaleParityProfile.SpecFor(profile.Route);
            if (spec == null || spec.TargetKind != kind)
            {
                return warnings;
            }
            int srcHeadId = ReadSourceHeadId(conn, spec, id);
            if (srcHeadId <= 0)
            {
                return warnings;
            }
            CheckHead(conn, profile, spec, id, srcHeadId, warnings);
            CheckBody(conn, profile, spec, id, warnings);
            return warnings;
        }

        static void CheckHead(
            object conn, ParityProfile profile, ProfileRouteSpec spec, int docId, int srcId, List<ParityViolation> warnings)
        {
            List<ProfileColMeta> cols = ReadCols(conn, spec.HeadView, spec.HeadTable, spec.HeadSkip);
            List<string> names = ColNames(cols);
            Dictionary<string, string> srcNorm = ReadNormRow(conn, spec.HeadView, spec.HeadSrcKey, srcId, cols, true);
            Dictionary<string, string> tgtNorm = ReadNormRow(conn, spec.HeadTable, spec.HeadIdCol, docId, cols, false);
            warnings.AddRange(SaleParityProfile.EvaluateSide(profile, true, names, "head", srcNorm, tgtNorm));
        }

        static void CheckBody(
            object conn, ParityProfile profile, ProfileRouteSpec spec, int docId, List<ParityViolation> warnings)
        {
            List<ProfileColMeta> cols = ReadCols(conn, spec.BodyView, spec.BodyTable, spec.BodySkip);
            List<string> names = ColNames(cols);
            warnings.AddRange(SaleParityProfile.EvaluateSide(profile, false, names, "body", null, null));
            List<int[]> linePairs = ReadLinePairs(conn, spec, docId);
            for (int i = 0; i < linePairs.Count; i++)
            {
                int tgtLineId = linePairs[i][0];
                int srcLineId = linePairs[i][1];
                Dictionary<string, string> srcNorm = ReadNormRow(conn, spec.BodyView, spec.BodySrcKey, srcLineId, cols, true);
                Dictionary<string, string> tgtNorm = ReadNormRow(conn, spec.BodyTable, spec.BodyIdCol, tgtLineId, cols, false);
                warnings.AddRange(SaleParityProfile.EvaluateSide(
                    profile, false, names, tgtLineId.ToString(CultureInfo.InvariantCulture), srcNorm, tgtNorm));
            }
        }

        static int ReadSourceHeadId(object conn, ProfileRouteSpec spec, int docId)
        {
            string sql = spec.Route == SaleParityProfile.RouteDispatchFromOrder
                ? "SELECT MIN(so.ID) FROM DispatchList h WITH (NOLOCK) "
                    + "JOIN DispatchLists d WITH (NOLOCK) ON d.DLID=h.DLID AND ISNULL(d.iSOsID,0)>0 "
                    + "JOIN SO_SODetails so WITH (NOLOCK) ON so.iSOsID=d.iSOsID "
                    + "WHERE h.DLID=? AND ISNULL(h.bReturnFlag,0)=0 AND h.cVouchType=N'05'"
                : "SELECT MIN(dl.DLID) FROM SaleBillVouch h WITH (NOLOCK) "
                    + "JOIN SaleBillVouchs b WITH (NOLOCK) ON b.SBVID=h.SBVID AND ISNULL(b.iDLsID,0)>0 "
                    + "JOIN DispatchLists dl WITH (NOLOCK) ON dl.iDLsID=b.iDLsID "
                    + "WHERE h.SBVID=? AND ISNULL(h.bReturnFlag,0)=0";
            return CoRows.AsId(Rows.Scalar(conn, sql, new object[] { docId }));
        }

        static List<int[]> ReadLinePairs(object conn, ProfileRouteSpec spec, int docId)
        {
            string sql = spec.Route == SaleParityProfile.RouteDispatchFromOrder
                ? "SELECT iDLsID AS t, iSOsID AS s FROM DispatchLists WITH (NOLOCK) WHERE DLID=? AND ISNULL(iSOsID,0)>0 ORDER BY iRowNo, iDLsID"
                : "SELECT AutoID AS t, iDLsID AS s FROM SaleBillVouchs WITH (NOLOCK) WHERE SBVID=? AND ISNULL(iDLsID,0)>0 ORDER BY iRowNo, AutoID";
            List<Dictionary<string, object>> rows = Rows.Query(conn, sql, new object[] { docId }, MaxLines);
            List<int[]> pairs = new List<int[]>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                int t = CoRows.AsId(CoRows.Col(rows[i], "t"));
                int s = CoRows.AsId(CoRows.Col(rows[i], "s"));
                if (t > 0 && s > 0)
                {
                    pairs.Add(new int[] { t, s });
                }
            }
            return pairs;
        }

        static Dictionary<string, string> ReadNormRow(
            object conn, string objName, string keyCol, int keyId, List<ProfileColMeta> cols, bool isSrc)
        {
            if (cols.Count == 0)
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
            StringBuilder sb = new StringBuilder("SELECT TOP 1 ");
            for (int i = 0; i < cols.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(',');
                }
                sb.Append(NormSql("x.[" + cols[i].Name + "]", cols[i].ViewType, cols[i].TargetType, isSrc));
                sb.Append(" AS [").Append(cols[i].Name).Append(']');
            }
            sb.Append(" FROM ").Append(objName).Append(" x WHERE x.").Append(keyCol).Append("=?");
            Dictionary<string, object> row = Rows.One(conn, sb.ToString(), new object[] { keyId });
            if (row == null)
            {
                return null;
            }
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < cols.Count; i++)
            {
                object val;
                string text = row.TryGetValue(cols[i].Name, out val) && val != null && !(val is DBNull)
                    ? Convert.ToString(val, CultureInfo.InvariantCulture) : null;
                result[cols[i].Name] = string.IsNullOrEmpty(text) ? null : text;
            }
            return result;
        }

        static List<ProfileColMeta> ReadCols(object conn, string view, string table, string skipCsv)
        {
            HashSet<string> skip = SaleParityProfile.ParseCsv(skipCsv);
            List<Dictionary<string, object>> rows = Rows.Query(conn, IntersectSql, new object[] { table, view }, 500);
            List<ProfileColMeta> cols = new List<ProfileColMeta>();
            for (int i = 0; i < rows.Count; i++)
            {
                string name = CoRows.Col(rows[i], "c").Trim().ToLowerInvariant();
                if (!SafeIdent(name) || skip.Contains(name))
                {
                    continue;
                }
                ProfileColMeta m = new ProfileColMeta();
                m.Name = name;
                m.ViewType = CoRows.Col(rows[i], "vt").Trim().ToLowerInvariant();
                m.TargetType = CoRows.Col(rows[i], "tt").Trim().ToLowerInvariant();
                cols.Add(m);
            }
            return cols;
        }

        static int MeasureSide(object conn, ParityProfileAsk ask, bool head, ParityProfile profile)
        {
            ProfileRouteSpec spec = ask.Spec;
            string view = head ? spec.HeadView : spec.BodyView;
            string table = head ? spec.HeadTable : spec.BodyTable;
            string srcKey = head ? spec.HeadSrcKey : spec.BodySrcKey;
            string tgtKey = head ? spec.HeadIdCol : spec.BodyIdCol;
            string skip = head ? spec.HeadSkip : spec.BodySkip;
            string prefix = head ? "head." : "body.";
            List<ProfileColMeta> cols = ReadCols(conn, view, table, skip);
            string pairsCte = PairsCte(spec, head, ask.ExcludeIds);
            object[] dates = new object[] { ask.DateFrom, ask.DateTo };
            if (cols.Count == 0)
            {
                return CoRows.AsId(Rows.Scalar(conn, pairsCte + " SELECT COUNT(*) AS _n FROM pairs", dates));
            }
            int totalRows = 0;
            for (int at = 0; at < cols.Count; at += BatchCols)
            {
                List<ProfileColMeta> chunk = cols.GetRange(at, Math.Min(BatchCols, cols.Count - at));
                string sql = BatchAggSql(pairsCte, view, srcKey, table, tgtKey, chunk);
                Dictionary<string, object> row = Rows.One(conn, sql, dates);
                if (row != null)
                {
                    totalRows = IntVal(row, "_n");
                    StoreChunk(row, chunk, prefix, profile);
                }
            }
            return totalRows;
        }

        static void StoreChunk(
            Dictionary<string, object> row, List<ProfileColMeta> chunk, string prefix, ParityProfile profile)
        {
            for (int i = 0; i < chunk.Count; i++)
            {
                string k = i.ToString(CultureInfo.InvariantCulture);
                ProfileCol col = new ProfileCol();
                col.Name = prefix + chunk[i].Name;
                col.Counts.BothNull = IntVal(row, "bn_" + k);
                col.Counts.TargetNull = IntVal(row, "tn_" + k);
                col.Counts.SourceNull = IntVal(row, "sn_" + k);
                col.Counts.Same = IntVal(row, "sm_" + k);
                col.Counts.Diff = IntVal(row, "df_" + k);
                col.Class = SaleParityProfile.Classify(col.Counts);
                profile.Columns[col.Name] = col;
            }
        }

        internal static string PairsCte(ProfileRouteSpec spec, bool head, int[] excludeIds)
        {
            string ex = ExcludeClause("h." + spec.HeadIdCol, excludeIds);
            if (spec.Route == SaleParityProfile.RouteDispatchFromOrder)
            {
                return head
                    ? "WITH pairs AS (SELECT h.DLID AS tid, MIN(so.ID) AS sid FROM DispatchList h WITH (NOLOCK) "
                        + "JOIN DispatchLists d WITH (NOLOCK) ON d.DLID=h.DLID AND ISNULL(d.iSOsID,0)>0 "
                        + "JOIN SO_SODetails so WITH (NOLOCK) ON so.iSOsID=d.iSOsID "
                        + "WHERE ISNULL(h.bReturnFlag,0)=0 AND h.cVouchType=N'05' AND h.dDate>=? AND h.dDate<=?" + ex
                        + " GROUP BY h.DLID)"
                    : "WITH pairs AS (SELECT d.iDLsID AS tid, d.iSOsID AS sid FROM DispatchLists d WITH (NOLOCK) "
                        + "JOIN DispatchList h WITH (NOLOCK) ON h.DLID=d.DLID "
                        + "WHERE ISNULL(h.bReturnFlag,0)=0 AND h.cVouchType=N'05' AND h.dDate>=? AND h.dDate<=? "
                        + "AND ISNULL(d.iSOsID,0)>0" + ex + ")";
            }
            return head
                ? "WITH pairs AS (SELECT h.SBVID AS tid, MIN(dl.DLID) AS sid FROM SaleBillVouch h WITH (NOLOCK) "
                    + "JOIN SaleBillVouchs b WITH (NOLOCK) ON b.SBVID=h.SBVID AND ISNULL(b.iDLsID,0)>0 "
                    + "JOIN DispatchLists dl WITH (NOLOCK) ON dl.iDLsID=b.iDLsID "
                    + "WHERE ISNULL(h.bReturnFlag,0)=0 AND h.dDate>=? AND h.dDate<=?" + ex
                    + " GROUP BY h.SBVID)"
                : "WITH pairs AS (SELECT b.AutoID AS tid, b.iDLsID AS sid FROM SaleBillVouchs b WITH (NOLOCK) "
                    + "JOIN SaleBillVouch h WITH (NOLOCK) ON h.SBVID=b.SBVID "
                    + "WHERE ISNULL(h.bReturnFlag,0)=0 AND h.dDate>=? AND h.dDate<=? "
                    + "AND ISNULL(b.iDLsID,0)>0" + ex + ")";
        }

        internal static string ExcludeClause(string col, int[] ids)
        {
            if (ids == null || ids.Length == 0)
            {
                return "";
            }
            StringBuilder sb = new StringBuilder();
            for (int at = 0; at < ids.Length; at += ExcludeChunk)
            {
                int end = Math.Min(ids.Length, at + ExcludeChunk);
                sb.Append(" AND ").Append(col).Append(" NOT IN (");
                for (int i = at; i < end; i++)
                {
                    if (i > at)
                    {
                        sb.Append(',');
                    }
                    sb.Append(ids[i].ToString(CultureInfo.InvariantCulture));
                }
                sb.Append(')');
            }
            return sb.ToString();
        }

        internal static string BatchAggSql(
            string pairsCte, string srcObj, string srcKey, string tgtObj, string tgtKey, List<ProfileColMeta> chunk)
        {
            StringBuilder sb = new StringBuilder(pairsCte);
            sb.Append(" SELECT COUNT(*) AS _n");
            for (int i = 0; i < chunk.Count; i++)
            {
                string k = i.ToString(CultureInfo.InvariantCulture);
                string s = NormSql("s.[" + chunk[i].Name + "]", chunk[i].ViewType, chunk[i].TargetType, true);
                string t = NormSql("t.[" + chunk[i].Name + "]", chunk[i].ViewType, chunk[i].TargetType, false);
                sb.Append(",SUM(CASE WHEN (").Append(s).Append(") IS NULL AND (").Append(t).Append(") IS NULL THEN 1 ELSE 0 END) AS bn_").Append(k);
                sb.Append(",SUM(CASE WHEN (").Append(s).Append(") IS NOT NULL AND (").Append(t).Append(") IS NULL THEN 1 ELSE 0 END) AS tn_").Append(k);
                sb.Append(",SUM(CASE WHEN (").Append(s).Append(") IS NULL AND (").Append(t).Append(") IS NOT NULL THEN 1 ELSE 0 END) AS sn_").Append(k);
                sb.Append(",SUM(CASE WHEN (").Append(s).Append(") IS NOT NULL AND (").Append(t).Append(") IS NOT NULL AND LOWER(")
                    .Append(s).Append(")=LOWER(").Append(t).Append(") THEN 1 ELSE 0 END) AS sm_").Append(k);
                sb.Append(",SUM(CASE WHEN (").Append(s).Append(") IS NOT NULL AND (").Append(t).Append(") IS NOT NULL AND LOWER(")
                    .Append(s).Append(")<>LOWER(").Append(t).Append(") THEN 1 ELSE 0 END) AS df_").Append(k);
            }
            sb.Append(" FROM pairs p JOIN ").Append(srcObj).Append(" s ON s.").Append(srcKey).Append("=p.sid ");
            sb.Append("JOIN ").Append(tgtObj).Append(" t WITH (NOLOCK) ON t.").Append(tgtKey).Append("=p.tid");
            return sb.ToString();
        }

        // 与 SQL Server 2008 R2+ 兼容的列值规整表达式（null ≡ 0 ≡ ''，处理 bit 文本 是/否、日期与数值精度）。
        internal static string NormSql(string expr, string vtyp, string ttyp, bool isSrc)
        {
            string my = isSrc ? vtyp : ttyp;
            string other = isSrc ? ttyp : vtyp;
            if (my == "bit" || other == "bit")
            {
                return NormBitSql(expr, my);
            }
            if (DateTypes.Contains(my) || DateTypes.Contains(other))
            {
                return DateTypes.Contains(my)
                    ? "CONVERT(nvarchar(10)," + expr + ",23)"
                    : "CASE WHEN ISDATE(" + expr + ")=1 THEN CONVERT(nvarchar(10),CONVERT(datetime," + expr
                        + "),23) ELSE NULLIF(LTRIM(RTRIM(CAST(" + expr + " AS nvarchar(400)))),N'') END";
            }
            if (NumTypes.Contains(my))
            {
                return NormNumSql(expr, my);
            }
            if (my == "uniqueidentifier")
            {
                return "LOWER(CONVERT(nvarchar(40)," + expr + "))";
            }
            return "NULLIF(LTRIM(RTRIM(CAST(" + expr + " AS nvarchar(400)))),N'')";
        }

        static string NormBitSql(string expr, string my)
        {
            if (my == "bit" || NumTypes.Contains(my))
            {
                return "CASE WHEN " + expr + " IS NULL OR " + expr + "=0 THEN NULL ELSE N'1' END";
            }
            return "CASE WHEN " + expr + " IS NULL OR LOWER(LTRIM(RTRIM(CAST(" + expr
                + " AS nvarchar(40))))) IN (N'',N'0',N'否',N'false') THEN NULL "
                + "WHEN LOWER(LTRIM(RTRIM(CAST(" + expr + " AS nvarchar(40))))) IN (N'1',N'是',N'true') THEN N'1' "
                + "ELSE LTRIM(RTRIM(CAST(" + expr + " AS nvarchar(400)))) END";
        }

        static string NormNumSql(string expr, string my)
        {
            if (my == "float" || my == "real")
            {
                return "CASE WHEN " + expr + " IS NULL OR " + expr
                    + "=0 THEN NULL ELSE CONVERT(nvarchar(60),CAST(ROUND(" + expr + ",6) AS decimal(38,6))) END";
            }
            return "CASE WHEN " + expr + " IS NULL OR CAST(" + expr
                + " AS decimal(38,6))=0 THEN NULL ELSE CONVERT(nvarchar(60),CAST(" + expr + " AS decimal(38,6))) END";
        }

        static List<string> ColNames(List<ProfileColMeta> cols)
        {
            List<string> list = new List<string>(cols.Count);
            for (int i = 0; i < cols.Count; i++)
            {
                list.Add(cols[i].Name);
            }
            return list;
        }

        static int IntVal(Dictionary<string, object> row, string key)
        {
            string text = CoRows.Col(row, key).Trim();
            int v;
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v >= 0 ? v : 0;
        }

        static bool SafeIdent(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 128)
            {
                return false;
            }
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_';
                if (!ok)
                {
                    return false;
                }
            }
            return true;
        }

        static HashSet<string> Set(string[] items)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < items.Length; i++)
            {
                set.Add(items[i]);
            }
            return set;
        }
    }
}
