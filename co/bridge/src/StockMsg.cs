using System;
using System.Collections.Generic;
using System.Text;
using System.Xml;

namespace U8Co
{
    // 现存量不足的 domMsg，以及库存单据的响应体。
    internal static class StockMsg
    {
        const string FixedOnHand = "icurquantity";
        const string FixedAvail = "iavaquantity";
        const string FixedForecast = "iforquantity";

        public static string Shortage(object dom)
        {
            if (dom == null)
            {
                return "";
            }
            try
            {
                return ShortageXml(Values.Text(ComUtil.Get(dom, "xml")));
            }
            catch (Exception)
            {
                return "";
            }
        }

        // 解析 zeroout XML 并格式化库存短缺摘要；优先读固定属性名，缺失时才退回 zerocaption 标题匹配。纯函数，--selftest 用。
        internal static string ShortageXml(string xml)
        {
            string raw = (xml ?? "").Trim();
            if (raw.Length == 0)
            {
                return "";
            }
            try
            {
                XmlDocument doc = new XmlDocument();
                doc.XmlResolver = null;
                doc.LoadXml(raw);
                XmlNodeList outs = doc.SelectNodes("//*[local-name()='zeroout']");
                return FromOuts(outs);
            }
            catch (Exception)
            {
                return "";
            }
        }

        public static ApiResult Loaded(VoucherKind kind, int id, Dictionary<string, object> head,
            List<Dictionary<string, object>> lines)
        {
            Dictionary<string, object> body = Base(kind, id);
            body["code"] = Col(head, kind.CodeColumn);
            body["head"] = head;
            body["lines"] = lines;
            body["state"] = State(head, kind);
            return ApiResult.Ok(body);
        }

        public static ApiResult Verified(WorkItem item, VoucherKind kind, int id, string action,
            Dictionary<string, object> row, List<Dictionary<string, object>> generated)
        {
            Dictionary<string, object> body = Base(kind, id);
            body["acc"] = item.Acc ?? "";
            body["action"] = action;
            body["verified_by"] = Col(row, kind.VerifierColumn);
            body["verified_at"] = Col(row, kind.VerifyDateColumn);
            if (generated != null)
            {
                body["generated"] = generated;
            }
            return ApiResult.Ok(body);
        }

        // 限额领料单审核（结束本轮）：没有审核人，只回本轮状态。
        public static ApiResult RoundEnded(WorkItem item, VoucherKind kind, int id, Dictionary<string, object> row)
        {
            Dictionary<string, object> body = Base(kind, id);
            body["acc"] = item.Acc ?? "";
            body["action"] = "verify";
            Dictionary<string, object> state = new Dictionary<string, object>();
            state["round_open"] = StockLimit.RoundOpen(row);
            body["state"] = state;
            return ApiResult.Ok(body);
        }

        public static ApiResult Created(VoucherKind kind, int id, Dictionary<string, object> row)
        {
            Dictionary<string, object> body = Base(kind, id);
            body["code"] = Col(row, kind.CodeColumn);
            body["state"] = State(row, kind);
            return ApiResult.Ok(body);
        }

        public static ApiResult Gone(VoucherKind kind, int id)
        {
            Dictionary<string, object> body = Base(kind, id);
            body["deleted"] = true;
            return ApiResult.Ok(body);
        }

        public static string Col(Dictionary<string, object> row, string name)
        {
            if (row == null || name == null)
            {
                return "";
            }
            foreach (KeyValuePair<string, object> kv in row)
            {
                if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    return Values.Text(kv.Value).Trim();
                }
            }
            return "";
        }

        static string FromOuts(XmlNodeList outs)
        {
            if (outs == null)
            {
                return "";
            }
            StringBuilder buf = new StringBuilder();
            int left = 10;
            for (int i = 0; i < outs.Count && left > 0; i++)
            {
                left = AppendOut(buf, outs[i], left);
            }
            return buf.ToString();
        }

        static int AppendOut(StringBuilder buf, XmlNode zero, int left)
        {
            if (zero == null)
            {
                return left;
            }
            XmlNode caption = zero.SelectSingleNode(".//*[local-name()='zerocaption']");
            Cols cols = new Cols();
            cols.OnHand = Column(caption, "现存");
            cols.Avail = Column(caption, "可用");
            cols.Forecast = Column(caption, "预计可用");
            cols.HasForecast = HasAttr(caption, FixedForecast) || cols.Forecast.Length > 0;
            XmlNodeList rows = zero.SelectNodes(".//*[local-name()='row']");
            return AppendRows(buf, rows, cols, left);
        }

