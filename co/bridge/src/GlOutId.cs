namespace U8Co
{
    // 按单据找它的凭证行（凭证行原始单据号 coutid）：制单写单号本身；U8 客户端修改凭证后改成「单号 分录号」
    // （U8 制单有时也这样写），客户端插入的行为 NULL（这一行找不到，同一凭证的其余行仍找得到）。
    // 条件 = 等于单号，或以「单号 + 空格」开头（LIKE 通配符转义，单号 code2 不会被 code 带上）。
    internal static class GlOutId
    {
        // alias：GL_accvouch 的别名（常量，可为空）；两个参数，按 Args 的顺序。
        internal static string Cond(string alias)
        {
            string col = (alias.Length > 0 ? alias + "." : "") + "coutid";
            return "(" + col + "=? or " + col + " like ? escape N'\\')";
        }

        internal static object[] Args(string code)
        {
            return new object[] { code, Like(code) };
        }

        // 「单号 + 空格」开头的 LIKE 模式（\ 转义）。
        internal static string Like(string code)
        {
            return ArcRead.Like((code ?? "") + " ", false);
        }
    }
}
