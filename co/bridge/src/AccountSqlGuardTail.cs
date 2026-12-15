using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // AccountSqlGuard 的 INSERT…SELECT 尾部严格解析与记号断言辅助（拆出以保持单文件 <= 500 行）。
    internal static partial class AccountSqlGuard
    {
        // 严格解析 INSERT…SELECT 的 FROM/WHERE 尾部：
        // 仅允许来自同一 UFSystem 表的 N'<source>' 过滤（含可选 NULL 安全 NOT IN），或来自 #u8co_* 临时表的 _rn 区间过滤。
        static void ParseInsertSelectTail(List<SqlTok> toks, ref int i, AccountTableSpec spec)
        {
            if (IsTempTableTok(toks, i))
            {
                ParseTempBatchTail(toks, ref i);
                ExpectEnd(toks, ref i);
                return;
            }
            AccountTableSpec fromSpec = ExpectUfSystemTable(toks, ref i);
            if (!string.Equals(fromSpec.Table, spec.Table, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("UFSystem INSERT SELECT 来源表必须与目标表一致：" + fromSpec.Table);
            }
            ExpectWord(toks, ref i, "WHERE");
            string col = ExpectIdent(toks, ref i);
            if (!string.Equals(col, spec.AccColumn, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("UFSystem INSERT SELECT 过滤列与账套列不匹配：" + col);
            }
            ExpectOp(toks, ref i, "=");
            string srcAcc = ExpectNString(toks, ref i, "来源账套字面量");
            if (!AccountRange.IsAccountCode(srcAcc))
            {
                throw new InvalidOperationException("UFSystem INSERT SELECT 来源账套必须是 3 位数字");
            }
            while (IsWord(toks, i, "AND"))
            {
                i++;
                ParseNullSafeNotInFilter(toks, ref i);
            }
            ExpectEnd(toks, ref i);
        }

        static void ParseTempBatchTail(List<SqlTok> toks, ref int i)
        {
            i++;
            ExpectWord(toks, ref i, "WHERE");
            ExpectIdentName(toks, ref i, "_rn");
            ExpectOp(toks, ref i, ">");
            ExpectParamOrInt(toks, ref i);
            ExpectWord(toks, ref i, "AND");
            ExpectIdentName(toks, ref i, "_rn");
            ExpectOp(toks, ref i, "<=");
            ExpectParamOrInt(toks, ref i);
        }

        static void ParseNullSafeNotInFilter(List<SqlTok> toks, ref int i)
        {
            ExpectKind(toks, ref i, SqlTokKind.LParen, "(");
            string colA = ExpectIdent(toks, ref i);
            ExpectWord(toks, ref i, "IS");
            ExpectWord(toks, ref i, "NULL");
            ExpectWord(toks, ref i, "OR");
            string colB = ExpectIdent(toks, ref i);
            if (!string.Equals(colA, colB, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("UFSystem INSERT SELECT 附加过滤列不一致");
            }
            ExpectWord(toks, ref i, "NOT");
            ExpectWord(toks, ref i, "IN");
            ParseNStringList(toks, ref i);
            ExpectKind(toks, ref i, SqlTokKind.RParen, ")");
        }

        static void ParseNStringList(List<SqlTok> toks, ref int i)
        {
            ExpectKind(toks, ref i, SqlTokKind.LParen, "(");
            ExpectNString(toks, ref i, "过滤字面量");
            while (IsKind(toks, i, SqlTokKind.Comma))
            {
                i++;
                ExpectNString(toks, ref i, "过滤字面量");
            }
            ExpectKind(toks, ref i, SqlTokKind.RParen, ")");
        }

        static void ExpectEnd(List<SqlTok> toks, ref int i)
        {
            if (IsKind(toks, i, SqlTokKind.Semi))
            {
                i++;
            }
            if (i >= toks.Count || toks[i].Kind != SqlTokKind.Eof)
            {
                throw new InvalidOperationException("UFSystem 写入语句尾部含非法附加内容");
            }
        }

        static void ExpectTargetLiteral(List<SqlTok> toks, ref int i, string target)
        {
            string val = ExpectNString(toks, ref i, "目标账套字面量 N'" + target + "'");
            if (!string.Equals(val, target, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("UFSystem 写入缺少目标账套字面量 N'" + target + "'");
            }
        }

        static string ExpectNString(List<SqlTok> toks, ref int i, string label)
        {
            if (i >= toks.Count || toks[i].Kind != SqlTokKind.Str || !toks[i].IsUnicode)
            {
                throw new InvalidOperationException("UFSystem 写入缺少 " + label);
            }
            return toks[i++].Text;
        }

        static void ExpectParam(List<SqlTok> toks, ref int i)
        {
            if (!IsParamTok(toks, i))
            {
                throw new InvalidOperationException("UFSystem UPDATE 赋值必须是参数占位符");
            }
            i++;
        }

        static void ExpectParamOrInt(List<SqlTok> toks, ref int i)
        {
            if (IsParamTok(toks, i))
            {
                i++;
                return;
            }
            ExpectNonNegInt(toks, ref i);
        }

        static int ExpectPositiveInt(List<SqlTok> toks, ref int i)
        {
            int val = ExpectNonNegInt(toks, ref i);
            if (val <= 0)
            {
                throw new InvalidOperationException("DELETE TOP 批量大小必须大于 0");
            }
            return val;
        }

        static int ExpectNonNegInt(List<SqlTok> toks, ref int i)
        {
            if (i >= toks.Count || toks[i].Kind != SqlTokKind.Num)
            {
                throw new InvalidOperationException("缺少整数");
            }
            int val;
            if (!int.TryParse(toks[i].Text, NumberStyles.None, CultureInfo.InvariantCulture, out val) || val < 0)
            {
                throw new InvalidOperationException("整数无效");
            }
            i++;
            return val;
        }

        static void ExpectIdentName(List<SqlTok> toks, ref int i, string expected)
        {
            string actual = ExpectIdent(toks, ref i);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("缺少预期列标识：" + expected);
            }
        }

        static string ExpectIdent(List<SqlTok> toks, ref int i)
        {
            if (i >= toks.Count)
            {
                throw new InvalidOperationException("缺少 SQL 标识符");
            }
            SqlTok t = toks[i];
            if (t.Kind == SqlTokKind.Ident)
            {
                i++;
                return t.Text;
            }
            if (t.Kind == SqlTokKind.Word && t.Text.Length > 0 && t.Text[0] != '@' && t.Text[0] != '#')
            {
                i++;
                return t.Text;
            }
            throw new InvalidOperationException("缺少 SQL 标识符");
        }

        static void ExpectWord(List<SqlTok> toks, ref int i, string word)
        {
            if (!IsWord(toks, i, word))
            {
                throw new InvalidOperationException("缺少预期关键词：" + word);
            }
            i++;
        }

        static void ExpectKind(List<SqlTok> toks, ref int i, SqlTokKind kind, string label)
        {
            if (!IsKind(toks, i, kind))
            {
                throw new InvalidOperationException("缺少预期符号：" + label);
            }
            i++;
        }

        static void ExpectOp(List<SqlTok> toks, ref int i, string op)
        {
            if (i >= toks.Count || toks[i].Kind != SqlTokKind.Op || !string.Equals(toks[i].Text, op, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("缺少预期运算符：" + op);
            }
            i++;
        }

        static bool IsWord(List<SqlTok> toks, int i, string word)
        {
            return i < toks.Count && toks[i].Kind == SqlTokKind.Word
                && string.Equals(toks[i].Text, word, StringComparison.OrdinalIgnoreCase);
        }

        static bool IsKind(List<SqlTok> toks, int i, SqlTokKind kind)
        {
            return i < toks.Count && toks[i].Kind == kind;
        }

        static bool IsParamTok(List<SqlTok> toks, int i)
        {
            return i < toks.Count && toks[i].Kind == SqlTokKind.Word
                && toks[i].Text.Length >= 2 && toks[i].Text[0] == '@';
        }

        static bool IsTempTableTok(List<SqlTok> toks, int i)
        {
            return i < toks.Count && toks[i].Kind == SqlTokKind.Word
                && toks[i].Text.StartsWith("#u8co_", StringComparison.OrdinalIgnoreCase);
        }
    }
}
