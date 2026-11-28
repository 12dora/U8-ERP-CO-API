using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Xml;

namespace U8Co
{
    // U8 序列化的现金流量集合（_IXmlSerializable.Save 的结果）：
    // 根元素（U8 里叫 root，属性 iperiod、isignseq、ino_id）下是 struct（各字段的 item）与 rows（每条一个 row，属性是字段值）。
    internal sealed class GlCfSrc
    {
        // <struct>…</struct> 原文，回写时照抄（不带 struct 时 U8 报「不存在的对象」，实测）。
        public string Struct;
        // U8 返回的根元素名，回写时照用。
        public string Root = "root";
        public List<string> Fields = new List<string>();
        public List<Dictionary<string, string>> Rows = new List<Dictionary<string, string>>();
    }

    // 事务里读到的凭证：键、凭证类别序号、制单日期、按行号的分录（科目、辅助核算）和请求里各现金流量项目的名称。
    internal sealed class GlCfVoucher
    {
        public GlKey Key;
        public int Seq;
        public string Date;
        public GlHead Head;
        public List<Dictionary<string, object>> Rows;
        public Dictionary<int, Dictionary<string, object>> Lines = new Dictionary<int, Dictionary<string, object>>();
        public Dictionary<string, string> ItemNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    // 读 U8 的序列化结果，按请求拼新的 <rows>，交给 SaveCashFlowColFromXml。
    // 行的取值照 U8 自己序列化的样子：凭证键、行号、科目和辅助核算取凭证分录，现金流量项目与金额取请求；
    // 原币、数量份额写 0；同一（分录、项目）原来有的行沿用其 key、RowGuid 和自定义项，新行生成 key、RowGuid 留空（实测可保存）。
    internal static class GlCashFlowXml
    {
        static readonly string[] AuxFields = new string[] { "cdept_id", "cperson_id", "ccus_id", "csup_id", "citem_class", "citem_id" };
        static readonly string[] AuxCols = new string[] { "dept", "person", "cus", "sup", "icls", "item" };
        static readonly string[] ZeroFields = new string[] { "md_f", "mc_f", "nd_s", "nc_s" };

        public static GlCfSrc Parse(string xml)
        {
            string text = xml ?? "";
            int start = text.IndexOf("<struct", StringComparison.Ordinal);
            int end = text.IndexOf("</struct>", StringComparison.Ordinal);
            if (start < 0 || end < start)
            {
                throw Rejected("U8 返回的现金流量结构无法识别");
            }
            GlCfSrc src = new GlCfSrc();
            src.Struct = text.Substring(start, end + "</struct>".Length - start);
            XmlDocument doc = new XmlDocument();
            doc.XmlResolver = null;
            try
            {
                doc.LoadXml(text);
            }
            catch (XmlException)
            {
                throw Rejected("U8 返回的现金流量结构无法识别");
            }
            src.Root = doc.DocumentElement.Name;
            Fields(doc, src);
            if (src.Fields.IndexOf("cCashItem") < 0 || src.Fields.IndexOf("inid") < 0)
            {
                throw Rejected("U8 返回的现金流量结构无法识别");
            }
            foreach (XmlNode row in Under(doc, "rows/row"))
            {
                Dictionary<string, string> one = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (XmlAttribute attr in row.Attributes)
                {
                    one[attr.Name] = attr.Value;
                }
                src.Rows.Add(one);
            }
            return src;
        }

        // 相对根元素选取（U8 的根元素名是 root）。
        static XmlNodeList Under(XmlDocument doc, string xpath)
        {
            return doc.DocumentElement.SelectNodes(xpath);
        }

        static void Fields(XmlDocument doc, GlCfSrc src)
        {
            foreach (XmlNode item in Under(doc, "struct/item"))
            {
                XmlAttribute name = item.Attributes == null ? null : item.Attributes["name"];
                if (name != null && name.Value.Length > 0)
                {
                    src.Fields.Add(name.Value);
                }
            }
        }

        // 新的完整 XML：根属性用凭证键，struct 照抄，rows 按请求顺序。
        public static string Build(GlCfSrc src, GlCfVoucher v, GlCfAsk ask)
        {
            Dictionary<string, Queue<Dictionary<string, string>>> pool = Pool(src);
            StringBuilder sb = new StringBuilder();
            sb.Append('<').Append(src.Root).Append(" iperiod='").Append(Int(v.Key.Period)).Append("' isignseq='").Append(Int(v.Seq))
                .Append("' ino_id='").Append(Int(v.Key.No)).Append("'>").Append(src.Struct).Append("\r\n<rows>\r\n");
            foreach (GlCfLine line in ask.Lines)
            {
                foreach (GlFlow flow in line.Flows)
                {
                    Dictionary<string, string> row = Reuse(pool, line.Entry, flow.Item);
                    Fill(row, v, line.Entry, flow);
                    Append(sb, src.Fields, row);
                }
            }
            sb.Append("</rows></").Append(src.Root).Append('>');
            return sb.ToString();
        }

