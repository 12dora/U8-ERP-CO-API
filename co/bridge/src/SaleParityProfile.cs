using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 单列在手工样本中的 5 桶关系计数（null ≡ 0 ≡ ''）。
    internal sealed class ProfileCounts
    {
        public int Same;
        public int Diff;
        public int TargetNull;
        public int SourceNull;
        public int BothNull;

        public int NonBothNull()
        {
            return Same + Diff + TargetNull + SourceNull;
        }

        public Dictionary<string, object> ToMap()
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["SAME"] = Same;
            map["DIFF"] = Diff;
            map["TARGET_NULL"] = TargetNull;
            map["SOURCE_NULL"] = SourceNull;
            map["BOTH_NULL"] = BothNull;
            return map;
        }
    }

    internal sealed class ProfileCol
    {
        public string Name;
        public string Class;
        public ProfileCounts Counts = new ProfileCounts();

        public Dictionary<string, object> ToMap()
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["class"] = Class ?? SaleParityProfile.ClassUnknown;
            map["counts"] = Counts.ToMap();
            return map;
        }
    }

    // 单条生单路径的单据画像（从 <route>.json 加载，或由 meta/parity_profile 实时算出）。
    internal sealed class ParityProfile
    {
        public string Route;
        public string DateFrom;
        public string DateTo;
        public int NDocs;
        public Dictionary<string, ProfileCol> Columns = new Dictionary<string, ProfileCol>(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, object> ToMap()
        {
            Dictionary<string, object> win = new Dictionary<string, object>();
            win["date_from"] = DateFrom ?? "";
            win["date_to"] = DateTo ?? "";
            SortedDictionary<string, object> cols = new SortedDictionary<string, object>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, ProfileCol> pair in Columns)
            {
                cols[pair.Key] = pair.Value.ToMap();
            }
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["ok"] = true;
            map["route"] = Route ?? "";
            map["window"] = win;
            map["n_docs"] = NDocs;
            map["columns"] = cols;
            map["skipped"] = SaleParityProfile.SkippedColumns(this);
            return map;
        }
    }

    // 单账套已加载的画像集合（键为 route 名）。
    internal sealed class AccountParityProfile
    {
        public string Dir;
        public Dictionary<string, ParityProfile> ByRoute = new Dictionary<string, ParityProfile>(StringComparer.Ordinal);

        public ParityProfile ForRoute(string route)
        {
            ParityProfile found;
            return route != null && ByRoute.TryGetValue(route, out found) ? found : null;
        }
    }

    // 一条生单路径的静态结构描述（表、参照视图、基础跳过列表、桥后续步骤必需的保护列）。
    internal sealed class ProfileRouteSpec
    {
        public string Route;
        public string TargetKind;
        public string HeadView;
        public string HeadTable;
        public string HeadIdCol;
        public string HeadSrcKey;
        public string HeadSkip;
        public string BodyView;
        public string BodyTable;
        public string BodyIdCol;
        public string BodySrcKey;
        public string BodyFkCol;
        public string BodySkip;
    }

    // 单据画像唯一属主：路径定义、分类规则、CopyInto 跳过集合合并、单据行关系规整与告警判定（全纯函数，供 --selftest 覆盖）。
    internal static class SaleParityProfile
    {
        public const string RouteDispatchFromOrder = "dispatch_from_order";
        public const string RouteInvoiceFromDispatch = "invoice_from_dispatch";
        public const string ClassCopy = "copy";
        public const string ClassOwn = "own";
        public const string ClassMixed = "mixed";
        public const string ClassUnknown = "unknown";
        public const string RuleCopy = "profile_copy";
        public const string RuleOwn = "profile_own";
        public const string RuleNewColumn = "profile_new_column";
        public const string RuleError = "profile_error";
        public const int MinSamples = 30;

        // 永不由画像跳过的列：一致性规则 P01–P07、SaleCredit / SaleBank / SaleOutLink / SaleTaxFlag 读写的列，
        // 表头的键与标识列，以及 CopyInto 之后 Scale / BodyCheck 依赖的数量金额列；自定义项族（cdefine / cbdefine / chdefine）另按前缀保护。
        static readonly HashSet<string> ProtectedHead = Set(new string[]
        {
            "id", "dlid", "sbvid", "cdlcode", "csbvcode", "csocode", "cvouchtype", "ivtid", "ddate", "cmaker",
            "ccuscode", "ccusname", "cbustype", "cstcode", "cdepcode", "cpersoncode", "cexch_name", "iexchrate", "itaxrate",
            "cbcode", "bcredit", "cgatheringplan", "dcreditstart", "icreditdays", "dgatheringdate", "breturnflag", "csaleout"
        });
        static readonly HashSet<string> ProtectedBody = Set(new string[]
        {
            "iquantity", "inum", "iinvexchrate", "cunitid", "iquotedprice", "iunitprice", "itaxunitprice",
            "inatunitprice", "itaxrate", "kl", "kl2", "bsaleprice", "imoney", "itax", "isum", "inatmoney",
            "inattax", "inatsum", "idiscount", "inatdiscount", "cwhcode", "isosid", "idlsid", "isbvid", "csocode",
            "cordercode", "iorderrowno", "irowno", "cdlcode", "isaleoutid", "cbsaleout", "cinvcode", "cinvname",
            "citemcode", "citemname", "iquoid", "icorid"
        });
        static readonly string[] DefinePrefixes = new string[] { "cdefine", "cbdefine", "chdefine" };

        public static readonly string[] KnownRoutes = new string[]
        {
            RouteDispatchFromOrder, RouteInvoiceFromDispatch
        };

        public static ProfileRouteSpec SpecFor(string route)
        {
            if (route == RouteDispatchFromOrder)
            {
                ProfileRouteSpec s = new ProfileRouteSpec();
                s.Route = RouteDispatchFromOrder;
                s.TargetKind = "dispatch";
                s.HeadView = "sale_RefSOVouch_T";
                s.HeadTable = "DispatchList";
                s.HeadIdCol = "DLID";
                s.HeadSrcKey = "id";
                s.HeadSkip = SaleGen.HeadSkip;
                s.BodyView = "sale_RefSOVouch_B";
                s.BodyTable = "DispatchLists";
                s.BodyIdCol = "iDLsID";
                s.BodySrcKey = "isosid";
                s.BodyFkCol = "DLID";
                s.BodySkip = SaleGen.BodySkip;
                return s;
            }
            if (route == RouteInvoiceFromDispatch)
            {
                ProfileRouteSpec s = new ProfileRouteSpec();
                s.Route = RouteInvoiceFromDispatch;
                s.TargetKind = "sale_invoice";
                s.HeadView = "Sales_FHD_T";
                s.HeadTable = "SaleBillVouch";
                s.HeadIdCol = "SBVID";
                s.HeadSrcKey = "dlid";
                s.HeadSkip = SaleGen.InvHeadSkip;
                s.BodyView = "Sales_FHD_W";
                s.BodyTable = "SaleBillVouchs";
                s.BodyIdCol = "AutoID";
                s.BodySrcKey = "idlsid";
                s.BodyFkCol = "SBVID";
                s.BodySkip = SaleGen.InvBodySkip;
                return s;
            }
            return null;
        }

        public static string RouteForKind(string kind)
        {
            if (kind == "dispatch")
            {
                return RouteDispatchFromOrder;
            }
            return kind == "sale_invoice" ? RouteInvoiceFromDispatch : null;
        }

        // 分类规则：非双空样本 < 30 → unknown；SAME 占比 ≥ 99% → copy（照搬）；SAME 占比 ≤ 1% → own（手工几乎从不照搬，客户端不照搬）；
        // 其余 → mixed（桥照旧照搬，不告警）。
        public static string Classify(ProfileCounts counts)
        {
            if (counts == null)
            {
                return ClassUnknown;
            }
            int n = counts.NonBothNull();
            if (n < MinSamples)
            {
                return ClassUnknown;
            }
            long same = (long)counts.Same * 100L;
            if (same >= (long)n * 99L)
            {
                return ClassCopy;
            }
            return same <= (long)n ? ClassOwn : ClassMixed;
        }

        // 该列是否受保护（不可由画像跳过）：显式保护集合，或自定义项族前缀。
        internal static bool IsProtected(bool head, string col)
        {
            string name = (col ?? "").ToLowerInvariant();
            if ((head ? ProtectedHead : ProtectedBody).Contains(name))
            {
                return true;
            }
            for (int i = 0; i < DefinePrefixes.Length; i++)
            {
                if (name.StartsWith(DefinePrefixes[i], StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        // 唯一属主：把画像里的 own 列（剔除保护列）并入生单原有的跳过常量，供 DomRows.CopyInto 直接使用。
        public static string SkipCsv(ParityProfile profile, bool head, string baseSkip)
        {
            if (profile == null || profile.Columns.Count == 0)
            {
                return baseSkip;
            }
            List<string> extra = OwnSkippable(profile, head, ParseCsv(baseSkip));
            if (extra.Count == 0)
            {
                return baseSkip;
            }
            extra.Sort(StringComparer.Ordinal);
            string joined = string.Join(",", extra.ToArray());
            return string.IsNullOrEmpty(baseSkip) ? joined : baseSkip + "," + joined;
        }

        static List<string> OwnSkippable(ParityProfile profile, bool head, HashSet<string> existing)
        {
            string prefix = head ? "head." : "body.";
            List<string> extra = new List<string>();
            foreach (KeyValuePair<string, ProfileCol> pair in profile.Columns)
            {
                if (pair.Value.Class != ClassOwn || !pair.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string col = pair.Key.Substring(prefix.Length).ToLowerInvariant();
                if (!IsProtected(head, col) && existing.Add(col))
                {
                    extra.Add(col);
                }
            }
            return extra;
        }

        // 画像生效后会停止照搬的列（带 head. / body. 前缀，已排序）：写入画像文件供人确认，也由 parity-profile diff 展示。
        public static List<string> SkippedColumns(ParityProfile profile)
        {
            List<string> list = new List<string>();
            if (profile == null)
            {
                return list;
            }
            List<string> head = OwnSkippable(profile, true, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            List<string> body = OwnSkippable(profile, false, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            for (int i = 0; i < head.Count; i++)
            {
                list.Add("head." + head[i]);
            }
            for (int i = 0; i < body.Count; i++)
            {
                list.Add("body." + body[i]);
            }
            list.Sort(StringComparer.Ordinal);
            return list;
        }

        public static string SkipCsvFor(WorkContext ctx, string route, bool head, string baseSkip)
        {
            if (ctx == null || ctx.Item == null)
            {
                return baseSkip;
            }
            ParityProfile profile = SaleParityProfileConfig.ForRoute(ctx.Config, ctx.Item.Acc, route);
            return SkipCsv(profile, head, baseSkip);
        }

        // 规整值（null ≡ 0 ≡ ''，兼顾视图 bit 文本 是/否、日期与数值格式）。
        internal static string Norm(string raw, bool bitLike, bool numLike, bool dateLike)
        {
            if (raw == null)
            {
                return null;
            }
            string text = raw.Trim();
            if (text.Length == 0)
            {
                return null;
            }
            if (bitLike)
            {
                return NormBit(text);
            }
            if (dateLike)
            {
                return NormDate(text);
            }
            if (numLike)
            {
                return NormNum(text);
            }
            return text;
        }

        static string NormBit(string text)
        {
            if (text == "0" || text == "否" || string.Equals(text, "false", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            if (text == "1" || text == "是" || string.Equals(text, "true", StringComparison.OrdinalIgnoreCase))
            {
                return "1";
            }
            return text;
        }

        static string NormDate(string text)
        {
            DateTime dt;
            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
            {
                return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            return text;
        }

        static string NormNum(string text)
        {
            decimal d;
            if (!decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out d))
            {
                return text;
            }
            if (d == 0m)
            {
                return null;
            }
            return Math.Round(d, 6, MidpointRounding.AwayFromZero).ToString("0.000000", CultureInfo.InvariantCulture);
        }

        // 两端规整值求关系桶名。
        internal static string Relation(string srcNorm, string tgtNorm)
        {
            if (srcNorm == null && tgtNorm == null)
            {
                return "BOTH_NULL";
            }
            if (srcNorm != null && tgtNorm == null)
            {
                return "TARGET_NULL";
            }
            if (srcNorm == null)
            {
                return "SOURCE_NULL";
            }
            return string.Equals(srcNorm, tgtNorm, StringComparison.OrdinalIgnoreCase) ? "SAME" : "DIFF";
        }

        // 单据与画像比对，返回告警列表（绝不抛错、绝不作违规）。
        internal static List<ParityViolation> EvaluateSide(
            ParityProfile profile, bool head, List<string> viewCols, string rowLabel,
            Dictionary<string, string> srcNorm, Dictionary<string, string> tgtNorm)
        {
            List<ParityViolation> warnings = new List<ParityViolation>();
            if (profile == null || viewCols == null)
            {
                return warnings;
            }
            for (int i = 0; i < viewCols.Count; i++)
            {
                ParityViolation hit = EvaluateCol(profile, head, viewCols[i], rowLabel, srcNorm, tgtNorm);
                if (hit != null)
                {
                    warnings.Add(hit);
                }
            }
            return warnings;
        }

        static ParityViolation EvaluateCol(
            ParityProfile profile, bool head, string col, string rowLabel,
            Dictionary<string, string> srcNorm, Dictionary<string, string> tgtNorm)
        {
            ProfileCol spec;
            if (!profile.Columns.TryGetValue((head ? "head." : "body.") + col, out spec))
            {
                bool wanted = rowLabel == "head" || rowLabel == "body";
                return wanted ? Warn(RuleNewColumn, col, head ? "head" : "body", "画像已登记", "视图新增列") : null;
            }
            if (srcNorm == null || tgtNorm == null)
            {
                return null;
            }
            return CheckCol(spec, head, col, rowLabel, Get(srcNorm, col), Get(tgtNorm, col));
        }

        // copy 列与来源不同 → profile_copy；own 列（受保护的除外，它们本来就由桥自己写）与来源相同 → profile_own；mixed、unknown 不告警。
        static ParityViolation CheckCol(ProfileCol spec, bool head, string col, string rowLabel, string srcVal, string tgtVal)
        {
            string rel = Relation(srcVal, tgtVal);
            if (spec.Class == ClassCopy && rel != "SAME" && rel != "BOTH_NULL")
            {
                return Warn(RuleCopy, col, rowLabel, srcVal ?? "", tgtVal ?? "");
            }
            if (spec.Class == ClassOwn && rel == "SAME" && !IsProtected(head, col))
            {
                return Warn(RuleOwn, col, rowLabel, "不照搬来源", tgtVal ?? "");
            }
            return null;
        }

        static ParityViolation Warn(string rule, string col, string row, string expected, string actual)
        {
            ParityViolation v = new ParityViolation();
            v.Rule = rule;
            v.Column = col;
            v.Row = row;
            v.Expected = expected;
            v.Actual = actual;
            return v;
        }

        static string Get(Dictionary<string, string> map, string key)
        {
            string value;
            return map != null && map.TryGetValue(key, out value) ? value : null;
        }

        internal static HashSet<string> ParseCsv(string csv)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(csv))
            {
                return set;
            }
            string[] parts = csv.Split(',');
            for (int i = 0; i < parts.Length; i++)
            {
                string item = parts[i].Trim().ToLowerInvariant();
                if (item.Length > 0)
                {
                    set.Add(item);
                }
            }
            return set;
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
