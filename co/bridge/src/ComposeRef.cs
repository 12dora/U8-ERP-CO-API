using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 组合写入的步骤引用（{"$ref": "<as>.<path>"}）：解析期校验语法、禁止前向/未知引用、禁止出现在分类字段；
    // 运行期按前面步骤的响应体替换，要求路径存在且目标是标量（字符串、数字或布尔），否则 400 compose_ref。
    // 路径解析（含 [n] 与 [field=value] 选择器）和运行期取值在 ComposeRefPath.cs。
    internal static partial class ComposeRef
    {
        public const string Code = "compose_ref";
        public const string Key = "$ref";

        // 写入分类器、连带写入与只读例外在解析期读取的字段，以及只认字面 true 的放宽开关（与 API write_gate_fields 保持同一份集合）。
        static readonly string[] ForbiddenTop = new string[]
        {
            "type", "action", "flag", "kind", "source_type", "archive", "module", "side", "op",
            "with_arap_unverify", "with_arap_verify", "reverify", "unverify", "allow_over_dispatch"
        };

        static readonly string[] ForbiddenNested = new string[]
        {
            "receipt.type", "ids[].type"
        };

        static readonly string[] ForbiddenDirect = new string[]
        {
            "lines", "dispatch"
        };

        // 判断一个 JSON 值是否为引用对象（仅含 "$ref" 单键）。若含 "$ref" 又带其他键，解析期直接报 400。
        public static bool IsRefObject(object value, out string expr)
        {
            expr = null;
            Dictionary<string, object> map = value as Dictionary<string, object>;
            if (map == null || !map.ContainsKey(Key))
            {
                return false;
            }
            if (map.Count != 1)
            {
                throw RefError("引用对象只能包含 $ref 一个键");
            }
            string text = map[Key] as string;
            if (text == null || text.Length == 0)
            {
                throw RefError("$ref 必须是非空字符串");
            }
            expr = text;
            return true;
        }

        // 校验 step.body 中的全部 $ref：语法合法、只引用 earlierNames 中已有的前面步骤、不在分类字段中。返回是否含引用。
        public static bool InspectBody(Dictionary<string, object> body, HashSet<string> earlierNames)
        {
            bool found = false;
            if (body == null)
            {
                return false;
            }
            foreach (KeyValuePair<string, object> pair in body)
            {
                if (InspectField(pair.Key, pair.Value, earlierNames))
                {
                    found = true;
                }
            }
            return found;
        }

        static bool InspectField(string key, object value, HashSet<string> earlierNames)
        {
            if (ContainsIgnoreCase(ForbiddenTop, key))
            {
                RefuseNestedRef(value, key);
                return false;
            }
            CheckNestedForbidden(key, value);
            return WalkValidate(value, earlierNames);
        }

        static void CheckNestedForbidden(string key, object value)
        {
            if (ContainsIgnoreCase(ForbiddenDirect, key) && HasDirectRef(value))
            {
                throw RefError("分类字段 " + key + " 不能使用 $ref");
            }
            for (int i = 0; i < ForbiddenNested.Length; i++)
            {
                CheckNestedEntry(ForbiddenNested[i], key, value);
            }
        }

        static void CheckNestedEntry(string pattern, string key, object value)
        {
            int dot = pattern.IndexOf('.');
            if (dot <= 0 || dot >= pattern.Length - 1)
            {
                return;
            }
            string parent = pattern.Substring(0, dot);
            string child = pattern.Substring(dot + 1);
            bool isList = parent.EndsWith("[]", StringComparison.Ordinal);
            if (isList)
            {
                parent = parent.Substring(0, parent.Length - 2);
            }
            if (!string.Equals(parent, key, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            if (isList)
            {
                RefuseListChildRef(value, key, child);
                return;
            }
            RefuseMapChildRef(value as Dictionary<string, object>, key, child);
        }

        static bool ContainsIgnoreCase(string[] list, string key)
        {
            for (int i = 0; i < list.Length; i++)
            {
                if (string.Equals(list[i], key, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        static bool HasDirectRef(object value)
        {
            string expr;
            return IsRefObject(value, out expr);
        }

        static void RefuseMapChildRef(Dictionary<string, object> map, string parentKey, string childName)
        {
            if (map == null)
            {
                return;
            }
            foreach (KeyValuePair<string, object> pair in map)
            {
                if (string.Equals(pair.Key, childName, StringComparison.OrdinalIgnoreCase))
                {
                    RefuseNestedRef(pair.Value, parentKey + "." + pair.Key);
                }
            }
        }

        static void RefuseListChildRef(object value, string parentKey, string childName)
        {
            IList list = value as IList;
            if (list == null)
            {
                return;
            }
            for (int i = 0; i < list.Count; i++)
            {
                string prefix = parentKey + "." + i.ToString(CultureInfo.InvariantCulture);
                RefuseMapChildRef(list[i] as Dictionary<string, object>, prefix, childName);
            }
        }

        static void RefuseNestedRef(object value, string field)
        {
            if (ContainsAnyRef(value))
            {
                throw RefError("分类字段 " + field + " 不能使用 $ref");
            }
        }

        static bool ContainsAnyRef(object value)
        {
            string expr;
            if (IsRefObject(value, out expr))
            {
                return true;
            }
            Dictionary<string, object> map = value as Dictionary<string, object>;
            if (map != null)
            {
                foreach (object child in map.Values)
                {
                    if (ContainsAnyRef(child))
                    {
                        return true;
                    }
                }
                return false;
            }
            IList list = value as IList;
            for (int i = 0; list != null && i < list.Count; i++)
            {
                if (ContainsAnyRef(list[i]))
                {
                    return true;
                }
            }
            return false;
        }

        static bool WalkValidate(object value, HashSet<string> earlierNames)
        {
            string expr;
            if (IsRefObject(value, out expr))
            {
                ValidateExpr(expr, earlierNames);
                return true;
            }
            Dictionary<string, object> map = value as Dictionary<string, object>;
            if (map != null)
            {
                bool found = false;
                foreach (object child in map.Values)
                {
                    if (WalkValidate(child, earlierNames))
                    {
                        found = true;
                    }
                }
                return found;
            }
            IList list = value as IList;
            if (list == null)
            {
                return false;
            }
            bool any = false;
            for (int i = 0; i < list.Count; i++)
            {
                if (WalkValidate(list[i], earlierNames))
                {
                    any = true;
                }
            }
            return any;
        }

        // 入队前闸门判定用：把 $ref 对象替换为空串，避免数字解析误报 AmountBad（金额上限在运行期替换后复核）。
        public static Dictionary<string, object> StripForGate(Dictionary<string, object> body)
        {
            return (Dictionary<string, object>)StripValue(body);
        }

        static object StripValue(object value)
        {
            string expr;
            if (IsRefObject(value, out expr))
            {
                return "";
            }
            Dictionary<string, object> map = value as Dictionary<string, object>;
            if (map != null)
            {
                Dictionary<string, object> copy = new Dictionary<string, object>(map.Count);
                foreach (KeyValuePair<string, object> pair in map)
                {
                    copy[pair.Key] = StripValue(pair.Value);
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
                arr[i] = StripValue(list[i]);
            }
            return arr;
        }

        static BridgeException RefError(string message)
        {
            return new BridgeException(400, Code, message);
        }
    }
}
