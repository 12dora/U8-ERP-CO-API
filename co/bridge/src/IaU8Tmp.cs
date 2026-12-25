using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 非五项核算设置的存货核算结果暂存表（ca_tmpresult2）读写、整表清理与安全中文错误/告警映射。
    internal static partial class IaU8Stage
    {
        const int MaxErrors = 5;
        const int MaxAuditLen = 500;
        public const string TmpBusyMsg = "U8 存货核算结果暂存表（ca_tmpresult2）有未清理的记录，请稍后重试或在 U8 客户端处理";

        const string CountTmpSql = "SELECT COUNT(*) c FROM ca_tmpresult2";
        // SQL 豁免：U8 的结果暂存表没有会话列，只能整表清；写入前已确认表是空的。
        const string ClearTmpSql = "DELETE FROM ca_tmpresult2";
        const string ReadTmpSql = "SELECT cFuncID, ErrMsg, ErrAt, ErrLevel, ErrSubLevel, ErrParams, cInvCode FROM ca_tmpresult2";

        static readonly Dictionary<string, string> ConvTexts = BuildConvTexts();

        static Dictionary<string, string> BuildConvTexts()
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // U8 存货核算校验码 U8.IA.Convolution.NNN 的编号。
            int[] keys = new int[] { 4, 5, 6, 7, 8, 11, 12, 13, 17, 18, 30 };
            string[] vals = new string[]
            {
                "账套选项「零成本出库成本」(cZero)不能为手工输入或结存成本",
                "账套选项「零成本入库成本」(cInCost)不能为手工输入或结存成本",
                "存货核算必须先做期初记账",
                "按存货核算时存在未设置计价方式的存货",
                "按仓库核算时存在未设置计价方式的仓库",
                "存货核算期间不在当前可计算会计月",
                "记账日期早于本年度已有最大记账日期",
                "计划价法或售价法核算的存货未设置计划价或售价",
                "账套选项「最大最小单价」(cMaxMinCost)不能为手工输入或结存成本",
                "账套选项「红字出库成本」(cRedOutCost)不能为手工输入或结存成本",
                "存在未审核单据，无法记账"
            };
            for (int i = 0; i < keys.Length; i++)
            {
                map["U8.IA.Convolution." + keys[i].ToString("D3")] = vals[i];
            }
            return map;
        }

        // ca_tmpresult2 无主键/自增/会话列（已在测试账套表结构核实）：调用前若已有行则 409 拒绝，不整表清空。
        public static void RequireEmptyTmp(object conn)
        {
            if (GlSql.Int(Rows.One(conn, CountTmpSql, new object[0]), "c") > 0)
            {
                throw new BridgeException(409, "state_mismatch", TmpBusyMsg);
            }
        }

        public static void ClearTmpResult(object conn)
        {
            try
            {
                GlSql.Exec(conn, ClearTmpSql, new object[0]);
            }
            catch (Exception)
            {
            }
        }

        // 仅在调用前已确认 ca_tmpresult2 为空时调用：读取结果后整表清空 ca_tmpresult2（该表无主键/自增/会话列，
        // 无法按本请求过滤；与调用期间并发操作 U8 客户端存货核算的用户存在残余竞态，已在文档说明）。
        public static IaTmpParsed ReadAndClearTmp(object conn)
        {
            List<Dictionary<string, object>> rows = Rows.Query(conn, ReadTmpSql, new object[0], 200);
            ClearTmpResult(conn);
            return ParseTmpRows(rows);
        }

        // ca_tmpresult2 行 → 安全中文阻断错误（ErrLevel 0/1）+ 非阻断告警（ErrLevel>1）+ 审计原文。纯函数，--selftest 用。
        internal static IaTmpParsed ParseTmpRows(List<Dictionary<string, object>> rows)
        {
            IaTmpParsed parsed = new IaTmpParsed();
            if (rows == null || rows.Count == 0)
            {
                return parsed;
            }
            List<string> errs = new List<string>();
            StringBuilder audit = new StringBuilder();
            foreach (Dictionary<string, object> row in rows)
            {
                AppendAudit(audit, row);
                int level = ParseLevel(CoRows.Col(row, "ErrLevel"));
                string safe = FormatSafeRow(row);
                if (safe == null)
                {
                    continue;
                }
                List<string> bucket = level <= 1 ? errs : parsed.Warnings;
                if (bucket.Count < MaxErrors && !bucket.Contains(safe))
                {
                    bucket.Add(safe);
                }
            }
            parsed.Error = errs.Count == 0 ? null : string.Join("；", errs.ToArray());
            parsed.AuditRaw = audit.ToString();
            return parsed;
        }

        static void AppendAudit(StringBuilder sb, Dictionary<string, object> row)
        {
            if (sb.Length >= MaxAuditLen)
            {
                return;
            }
            string piece = CoRows.Col(row, "ErrMsg").Trim() + "/L" + CoRows.Col(row, "ErrLevel").Trim()
                + "/" + CoRows.Col(row, "ErrParams").Trim() + "/" + CoRows.Col(row, "cInvCode").Trim();
            if (sb.Length > 0)
            {
                sb.Append("; ");
            }
            int keep = Math.Min(piece.Length, MaxAuditLen - sb.Length);
            sb.Append(piece, 0, keep);
        }

        static string FormatSafeRow(Dictionary<string, object> row)
        {
            string code = CoRows.Col(row, "ErrMsg").Trim();
            if (code.Length == 0)
            {
                return null;
            }
            string mapped;
            string head = ConvTexts.TryGetValue(code, out mapped)
                ? mapped
                : (IsSafeCode(code) ? "存货核算校验未通过（" + code + "），请在 U8 存货核算查看" : "存货核算校验未通过，请在 U8 存货核算查看");
            string detail = SafeTokens(CoRows.Col(row, "ErrParams"), CoRows.Col(row, "cInvCode"));
            return detail.Length > 0 ? head + "（" + detail + "）" : head;
        }

        static int ParseLevel(string raw)
        {
            int n;
            return int.TryParse((raw ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : 0;
        }

        // 只保留纯 ASCII 编码标记（仓库/存货/单号等），绝不向调用方回显任意中文名称。
        static string SafeTokens(string errParams, string invCode)
        {
            List<string> parts = new List<string>();
            foreach (string p in (errParams ?? "").Split('@'))
            {
                string t = p.Trim();
                if (IsSafeCode(t) && !parts.Contains(t))
                {
                    parts.Add(t);
                }
            }
            string inv = (invCode ?? "").Trim();
            if (IsSafeCode(inv) && !parts.Contains(inv))
            {
                parts.Add(inv);
            }
            return string.Join(" ", parts.ToArray());
        }

        internal static bool IsSafeCode(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length > 60)
            {
                return false;
            }
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c >= 128 || (!char.IsLetterOrDigit(c) && "_-./".IndexOf(c) < 0))
                {
                    return false;
                }
            }
            return true;
        }
    }
}
