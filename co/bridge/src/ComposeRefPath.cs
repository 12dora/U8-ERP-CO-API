using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 组合写入 $ref 的路径解析与运行期取值：点分键、数组下标 [n]、数组元素选择器 [field=value]（DESIGN §9）。
    internal static partial class ComposeRef
    {
        sealed class RefSelector
        {
            public string Field;
            public string Value;
        }

        // 解析并校验 "<as>.<path>" 语法，返回段列表（string 键、int 下标或 RefSelector 选择器）。
        internal static List<object> ParseExpr(string expr, out string stepName)
        {
            if (string.IsNullOrEmpty(expr))
            {
                throw RefError("$ref 不能为空");
            }
            int dot = expr.IndexOf('.');
            if (dot <= 0 || dot >= expr.Length - 1)
            {
                throw RefError("$ref 格式无效（应为 <as>.<path>）：" + expr);
            }
            stepName = expr.Substring(0, dot);
            if (!ValidAsName(stepName))
            {
                throw RefError("$ref 中的步骤名无效：" + stepName);
            }
            return ParseSegments(expr.Substring(dot + 1), expr);
        }

        static void ValidateExpr(string expr, HashSet<string> earlierNames)
        {
            string stepName;
            ParseExpr(expr, out stepName);
            if (earlierNames == null || !earlierNames.Contains(stepName))
            {
                throw RefError("引用了未定义或后续步骤：" + stepName);
            }
        }

        // 解析点分、[n] 下标与 [field=value] 选择器路径：例如 id、lines[0].line_id、lines[source_line_id=101].line_id。
        static List<object> ParseSegments(string path, string full)
        {
            List<object> segs = new List<object>();
            int i = 0;
            while (i < path.Length)
            {
                if (path[i] == '[')
                {
                    segs.Add(ReadBracket(path, ref i, full));
                    CheckAfterBracket(path, i, full);
                }
                else
                {
                    segs.Add(ReadKey(path, ref i, full));
                }
                SkipDot(path, ref i, full);
            }
            if (segs.Count == 0)
            {
                throw RefError("$ref 缺少字段路径：" + full);
            }
            return segs;
        }

        static void CheckAfterBracket(string path, int i, string full)
        {
            if (i < path.Length && path[i] != '.' && path[i] != '[')
            {
                throw RefError("$ref 路径缺少分隔符：" + full);
            }
        }

        static void SkipDot(string path, ref int i, string full)
        {
            if (i >= path.Length || path[i] != '.')
            {
                return;
            }
            i++;
            if (i >= path.Length)
            {
                throw RefError("$ref 路径不能以点结尾：" + full);
            }
        }

        static string ReadKey(string path, ref int i, string full)
        {
            int start = i;
            while (i < path.Length && path[i] != '.' && path[i] != '[')
            {
                if (path[i] == ']' || char.IsWhiteSpace(path[i]))
                {
                    throw RefError("$ref 路径含非法字符：" + full);
                }
                i++;
            }
            if (i == start)
            {
                throw RefError("$ref 路径含空段：" + full);
            }
            return path.Substring(start, i - start);
        }

        static object ReadBracket(string path, ref int i, string full)
        {
            int pos = i + 1;
            while (pos < path.Length && path[pos] != ']' && path[pos] != '=')
            {
                pos++;
            }
            if (pos >= path.Length)
            {
                throw RefError("$ref 中括号未闭合：" + full);
            }
            if (path[pos] == ']')
            {
                return ReadIndex(path, ref i, pos, full);
            }
            return ReadSelector(path, ref i, pos, full);
        }

        static int ReadIndex(string path, ref int i, int close, string full)
        {
            if (close <= i + 1)
            {
                throw RefError("$ref 数组下标无效：" + full);
            }
            string num = path.Substring(i + 1, close - i - 1);
            int idx;
            if (!int.TryParse(num, NumberStyles.None, CultureInfo.InvariantCulture, out idx) || idx < 0)
            {
                throw RefError("$ref 数组下标必须是非负整数：" + full);
            }
            i = close + 1;
            return idx;
        }

        static RefSelector ReadSelector(string path, ref int i, int eq, string full)
        {
            string field = ReadSelectorField(path, i + 1, eq, full);
            int pos = eq + 1;
            string val = ReadSelectorValue(path, ref pos, full);
            i = pos;
            RefSelector sel = new RefSelector();
            sel.Field = field;
            sel.Value = val;
            return sel;
        }

        static string ReadSelectorField(string path, int start, int eq, string full)
        {
            if (eq <= start)
            {
                throw RefError("$ref 选择器缺少字段名：" + full);
            }
            for (int k = start; k < eq; k++)
            {
                char c = path[k];
                if (char.IsWhiteSpace(c) || c == '.' || c == '[' || c == ']' || c == '"')
                {
                    throw RefError("$ref 选择器字段名无效：" + full);
                }
            }
            return path.Substring(start, eq - start);
        }

        static string ReadSelectorValue(string path, ref int pos, string full)
        {
            if (pos >= path.Length)
            {
                throw RefError("$ref 选择器缺少比较值：" + full);
            }
            if (path[pos] == '"')
            {
                return ReadQuotedValue(path, ref pos, full);
            }
            return ReadDigitsValue(path, ref pos, full);
        }

        static string ReadQuotedValue(string path, ref int pos, string full)
        {
            pos++;
            StringBuilder sb = new StringBuilder();
            while (pos < path.Length)
            {
                char c = path[pos];
                if (c == '\\')
                {
                    sb.Append(ReadEscape(path, ref pos, full));
                    continue;
                }
                if (c == '"')
                {
                    pos++;
                    if (pos >= path.Length || path[pos] != ']')
                    {
                        throw RefError("$ref 选择器引号后必须紧跟 ]：" + full);
                    }
                    pos++;
                    return sb.ToString();
                }
                sb.Append(c);
                pos++;
            }
            throw RefError("$ref 选择器引号未闭合：" + full);
        }

        static char ReadEscape(string path, ref int pos, string full)
        {
            pos++;
            if (pos >= path.Length || (path[pos] != '"' && path[pos] != '\\'))
            {
                throw RefError("$ref 选择器转义无效：" + full);
            }
            char c = path[pos];
            pos++;
            return c;
        }

        static string ReadDigitsValue(string path, ref int pos, string full)
        {
            int close = path.IndexOf(']', pos);
            if (close <= pos)
            {
                throw RefError("$ref 选择器比较值无效：" + full);
            }
            string digits = path.Substring(pos, close - pos);
            for (int k = 0; k < digits.Length; k++)
            {
                if (digits[k] < '0' || digits[k] > '9')
                {
                    throw RefError("$ref 选择器未加引号的值必须是纯数字：" + full);
                }
            }
            pos = close + 1;
            return digits;
        }

        // 深拷贝并替换 step.body 中所有 $ref 为前面步骤响应体的标量值。
        public static Dictionary<string, object> ResolveBody(
            Dictionary<string, object> body, Dictionary<string, Dictionary<string, object>> results)
        {
            return (Dictionary<string, object>)ResolveValue(body, results);
        }

        static object ResolveValue(object value, Dictionary<string, Dictionary<string, object>> results)
        {
            string expr;
            if (IsRefObject(value, out expr))
            {
                return Lookup(expr, results);
            }
            Dictionary<string, object> map = value as Dictionary<string, object>;
            if (map != null)
            {
                Dictionary<string, object> copy = new Dictionary<string, object>(map.Count);
                foreach (KeyValuePair<string, object> pair in map)
                {
                    copy[pair.Key] = ResolveValue(pair.Value, results);
                }
                return copy;
            }
            IList list = value as IList;
            if (list == null)
            {
                return value;
            }
            object[] arr = new object[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                arr[i] = ResolveValue(list[i], results);
            }
            return arr;
        }

        internal static object Lookup(string expr, Dictionary<string, Dictionary<string, object>> results)
        {
            string stepName;
            List<object> segs = ParseExpr(expr, out stepName);
            Dictionary<string, object> root;
            if (results == null || !results.TryGetValue(stepName, out root) || root == null)
            {
                throw RefError("找不到被引用步骤的响应：" + stepName);
            }
            object cur = root;
            for (int i = 0; i < segs.Count; i++)
            {
                cur = StepInto(cur, segs[i], expr);
            }
            if (!IsScalar(cur))
            {
                throw RefError("$ref 目标必须是标量值（不能是 null、对象或数组）：" + expr);
            }
            return cur;
        }

        static object StepInto(object cur, object seg, string expr)
        {
            if (seg is int)
            {
                IList list = cur as IList;
                int idx = (int)seg;
                if (list == null || idx < 0 || idx >= list.Count)
                {
                    throw RefError("$ref 数组下标不存在或越界：" + expr);
                }
                return list[idx];
            }
            RefSelector sel = seg as RefSelector;
            if (sel != null)
            {
                return SelectElement(cur, sel, expr);
            }
            IDictionary<string, object> map = cur as IDictionary<string, object>;
            object next;
            if (map == null || !map.TryGetValue((string)seg, out next))
            {
                throw RefError("$ref 引用的字段不存在：" + expr);
            }
            return next;
        }

        static object SelectElement(object cur, RefSelector sel, string expr)
        {
            IList list = cur as IList;
            if (list == null)
            {
                throw RefError("$ref 选择器目标不是数组：" + expr);
            }
            for (int k = 0; k < list.Count; k++)
            {
                IDictionary<string, object> row = list[k] as IDictionary<string, object>;
                object raw;
                if (row != null && row.TryGetValue(sel.Field, out raw) && IsScalar(raw)
                    && string.Equals(ScalarText(raw), sel.Value, StringComparison.Ordinal))
                {
                    return row;
                }
            }
            throw RefError("$ref 选择器未找到匹配项：" + expr);
        }

        static string ScalarText(object value)
        {
            if (value is string)
            {
                return (string)value;
            }
            if (value is bool)
            {
                return (bool)value ? "true" : "false";
            }
            IFormattable fmt = value as IFormattable;
            if (fmt != null)
            {
                return fmt.ToString(null, CultureInfo.InvariantCulture);
            }
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        internal static bool IsScalar(object value)
        {
            if (value == null)
            {
                return false;
            }
            return value is string || value is bool || value is int || value is long
                || value is decimal || value is double;
        }

        // as 名称规则：[a-z][a-z0-9_]{0,31}。
        public static bool ValidAsName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 32)
            {
                return false;
            }
            if (name[0] < 'a' || name[0] > 'z')
            {
                return false;
            }
            for (int i = 1; i < name.Length; i++)
            {
                if (!AsTail(name[i]))
                {
                    return false;
                }
            }
            return true;
        }

        static bool AsTail(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_';
        }
    }
}
