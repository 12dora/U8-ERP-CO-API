using System;
using System.Collections.Generic;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // U8 总账月末结账检查（balance/MonthCheck）的结果：一个布尔对象（检查项 → 是否通过）。U8 同时把检查报告写进
    // GL_AccJZReport（cno、ctext、iperiod、iyear，按 id 先后就是报告的行序）。同 U8 月末结账向导，只按 GLMonthCheck（结账条件）
    // 放行：它为 false 才不结账；对账各项不平（上下级科目不平等）不拦（U8 客户端和 12f4f11 的桥都不拦），只写进拒绝时的消息。
    internal sealed class PeriodGlCheck
    {
        internal const string Overall = "GLMonthCheck";
        internal const int ReportLines = 10;
        const int LineMax = 80;

        // { U8 的检查项键, 没通过时的叫法 }。对账六项用 U8 对账界面的名称；GLMonthCheck 是 U8 向导放行结账的总判定。
        static readonly string[][] Names = new string[][]
        {
            new string[] { "GLUpper_Lower", "上下级科目不平" },
            new string[] { "GLSum_Vouch", "总账与明细账不平" },
            new string[] { "GLSum_Ass", "总账与辅助账不平" },
            new string[] { "GLAss_Vouch", "辅助账与明细账不平" },
            new string[] { "GLSum_MultiAss", "总账与多辅助账不平" },
            new string[] { "GLAss_MultiAss", "辅助账与多辅助账不平" },
            new string[] { "GLMultiAss_Vouch", "多辅助账与明细账不平" },
            new string[] { Overall, "结账条件不满足（见月度工作报告）" }
        };

        // 含「未结账」「不平」的行（多半是没通过的原因）排在前面，两组内按 id（报告行序）。
        internal const string ReportSql = "SELECT TOP 10 CONVERT(nvarchar(20), ISNULL(cno,N'')) n, CONVERT(nvarchar(200), ctext) t"
            + " FROM GL_AccJZReport WHERE iyear=? AND iperiod=? AND LTRIM(RTRIM(CONVERT(nvarchar(200), ISNULL(ctext,N''))))<>N''"
            + " ORDER BY CASE WHEN CONVERT(nvarchar(200), ctext) LIKE N'%未结账%'"
            + " OR CONVERT(nvarchar(200), ctext) LIKE N'%不平%' THEN 0 ELSE 1 END, id";

        // 没通过的检查项（中文名，含对账各项）。
        public readonly List<string> Failed = new List<string>();
        // GLMonthCheck 的值。
        public bool Allowed;
        // 没通过时报告里选出的几行（ReportSql 的顺序；读不到为空）。
        public List<string> Report = new List<string>();

        // U8 的放行判定（GLMonthCheck）。
        public bool Passed
        {
            get { return Allowed; }
        }

        // 认不出（不是对象、没有 GLMonthCheck、已知项的值不是布尔）返回 null，调用方不结账。
        // 不认识的项：值为 false 同样算没通过（用键名），其他值不看。纯函数，--selftest 用。
        internal static PeriodGlCheck Parse(string body)
        {
            Dictionary<string, object> map = ParseObject(body);
            if (map == null || !map.ContainsKey(Overall))
            {
                return null;
            }
            PeriodGlCheck check = new PeriodGlCheck();
            foreach (string[] pair in Names)
            {
                object value;
                if (!map.TryGetValue(pair[0], out value))
                {
                    continue;
                }
                if (!(value is bool))
                {
                    return null;
                }
                if (!(bool)value)
                {
                    check.Failed.Add(pair[1]);
                }
                if (pair[0] == Overall)
                {
                    check.Allowed = (bool)value;
                }
                map.Remove(pair[0]);
            }
            check.Unknown(map);
            return check;
        }

        void Unknown(Dictionary<string, object> rest)
        {
            foreach (KeyValuePair<string, object> kv in rest)
            {
                if (kv.Value is bool && !(bool)kv.Value)
                {
                    Failed.Add(kv.Key);
                }
            }
        }

        // JSON 对象；不是对象或解析不了返回 null。
        internal static Dictionary<string, object> ParseObject(string body)
        {
            string text = (body ?? "").Trim();
            if (!text.StartsWith("{", StringComparison.Ordinal))
            {
                return null;
            }
            try
            {
                return new JavaScriptSerializer().DeserializeObject(text) as Dictionary<string, object>;
            }
            catch (ArgumentException)
            {
                return null;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        // 409 的消息。纯函数，--selftest 用。
        internal string Message(int year, int period)
        {
            string text = PeriodGate.At(PeriodModules.Gl, year, period) + "U8 月末结账检查未通过：" + string.Join("、", Failed.ToArray());
            return Report.Count == 0 ? text : text + "。检查报告：" + string.Join("；", Report.ToArray());
        }

        // 报告的一行：序号接正文，连续空白并成一个空格，过长截断。纯函数，--selftest 用。
        internal static string Line(string no, string text)
        {
            StringBuilder line = new StringBuilder();
            bool gap = false;
            foreach (char c in (no ?? "") + " " + (text ?? ""))
            {
                if (char.IsWhiteSpace(c))
                {
                    gap = line.Length > 0;
                    continue;
                }
                if (gap)
                {
                    line.Append(' ');
                    gap = false;
                }
                line.Append(c);
            }
            return line.Length > LineMax ? line.ToString(0, LineMax) + "…" : line.ToString();
        }

        // 新连接读该期检查报告最多 ReportLines 个非空行（ReportSql 的顺序）；读不到只记审计（结论仍以 MonthCheck 的回应为准）。
        internal static List<string> ReadReport(WorkContext ctx, int year, int period)
        {
            List<string> lines = new List<string>();
            object conn = null;
            try
            {
                conn = ctx.OpenFresh();
                foreach (Dictionary<string, object> row in Rows.Query(conn, ReportSql, new object[] { year, period }, ReportLines))
                {
                    lines.Add(Line(GlSql.Col(row, "n"), GlSql.Col(row, "t")));
                }
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "GL_AccJZReport " + GlPostTx.FirstLine(ex.Message));
            }
            finally
            {
                AdoXml.Close(conn);
            }
            return lines;
        }
    }
}