        static Dictionary<string, Queue<Dictionary<string, string>>> Pool(GlCfSrc src)
        {
            Dictionary<string, Queue<Dictionary<string, string>>> pool =
                new Dictionary<string, Queue<Dictionary<string, string>>>(StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string, string> row in src.Rows)
            {
                string key = PoolKey(Attr(row, "inid"), Attr(row, "cCashItem"));
                Queue<Dictionary<string, string>> list;
                if (!pool.TryGetValue(key, out list))
                {
                    list = new Queue<Dictionary<string, string>>();
                    pool[key] = list;
                }
                list.Enqueue(row);
            }
            return pool;
        }

        // 原来就有的（分录、项目）行沿用 key、RowGuid 和其余属性（自定义项）；新行生成 key（集合键，不落库），RowGuid 留空。
        static Dictionary<string, string> Reuse(Dictionary<string, Queue<Dictionary<string, string>>> pool, int entry, string item)
        {
            Queue<Dictionary<string, string>> list;
            if (pool.TryGetValue(PoolKey(Int(entry), item), out list) && list.Count > 0)
            {
                return new Dictionary<string, string>(list.Dequeue(), StringComparer.OrdinalIgnoreCase);
            }
            Dictionary<string, string> row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            row["key"] = NewKey();
            row["RowGuid"] = "";
            return row;
        }

        static void Fill(Dictionary<string, string> row, GlCfVoucher v, int entry, GlFlow flow)
        {
            Dictionary<string, object> line = v.Lines[entry];
            row["iYear"] = Int(v.Key.Year);
            row["iPeriod"] = Int(v.Key.Period);
            row["iSignSeq"] = Int(v.Seq);
            row["csign"] = v.Key.Sign;
            row["iNo_id"] = Int(v.Key.No);
            row["inid"] = Int(entry);
            row["cCashItem"] = flow.Item;
            string name;
            row["cCashItemName"] = v.ItemNames.TryGetValue(flow.Item, out name) ? name : "";
            row["md"] = Money(flow.Debit);
            row["mc"] = Money(flow.Credit);
            row["ccode"] = GlSql.Col(line, "ccode");
            row["ccode_name"] = GlSql.Col(line, "ccode_name");
            foreach (string zero in ZeroFields)
            {
                row[zero] = "0";
            }
            for (int i = 0; i < AuxFields.Length; i++)
            {
                row[AuxFields[i]] = GlSql.Col(line, AuxCols[i]);
            }
            row["dbill_date"] = U8Date(v.Date);
        }

        // 属性按 struct 的字段顺序；struct 里有、行里没有的写空串。
        static void Append(StringBuilder sb, List<string> fields, Dictionary<string, string> row)
        {
            sb.Append("<row");
            foreach (string field in fields)
            {
                sb.Append(' ').Append(field).Append("='").Append(Esc(Attr(row, field))).Append('\'');
            }
            sb.Append(" />\r\n");
        }

        // U8 序列化的日期形如 2026/9/23。
        internal static string U8Date(string ymd)
        {
            DateTime day;
            if (!DateTime.TryParseExact(ymd ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            {
                throw new BridgeException(500, "internal", "凭证日期无法识别");
            }
            return Int(day.Year) + "/" + Int(day.Month) + "/" + Int(day.Day);
        }

        internal static string Money(decimal value)
        {
            return value.ToString("0.##", CultureInfo.InvariantCulture);
        }

        // 同 U8 的形状：32 位十六进制加 8 个 0。
        internal static string NewKey()
        {
            return Guid.NewGuid().ToString("N").ToUpperInvariant() + "00000000";
        }

        internal static string Esc(string value)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char ch in value ?? "")
            {
                switch (ch)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '\'': sb.Append("&apos;"); break;
                    case '"': sb.Append("&quot;"); break;
                    default: sb.Append(ch); break;
                }
            }
            return sb.ToString();
        }

        static string Attr(Dictionary<string, string> row, string name)
        {
            string value;
            return row.TryGetValue(name, out value) && value != null ? value : "";
        }

        static string PoolKey(string entry, string item)
        {
            return (entry ?? "").Trim() + "\n" + (item ?? "").Trim();
        }

        static string Int(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        internal static BridgeException Rejected(string message)
        {
            return new BridgeException(409, "u8_rejected", message);
        }
    }
}
