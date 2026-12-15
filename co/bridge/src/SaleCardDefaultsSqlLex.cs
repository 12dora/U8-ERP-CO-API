using System.Collections.Generic;

namespace U8Co
{
    // 元数据 SQL 严格词法器适配器：复用共享 SqlLexer，拒绝注释、分号、@ 变量与未知记号。
    internal static class CardSqlLexer
    {
        internal static bool Tokenize(string sql, bool allowRefs, out List<SqlTok> tokens, out string reason)
        {
            return SqlLexer.Tokenize(sql, SqlLexOptions.ForCard(allowRefs), out tokens, out reason);
        }
    }
}
