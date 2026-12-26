using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace U8CoManager
{
    /// <summary>可以改动后写回的 JSON 文件：键的顺序和不认识的内容保留，按两格缩进重排。</summary>
    public static class JsonText
    {
        const int Indent = 2;

        public static Dictionary<string, object> Parse(string text)
        {
            JavaScriptSerializer reader = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            Dictionary<string, object> map = null;
            try
            {
                map = reader.DeserializeObject((text ?? "").TrimStart('\uFEFF')) as Dictionary<string, object>;
            }
            catch (ArgumentException)
            {
            }
            catch (InvalidOperationException)
            {
            }
            if (map == null)
            {
                throw new ToolException("写入规则文件不是有效的 JSON，请先修复该文件。");
            }
            return map;
        }

        // 字符串或数字；字符串整个跳过，里面的数字不算。
        static readonly Regex Token = new Regex("\"(?:[^\"\\\\]|\\\\.)*\"|-?[0-9]+(?:\\.[0-9]+)?(?:[eE][-+]?[0-9]+)?", RegexOptions.CultureInvariant);

        /// <summary>读入再写回后每个数字的值都不变。位数超过 .NET 精度的数字会变，这样的文件不能由本工具改写。</summary>
        public static bool Exact(string text)
        {
            object value;
            try
            {
                value = Parse(text);
            }
            catch (ToolException)
            {
                // 不是有效的 JSON 时由规则的状态说明，改写时也会拒绝。
                return true;
            }
            return Numbers(text) == Numbers(Write(value));
        }

        static string Numbers(string text)
        {
            StringBuilder found = new StringBuilder();
            foreach (Match match in Token.Matches(text))
            {
                if (match.Value[0] != '"')
                {
                    found.Append(Plain(match.Value)).Append(' ');
                }
            }
            return found.ToString();
        }

        // 同一个值只有一种写法：有效数字和以 10 为底的指数。
        static string Plain(string number)
        {
            string[] parts = number.ToLowerInvariant().Split('e');
            int exponent = 0;
            if (parts.Length > 1 && !int.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
            {
                return number;
            }
            bool negative = parts[0][0] == '-';
            string[] halves = parts[0].TrimStart('-').Split('.');
            string digits = string.Concat(halves).TrimStart('0');
            string kept = digits.TrimEnd('0');
            long power = (long)exponent + digits.Length - kept.Length - (halves.Length > 1 ? halves[1].Length : 0);
            return kept.Length == 0 ? "0" : (negative ? "-" : "") + kept + "e" + power.ToString(CultureInfo.InvariantCulture);
        }

        public static string Write(object value)
        {
            StringBuilder text = new StringBuilder();
            Append(text, value, 0);
            return text.Append('\n').ToString();
        }

        static void Append(StringBuilder text, object value, int depth)
        {
            IDictionary<string, object> map = value as IDictionary<string, object>;
            IList list = value as IList;
            if (map != null)
            {
                List<Action> items = new List<Action>();
                foreach (KeyValuePair<string, object> pair in map)
                {
                    KeyValuePair<string, object> item = pair;
                    items.Add(delegate
                    {
                        text.Append(Quote(item.Key)).Append(": ");
                        Append(text, item.Value, depth + 1);
                    });
                }
                Block(text, "{}", items, true, depth);
            }
            else if (list != null)
            {
                bool nested = false;
                List<Action> items = new List<Action>();
                foreach (object entry in list)
                {
                    object item = entry;
                    nested |= item is IDictionary || item is IList;
                    items.Add(delegate { Append(text, item, depth + 1); });
                }
                Block(text, "[]", items, nested, depth);
            }
            else
            {
                text.Append(value == null ? "null" : Scalar(value));
            }
        }

        // 只含简单值的数组写在一行，便于阅读放行规则。
        static void Block(StringBuilder text, string marks, List<Action> items, bool lines, int depth)
        {
            text.Append(marks[0]);
            for (int i = 0; i < items.Count; i++)
            {
                text.Append(i == 0 ? "" : lines ? "," : ", ");
                if (lines)
                {
                    text.Append('\n').Append(' ', (depth + 1) * Indent);
                }
                items[i]();
            }
            if (lines && items.Count > 0)
            {
                text.Append('\n').Append(' ', depth * Indent);
            }
            text.Append(marks[1]);
        }

        static string Scalar(object value)
        {
            if (value is bool)
            {
                return (bool)value ? "true" : "false";
            }
            if (value is double)
            {
                // 缺省格式只留 15 位有效数字。
                return ((double)value).ToString("R", CultureInfo.InvariantCulture);
            }
            return value is string ? Quote((string)value) : Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        static string Quote(string value)
        {
            StringBuilder text = new StringBuilder("\"");
            foreach (char c in value)
            {
                if (c == '"' || c == '\\')
                {
                    text.Append('\\').Append(c);
                }
                else if (c < ' ')
                {
                    text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                }
                else
                {
                    text.Append(c);
                }
            }
            return text.Append('"').ToString();
        }
    }
}