        // zeroout 行上按 zerocaption 标题匹配到的兜底列（与固定属性名独立保存；行上优先取固定属性名，缺值时退回此处）。
        sealed class Cols
        {
            public string OnHand = "";
            public string Avail = "";
            public string Forecast = "";
            public bool HasForecast;
        }

        static int AppendRows(StringBuilder buf, XmlNodeList rows, Cols cols, int left)
        {
            if (rows == null)
            {
                return left;
            }
            for (int i = 0; i < rows.Count && left > 0; i++)
            {
                if (buf.Length > 0)
                {
                    buf.Append('；');
                }
                buf.Append(Line(rows[i], cols));
                left = left - 1;
            }
            return left;
        }

        // zerocaption 的属性名是列名，属性值是标题（如 icurquantity「现存数量」、iavaquantity「可用数量」、
        // iforquantity「预计可用数量」）。按属性顺序取第一个标题以 label 开头的列作为兜底。
        static string Column(XmlNode caption, string label)
        {
            if (caption == null || caption.Attributes == null)
            {
                return "";
            }
            foreach (XmlAttribute attr in caption.Attributes)
            {
                string val = (attr.Value ?? "").Trim();
                if (val.StartsWith(label, StringComparison.Ordinal))
                {
                    return attr.Name;
                }
            }
            return "";
        }

        // 审核时 U8 在 zeroout 行的「单据数量」(iquantity) 填 0，缺口看「预计可用数量」(现存 - 待出 + 待入，负数即短缺)：
        // 只在非 0 时报单据数量，预计可用有列就报。
        static string Line(XmlNode row, Cols cols)
        {
            string onHand = RowValue(row, FixedOnHand, cols.OnHand);
            string avail = RowValue(row, FixedAvail, cols.Avail);
            string forecast = RowValue(row, FixedForecast, cols.Forecast);
            StringBuilder line = new StringBuilder();
            line.Append("存货 ").Append(Attr(row, "cinvcode")).Append(' ').Append(Attr(row, "cinvname"));
            line.Append(" 现存 ").Append(onHand);
            line.Append(" 可用 ").Append(avail);
            if (forecast.Length > 0 || cols.HasForecast)
            {
                line.Append(" 预计可用 ").Append(forecast);
            }
            string qty = Attr(row, "iquantity");
            if (qty.Length > 0 && !IsZero(qty))
            {
                line.Append(" 单据数量 ").Append(qty);
            }
            return line.ToString();
        }

        static string RowValue(XmlNode row, string fixedName, string fallbackCol)
        {
            string direct = Attr(row, fixedName);
            if (direct.Length > 0)
            {
                return direct;
            }
            return fallbackCol.Length > 0 && !string.Equals(fallbackCol, fixedName, StringComparison.OrdinalIgnoreCase)
                ? Attr(row, fallbackCol) : "";
        }

        static bool IsZero(string text)
        {
            decimal value;
            return decimal.TryParse(text, System.Globalization.NumberStyles.Number,
                System.Globalization.CultureInfo.InvariantCulture, out value) && value == 0m;
        }

        static bool HasAttr(XmlNode node, string want)
        {
            if (node == null || node.Attributes == null || string.IsNullOrEmpty(want))
            {
                return false;
            }
            if (node.Attributes[want] != null)
            {
                return true;
            }
            foreach (XmlAttribute attr in node.Attributes)
            {
                if (string.Equals(attr.Name, want, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        static string Attr(XmlNode node, string want)
        {
            if (node == null || node.Attributes == null || string.IsNullOrEmpty(want))
            {
                return "";
            }
            XmlAttribute direct = node.Attributes[want];
            if (direct != null)
            {
                return (direct.Value ?? "").Trim();
            }
            foreach (XmlAttribute attr in node.Attributes)
            {
                if (string.Equals(attr.Name, want, StringComparison.OrdinalIgnoreCase))
                {
                    return (attr.Value ?? "").Trim();
                }
            }
            return "";
        }

        static Dictionary<string, object> Base(VoucherKind kind, int id)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["type"] = kind.Name ?? "";
            body["id"] = id;
            return body;
        }

        static Dictionary<string, object> State(Dictionary<string, object> row, VoucherKind kind)
        {
            string who = Col(row, kind.VerifierColumn);
            Dictionary<string, object> state = new Dictionary<string, object>();
            state["verified"] = who.Length > 0;
            state["verifier"] = who;
            state["verified_at"] = Col(row, kind.VerifyDateColumn);
            return state;
        }
    }
}
