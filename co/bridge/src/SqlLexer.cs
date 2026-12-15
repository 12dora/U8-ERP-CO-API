using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    internal enum SqlTokKind
    {
        Word,
        Ident,
        Str,
        Num,
        Param,
        Op,
        Star,
        Comma,
        Dot,
        LParen,
        RParen,
        Semi,
        Eof
    }

    internal sealed class SqlTok
    {
        public SqlTokKind Kind;
        public string Text = "";
        public bool IsUnicode;
        public int Start;
        public int End;
        public string RefSec = "";
        public string RefCol = "";
    }

    internal sealed class SqlLexOptions
    {
        public int MaxTokens = 512;
        public int MaxWordLen = 64;
        public bool AllowRefs;
        public bool RejectCardRefHints;
        public bool StrictQuotedIdent;
        public bool AllowSemicolon;
        public bool AllowPrefixChars;

        public static SqlLexOptions ForCard(bool allowRefs)
        {
            SqlLexOptions o = new SqlLexOptions();
            o.MaxTokens = 512;
            o.MaxWordLen = 64;
            o.AllowRefs = allowRefs;
            o.RejectCardRefHints = true;
            o.StrictQuotedIdent = true;
            o.AllowSemicolon = false;
            o.AllowPrefixChars = false;
            return o;
        }

        public static SqlLexOptions ForAccountGuard()
        {
            SqlLexOptions o = new SqlLexOptions();
            o.MaxTokens = 4096;
            o.MaxWordLen = 128;
            o.AllowRefs = false;
            o.RejectCardRefHints = false;
            o.StrictQuotedIdent = false;
            o.AllowSemicolon = true;
            o.AllowPrefixChars = true;
            return o;
        }
    }

    // 共享 T-SQL 严格词法器（全仓唯一属主，供 CardSqlLexer 与 AccountSqlGuard 共用）：
    // 正确切分字符串（含 '' 转义与 N'...' 前缀）、方括号标识符（含 ]] 转义）与双引号标识符（含 "" 转义），
    // 拒绝注释（--、/*、*/）与未闭合字面量。
    internal static class SqlLexer
    {
        internal static bool Tokenize(string sql, SqlLexOptions opts, out List<SqlTok> tokens, out string reason)
        {
            tokens = new List<SqlTok>();
            reason = "";
            SqlLexOptions cfg = opts ?? SqlLexOptions.ForCard(false);
            string text = sql == null ? "" : sql.Trim();
            if (text.Length == 0)
            {
                reason = "查询为空";
                return false;
            }
            if (!ScanAll(text, cfg, tokens, out reason))
            {
                return false;
            }
            tokens.Add(MakeTok(SqlTokKind.Eof, "", text.Length, text.Length));
            return true;
        }

        static bool ScanAll(string text, SqlLexOptions cfg, List<SqlTok> tokens, out string reason)
        {
            reason = "";
            int i = 0;
            while (i < text.Length)
            {
                if (char.IsWhiteSpace(text[i]))
                {
                    i++;
                    continue;
                }
                if (tokens.Count >= cfg.MaxTokens)
                {
                    reason = "查询记号过多";
                    return false;
                }
                SqlTok tok;
                if (!ReadNext(text, ref i, cfg, out tok, out reason))
                {
                    return false;
                }
                tokens.Add(tok);
            }
            return true;
        }

        static bool ReadNext(string text, ref int i, SqlLexOptions cfg, out SqlTok tok, out string reason)
        {
            tok = null;
            reason = "";
            char c = text[i];
            if (IsCommentStart(text, i))
            {
                reason = "查询禁止包含注释";
                return false;
            }
            if (IsUnicodeStrStart(text, i) || c == '\'')
            {
                return ReadString(text, ref i, cfg, out tok, out reason);
            }
            if (c == '[' || c == '"')
            {
                return ReadQuotedIdent(text, ref i, cfg, out tok, out reason);
            }
            if (IsDigit(c))
            {
                return ReadNumber(text, ref i, out tok, out reason);
            }
            if (IsWordStart(c, cfg.AllowPrefixChars))
            {
                return ReadWord(text, ref i, cfg, out tok, out reason);
            }
            return ReadPunctOrOp(text, ref i, cfg, out tok, out reason);
        }

        static bool IsCommentStart(string text, int i)
        {
            if (i + 1 >= text.Length)
            {
                return false;
            }
            char a = text[i];
            char b = text[i + 1];
            return (a == '-' && b == '-') || (a == '/' && b == '*') || (a == '*' && b == '/');
        }

        static bool IsUnicodeStrStart(string text, int i)
        {
            return (text[i] == 'N' || text[i] == 'n') && i + 1 < text.Length && text[i + 1] == '\'';
        }

        static bool ReadString(string text, ref int i, SqlLexOptions cfg, out SqlTok tok, out string reason)
        {
            tok = null;
            reason = "";
            int start = i;
            bool isUnicode = text[i] == 'N' || text[i] == 'n';
            if (isUnicode)
            {
                i++;
            }
            i++;
            StringBuilder sb = new StringBuilder();
            if (!ScanEscapedBody(text, ref i, '\'', sb))
            {
                reason = "查询字符串未闭合";
                return false;
            }
            if (!BuildStringTok(sb.ToString(), isUnicode, cfg, out tok, out reason))
            {
                return false;
            }
            tok.Start = start;
            tok.End = i;
            return true;
        }

        static bool BuildStringTok(
            string content, bool isUnicode, SqlLexOptions cfg, out SqlTok tok, out string reason)
        {
            tok = null;
            reason = "";
            if (cfg.AllowRefs)
            {
                string sec;
                string col;
                if (SaleCardDefaultsExpr.TryParseFieldRef(content, out sec, out col))
                {
                    tok = MakeTok(SqlTokKind.Param, "?", 0, 0);
                    tok.RefSec = sec;
                    tok.RefCol = col;
                    return true;
                }
            }
            if (cfg.RejectCardRefHints && HasFieldRefHint(content))
            {
                reason = cfg.AllowRefs ? "参照查询含未支持占位符" : "查询含未解析占位符";
                return false;
            }
            tok = MakeTok(SqlTokKind.Str, content, 0, 0);
            tok.IsUnicode = isUnicode;
            return true;
        }

        static bool ReadQuotedIdent(string text, ref int i, SqlLexOptions cfg, out SqlTok tok, out string reason)
        {
            tok = null;
            reason = "";
            int start = i;
            char close = text[i] == '[' ? ']' : '"';
            i++;
            StringBuilder sb = new StringBuilder();
            if (!ScanEscapedBody(text, ref i, close, sb))
            {
                reason = "查询标识符未闭合";
                return false;
            }
            string ident = sb.ToString();
            if (ident.Length == 0 || (cfg.StrictQuotedIdent && !SaleCardDefaultsExpr.IsIdent(ident)))
            {
                reason = "查询标识符含非法字符";
                return false;
            }
            tok = MakeTok(SqlTokKind.Ident, ident, start, i);
            return true;
        }

        // 通用成对转义扫描：单引号 ''、方括号 ]]、双引号 ""。
        static bool ScanEscapedBody(string text, ref int i, char close, StringBuilder sb)
        {
            while (i < text.Length)
            {
                if (text[i] == close)
                {
                    if (i + 1 < text.Length && text[i + 1] == close)
                    {
                        sb.Append(close);
                        i += 2;
                        continue;
                    }
                    i++;
                    return true;
                }
                sb.Append(text[i]);
                i++;
            }
            return false;
        }

        static bool ReadNumber(string text, ref int i, out SqlTok tok, out string reason)
        {
            tok = null;
            reason = "";
            int start = i;
            bool hasDot = false;
            while (i < text.Length)
            {
                if (IsDigit(text[i]))
                {
                    i++;
                    continue;
                }
                if (CanTakeDot(text, i, hasDot))
                {
                    hasDot = true;
                    i++;
                    continue;
                }
                break;
            }
            if (i < text.Length && (IsWordStart(text[i], false) || text[i] == '.'))
            {
                reason = "查询数字格式非法";
                return false;
            }
            tok = MakeTok(SqlTokKind.Num, text.Substring(start, i - start), start, i);
            return true;
        }

        static bool CanTakeDot(string text, int i, bool hasDot)
        {
            return !hasDot && text[i] == '.' && i + 1 < text.Length && IsDigit(text[i + 1]);
        }

        static bool ReadWord(string text, ref int i, SqlLexOptions cfg, out SqlTok tok, out string reason)
        {
            tok = null;
            reason = "";
            int start = i;
            i++;
            while (i < text.Length && IsWordPart(text[i], cfg.AllowPrefixChars))
            {
                i++;
            }
            string w = text.Substring(start, i - start);
            if (w.Length > cfg.MaxWordLen)
            {
                reason = "查询标识符过长";
                return false;
            }
            tok = MakeTok(SqlTokKind.Word, w, start, i);
            return true;
        }

        static bool ReadPunctOrOp(string text, ref int i, SqlLexOptions cfg, out SqlTok tok, out string reason)
        {
            tok = null;
            reason = "";
            int start = i;
            if (i + 1 < text.Length)
            {
                string two = text.Substring(i, 2);
                if (two == "<>" || two == "!=" || two == "<=" || two == ">=")
                {
                    i += 2;
                    tok = MakeTok(SqlTokKind.Op, two, start, i);
                    return true;
                }
            }
            return ReadSingleChar(text, ref i, cfg, out tok, out reason);
        }

        static bool ReadSingleChar(string text, ref int i, SqlLexOptions cfg, out SqlTok tok, out string reason)
        {
            tok = null;
            reason = "";
            int start = i;
            char c = text[i];
            SqlTokKind kind;
            if (!TryMapSingle(c, cfg.AllowSemicolon, out kind))
            {
                reason = "查询含禁止记号";
                return false;
            }
            i++;
            tok = MakeTok(kind, c.ToString(), start, i);
            return true;
        }

        static bool TryMapSingle(char c, bool allowSemi, out SqlTokKind kind)
        {
            if ("=<>".IndexOf(c) >= 0) { kind = SqlTokKind.Op; return true; }
            if (c == '*') { kind = SqlTokKind.Star; return true; }
            if (c == ',') { kind = SqlTokKind.Comma; return true; }
            if (c == '.') { kind = SqlTokKind.Dot; return true; }
            if (c == '(') { kind = SqlTokKind.LParen; return true; }
            if (c == ')') { kind = SqlTokKind.RParen; return true; }
            if (c == ';' && allowSemi) { kind = SqlTokKind.Semi; return true; }
            kind = SqlTokKind.Eof;
            return false;
        }

        static SqlTok MakeTok(SqlTokKind kind, string text, int start, int end)
        {
            SqlTok t = new SqlTok();
            t.Kind = kind;
            t.Text = text;
            t.Start = start;
            t.End = end;
            return t;
        }

        static bool HasFieldRefHint(string text)
        {
            return text.IndexOf("[T,", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("[B,", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool IsDigit(char c)
        {
            return c >= '0' && c <= '9';
        }

        static bool IsWordStart(char c, bool allowPrefix)
        {
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_')
            {
                return true;
            }
            return allowPrefix && (c == '@' || c == '#');
        }

        static bool IsWordPart(char c, bool allowPrefix)
        {
            if (IsWordStart(c, allowPrefix) || IsDigit(c))
            {
                return true;
            }
            return allowPrefix && c == '$';
        }
    }
}
