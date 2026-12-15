using System;

namespace U8Co
{
    // 单条只读 SELECT 严格语法解析器（谓词、CASE、允许函数 ISNULL/UPPER 与列引用；
    // 顶层子句部分见 SaleCardDefaultsSqlParse.cs）。
    internal sealed partial class CardSqlParser
    {
        bool ParseOr()
        {
            if (!ParseAnd())
            {
                return false;
            }
            while (ConsumeWord("or"))
            {
                if (!ParseAnd())
                {
                    return false;
                }
            }
            return true;
        }

        bool ParseAnd()
        {
            if (!ParseBoolAtom())
            {
                return false;
            }
            while (ConsumeWord("and"))
            {
                if (!ParseBoolAtom())
                {
                    return false;
                }
            }
            return true;
        }

        bool ParseBoolAtom()
        {
            if (Cur().Kind == SqlTokKind.LParen)
            {
                int savedPos = pos;
                int savedCols = plan.ColRefs.Count;
                string savedErr = Error;
                if (TryParseParenBool())
                {
                    return true;
                }
                pos = savedPos;
                TrimCols(savedCols);
                Error = savedErr;
            }
            return ParseCompare();
        }

        bool TryParseParenBool()
        {
            if (!EnterDepth())
            {
                return false;
            }
            pos++;
            bool ok = ParseOr() && ConsumeKind(SqlTokKind.RParen) && !IsCompareFollow();
            depth--;
            return ok;
        }

        bool IsCompareFollow()
        {
            SqlTokKind k = Cur().Kind;
            return k == SqlTokKind.Op || IsWord("is") || IsWord("in");
        }

        bool ParseCompare()
        {
            if (!ParseValExpr())
            {
                return false;
            }
            if (ConsumeWord("is"))
            {
                ConsumeWord("not");
                return ConsumeWord("null") ? true : Fail("IS 后缺少 NULL");
            }
            if (ConsumeWord("in"))
            {
                return ParseInList();
            }
            if (!ConsumeKind(SqlTokKind.Op))
            {
                return Fail("条件缺少比较运算符");
            }
            return ParseValExpr();
        }

        bool ParseInList()
        {
            if (!ConsumeKind(SqlTokKind.LParen))
            {
                return Fail("IN 缺少左括号");
            }
            if (!ConsumeLiteral())
            {
                return Fail("IN 仅允许字面量列表");
            }
            while (ConsumeKind(SqlTokKind.Comma))
            {
                if (!ConsumeLiteral())
                {
                    return Fail("IN 仅允许字面量列表");
                }
            }
            return ConsumeKind(SqlTokKind.RParen) ? true : Fail("IN 缺少右括号");
        }

        bool ConsumeLiteral()
        {
            SqlTokKind k = Cur().Kind;
            if (k == SqlTokKind.Str || k == SqlTokKind.Num)
            {
                pos++;
                return true;
            }
            return ConsumeWord("null");
        }

        bool ParseValExpr()
        {
            SqlTok t = Cur();
            if (t.Kind == SqlTokKind.Str || t.Kind == SqlTokKind.Num || t.Kind == SqlTokKind.Param)
            {
                pos++;
                return true;
            }
            if (ConsumeWord("null"))
            {
                return true;
            }
            if (IsWord("case"))
            {
                return ParseCase();
            }
            if (t.Kind == SqlTokKind.LParen)
            {
                return ParseParenVal();
            }
            return ParseFuncOrCol();
        }

        bool ParseParenVal()
        {
            if (!EnterDepth())
            {
                return false;
            }
            pos++;
            bool ok = ParseValExpr() && ConsumeKind(SqlTokKind.RParen);
            depth--;
            return ok ? true : Fail("表达式括号未闭合");
        }

        bool ParseCase()
        {
            if (!EnterDepth())
            {
                return false;
            }
            pos++;
            bool ok = IsWord("when") ? ParseSearchedCase() : ParseSimpleCase();
            depth--;
            return ok;
        }

        bool ParseSearchedCase()
        {
            int branches = 0;
            while (ConsumeWord("when"))
            {
                if (!ParseOr() || !ConsumeWord("then") || !ParseValExpr())
                {
                    return Fail("CASE WHEN 语法非法");
                }
                branches++;
            }
            return FinishCase(branches);
        }

        bool ParseSimpleCase()
        {
            if (!ParseValExpr())
            {
                return Fail("CASE 表达式非法");
            }
            int branches = 0;
            while (ConsumeWord("when"))
            {
                if (!ParseValExpr() || !ConsumeWord("then") || !ParseValExpr())
                {
                    return Fail("CASE WHEN 语法非法");
                }
                branches++;
            }
            return FinishCase(branches);
        }

        bool FinishCase(int branches)
        {
            if (branches == 0)
            {
                return Fail("CASE 缺少 WHEN 分支");
            }
            if (ConsumeWord("else") && !ParseValExpr())
            {
                return Fail("CASE ELSE 表达式非法");
            }
            return ConsumeWord("end") ? true : Fail("CASE 缺少 END");
        }

        bool ParseFuncOrCol()
        {
            SqlTok t = Cur();
            if ((t.Kind == SqlTokKind.Word || t.Kind == SqlTokKind.Ident) && Peek(1).Kind == SqlTokKind.LParen)
            {
                return ParseAllowedFunc();
            }
            return ParseColRef(false);
        }

        // 函数白名单（仅 card 17 元数据实际出现的 2 个纯标量函数）：ISNULL(a, b)、UPPER(a)。
        bool ParseAllowedFunc()
        {
            int wantArgs = AllowedFuncArgs(Cur());
            if (wantArgs <= 0)
            {
                return Fail("查询含未允许的函数");
            }
            if (!EnterDepth())
            {
                return false;
            }
            pos += 2;
            bool ok = ParseFuncArgs(wantArgs) && ConsumeKind(SqlTokKind.RParen);
            depth--;
            return ok ? true : Fail("函数参数数量或语法非法");
        }

        static int AllowedFuncArgs(SqlTok tok)
        {
            if (tok.Kind != SqlTokKind.Word)
            {
                return 0;
            }
            if (string.Equals(tok.Text, "isnull", StringComparison.OrdinalIgnoreCase)) { return 2; }
            if (string.Equals(tok.Text, "upper", StringComparison.OrdinalIgnoreCase)) { return 1; }
            return 0;
        }

        bool ParseFuncArgs(int want)
        {
            for (int i = 0; i < want; i++)
            {
                if (i > 0 && !ConsumeKind(SqlTokKind.Comma))
                {
                    return false;
                }
                if (!ParseValExpr())
                {
                    return false;
                }
            }
            return true;
        }

        bool ParseColRef(bool isOrderBy)
        {
            string first;
            if (!TryReadName(out first))
            {
                return Fail("列名非法");
            }
            string qual = "";
            string col = first;
            if (ConsumeKind(SqlTokKind.Dot))
            {
                qual = first;
                if (!TryReadName(out col))
                {
                    return Fail("列名非法");
                }
                if (Cur().Kind == SqlTokKind.Dot)
                {
                    return Fail("禁止三段式列引用");
                }
            }
            CardSqlColRef item = new CardSqlColRef();
            item.Qualifier = qual;
            item.Column = col;
            item.IsOrderBy = isOrderBy;
            plan.ColRefs.Add(item);
            return true;
        }
    }
}
