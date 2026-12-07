using System.Collections.Generic;

namespace U8Co
{
    // 销售报价单（卡片 16）新增：把请求表头、表体写进模板 DOM。与销售订单的 Apply 同一套克隆与缺省（SoUnits：本位币、
    // 存货计量单位组），字段名单换成 SaleQuoteFields，不走核对字段（SalePins）。
    internal static partial class SoDom
    {
        internal static void ApplyQuote(object conn, object[] doms, Dictionary<string, object> head, object[] lines,
            string loginDate)
        {
            Dictionary<string, string> headFields = FieldMap(doms[0]);
            Dictionary<string, string> bodyFields = FieldMap(doms[1]);
            if (headFields.Count == 0 || bodyFields.Count == 0)
            {
                throw new BridgeException(500, "internal", "模板没有字段");
            }
            Dictionary<string, string> headRow = SaleQuoteFields.Map(head, headFields, true);
            SoUnits.FillHead(conn, headFields, headRow, head);
            Default(headRow, headFields, "dDate", loginDate);
            Default(headRow, headFields, "cBusType", "普通销售");
            List<Dictionary<string, string>> headRows = new List<Dictionary<string, string>>();
            headRows.Add(headRow);
            Fill(doms[0], headRows);
            List<Dictionary<string, string>> body = new List<Dictionary<string, string>>();
            for (int i = 0; i < lines.Length; i++)
            {
                try
                {
                    body.Add(SaleQuoteFields.Map(lines[i], bodyFields, false));
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, "lines", i);
                }
            }
            SoUnits.Fill(conn, bodyFields, body, headRow);
            Fill(doms[1], body);
        }

        static void Default(Dictionary<string, string> row, Dictionary<string, string> fields, string name, string value)
        {
            string canon;
            if (!fields.TryGetValue(name, out canon))
            {
                return;
            }
            string have;
            if (row.TryGetValue(canon, out have) && have != null && have.Trim().Length > 0)
            {
                return;
            }
            row[canon] = value;
        }
    }
}
