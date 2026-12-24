using System;
using System.Collections.Generic;

namespace U8Co
{
    // 取消制单带 ids（同制单的 ids，可以混合类型）：凭证须恰好由这些单据的原始往来明细生成，多一张、少一张都 409。
    // 返回按请求顺序的来源单据，供响应 sources 与预演用。
    internal static class ArapVoucherDropSet
    {
        const string DocsSql = "select distinct isnull(cVouchType,N'') as t, isnull(cVouchID,N'') as c from {detail} where cPZid=?";

        public static List<InvoiceSource> Sources(object conn, VoucherDropAsk ask)
        {
            if (!ArapVoucherDrop.OnlyOriginal(conn, ask))
            {
                throw ArapVoucherDoc.Refuse("该凭证不是只由单据制单生成的，不能按 ids 取消制单");
            }
            List<InvoiceSource> asked = new List<InvoiceSource>();
            foreach (VoucherDocRef one in ask.Refs)
            {
                Dictionary<string, object> head = ArapVoucherDoc.Head(conn, one.Kind, one.Id);
                ArapVoucherDoc.CheckKind(one.Kind, ask.Flag, head);
                InvoiceSource source = new InvoiceSource();
                source.Kind = one.Kind;
                source.Id = one.Id;
                source.Code = CoRows.Col(head, "code");
                source.VType = CoRows.Col(head, "vtype");
                asked.Add(source);
            }
            List<Dictionary<string, object>> found = Rows.Query(conn, DocsSql.Replace("{detail}", WriteoffSql.Detail(ask.Flag)),
                new object[] { ask.PzId }, ArapVoucherRedoCheck.SourceLimit + 1);
            CheckSame(asked, found);
            return asked;
        }

        // 纯判断（自检覆盖）：请求的单据与凭证引用的单据（单据类型 + 单号）一一对应。
        internal static void CheckSame(List<InvoiceSource> asked, List<Dictionary<string, object>> found)
        {
            HashSet<string> left = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string, object> row in found)
            {
                left.Add(Key(CoRows.Col(row, "t"), CoRows.Col(row, "c")));
            }
            foreach (InvoiceSource one in asked)
            {
                if (!left.Remove(Key(one.VType, one.Code)))
                {
                    throw ArapVoucherDoc.Refuse("凭证不是由单据 " + one.Code + " 生成的");
                }
            }
            if (left.Count > 0)
            {
                throw ArapVoucherDoc.Refuse("凭证还包含 ids 之外的单据");
            }
        }

        static string Key(string type, string code)
        {
            return type.Trim() + ":" + code.Trim();
        }
    }
}
