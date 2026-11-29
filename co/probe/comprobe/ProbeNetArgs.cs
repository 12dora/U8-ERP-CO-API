using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;

namespace U8Co
{
    // {"null":"Type.Name"}：按类型名挑重载，实参传 null。类型名可写全名或短名。
    internal sealed class TypedNull
    {
        public readonly string Name;

        public TypedNull(string name)
        {
            Name = name;
        }

        public bool Fits(Type type)
        {
            if (type.IsValueType && Nullable.GetUnderlyingType(type) == null)
            {
                return false;
            }
            return type.FullName == Name || type.Name == Name;
        }
    }

    internal sealed class Picked
    {
        public MethodBase Method;
        public object[] Args;
    }

    // net.* 步骤的实参：在 call 的编码（字面量、$var、short/int/bool/date）之外，另有 strings（List<string>）、
    // string[]、dict（Dictionary<string, object>）和类型化 null。重载按参数个数和可转换的类型挑。
    internal static class ProbeNetArgs
    {
        // connOk：只有 net.call 认 $__connstr（换成登录连接串，不记名字、不回写）。
        public static object[] Read(ProbeRun run, ArrayList list, bool connOk, out string[] names)
        {
            int count = list == null ? 0 : list.Count;
            object[] args = new object[count];
            names = new string[count];
            for (int i = 0; i < count; i++)
            {
                string text = list[i] as string;
                if (connOk && text == ProbeCall.ConnRef)
                {
                    args[i] = ProbeCall.ConnText(run);
                    continue;
                }
                if (text != null && text.Length > 1 && text[0] == '$')
                {
                    names[i] = ProbeRun.RefName(text);
                }
                args[i] = Arg(run, list[i]);
            }
            return args;
        }

        public static object Arg(ProbeRun run, object node)
        {
            Dictionary<string, object> map = node as Dictionary<string, object>;
            if (map == null || map.Count != 1)
            {
                return ProbeCall.Arg(run, node);
            }
            if (map.ContainsKey("strings"))
            {
                return new List<string>(Strings(map["strings"], "strings"));
            }
            if (map.ContainsKey("string[]"))
            {
                return Strings(map["string[]"], "string[]");
            }
            if (map.ContainsKey("dict"))
            {
                return Dict(map["dict"]);
            }
            if (map.ContainsKey("null"))
            {
                return Null(map["null"]);
            }
            return ProbeCall.Arg(run, node);
        }

        static string[] Strings(object node, string key)
        {
            ArrayList list = StepIo.AsList(node);
            if (list == null)
            {
                throw Bad(key + " 必须是字符串数组");
            }
            string[] items = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                items[i] = list[i] as string;
                if (items[i] == null)
                {
                    throw Bad(key + " 必须是字符串数组");
                }
            }
            return items;
        }

        static Dictionary<string, object> Dict(object node)
        {
            Dictionary<string, object> map = node as Dictionary<string, object>;
            if (map == null)
            {
                throw Bad("dict 必须是对象");
            }
            Dictionary<string, object> dict = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, object> kv in map)
            {
                object value = kv.Value;
                bool number = value is int || value is long || value is decimal || value is double || value is float;
                if (!(value is string || value is bool || number))
                {
                    throw Bad("dict 的值只能是字符串、数字或布尔值");
                }
                dict[kv.Key] = value;
            }
            return dict;
        }

        static TypedNull Null(object node)
        {
            string name = node as string;
            if (name == null || name.Length == 0 || name.Length > 200)
            {
                throw Bad("null 需要类型名");
            }
            return new TypedNull(name);
        }

        public static int[] Refs(ArrayList list, int length)
        {
            if (list == null || list.Count == 0)
            {
                return null;
            }
            int[] refs = new int[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                refs[i] = Nums.AsInt(list[i]);
                if (refs[i] < 0 || refs[i] >= length)
                {
                    throw Bad("引用参数序号无效");
                }
            }
            return refs;
        }

        // 只看参数个数相同、且 byref 给出的序号都是 ref / out 形参的重载；每个实参都能交给形参才算候选，
        // 类型完全相同的越多越优先，同分取先出现的。
        public static Picked Pick(MethodBase[] candidates, object[] args, int[] refs, string what)
        {
            Picked best = null;
            int bestScore = -1;
            bool sameCount = false;
            for (int i = 0; i < candidates.Length; i++)
            {
                ParameterInfo[] ps = candidates[i].GetParameters();
                if (ps.Length != args.Length)
                {
                    continue;
                }
                sameCount = true;
                if (!RefsFit(ps, refs))
                {
                    continue;
                }
                object[] converted;
                int score = Score(ps, args, out converted);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = new Picked();
                    best.Method = candidates[i];
                    best.Args = converted;
                }
            }
            if (!sameCount)
            {
                throw Bad("参数个数不符：" + what + " 没有 " + args.Length.ToString(CultureInfo.InvariantCulture) + " 个参数的重载");
            }
            if (best == null)
            {
                throw Bad(refs == null ? "参数类型不符：" + what : "参数类型不符，或 byref 指的参数不是 ref / out：" + what);
            }
            return best;
        }

        static bool RefsFit(ParameterInfo[] ps, int[] refs)
        {
            if (refs == null)
            {
                return true;
            }
            for (int i = 0; i < refs.Length; i++)
            {
                if (!ps[refs[i]].ParameterType.IsByRef)
                {
                    return false;
                }
            }
            return true;
        }

        static int Score(ParameterInfo[] ps, object[] args, out object[] converted)
        {
            converted = new object[args.Length];
            int score = 0;
            for (int i = 0; i < args.Length; i++)
            {
                Type type = ps[i].ParameterType;
                if (type.IsByRef)
                {
                    type = type.GetElementType();
                }
                int one = Fit(args[i], type, out converted[i]);
                if (one < 0)
                {
                    return -1;
                }
                score += one;
            }
            return score;
        }

        // 2：类型就是形参类型；1：null 或可直接赋值；0：经转换；-1：不行。
        static int Fit(object value, Type type, out object converted)
        {
            converted = value;
            TypedNull typed = value as TypedNull;
            if (typed != null)
            {
                converted = null;
                return typed.Fits(type) ? 2 : -1;
            }
            if (value == null)
            {
                return !type.IsValueType || Nullable.GetUnderlyingType(type) != null ? 1 : -1;
            }
            if (value.GetType() == type)
            {
                return 2;
            }
            if (type.IsInstanceOfType(value))
            {
                return 1;
            }
            return TryConvert(value, type, out converted) ? 0 : -1;
        }

        public static bool TryFit(object value, Type type, out object converted)
        {
            return Fit(value, type, out converted) >= 0;
        }

        static bool TryConvert(object value, Type type, out object converted)
        {
            converted = null;
            Type target = Nullable.GetUnderlyingType(type) ?? type;
            if (target.IsEnum)
            {
                return TryEnum(value, target, out converted);
            }
            if (IsNumber(target))
            {
                return TryNumber(value, target, out converted);
            }
            IList list = value as IList;
            if (list != null)
            {
                return TryList(list, target, out converted);
            }
            IDictionary dict = value as IDictionary;
            if (dict != null)
            {
                return TryDict(dict, target, out converted);
            }
            return false;
        }

        static bool IsNumber(Type type)
        {
            return (type.IsPrimitive && type != typeof(bool) && type != typeof(char)
                && type != typeof(IntPtr) && type != typeof(UIntPtr)) || type == typeof(decimal);
        }

        static bool IsIntegral(Type type)
        {
            return IsNumber(type) && type != typeof(float) && type != typeof(double) && type != typeof(decimal);
        }

        // 只在数字之间转换（字符串、布尔不转成数字），整数形参不收带小数的值，越界算不行。
        static bool TryNumber(object value, Type target, out object converted)
        {
            converted = null;
            if (value is bool || value is string || !(value is IConvertible) || !IsNumber(value.GetType()))
            {
                return false;
            }
            try
            {
                decimal exact = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                if (IsIntegral(target) && exact != decimal.Truncate(exact))
                {
                    return false;
                }
                converted = Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        static bool TryEnum(object value, Type target, out object converted)
        {
            converted = null;
            try
            {
                string text = value as string;
                if (text != null)
                {
                    converted = Enum.Parse(target, text, true);
                    return true;
                }
                object raw;
                if (!TryNumber(value, Enum.GetUnderlyingType(target), out raw))
                {
                    return false;
                }
                converted = Enum.ToObject(target, raw);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // List<string> 与 string[] 互转，也可转成别的元素类型的数组或 List<T>（逐项按上面的规则转换）。
        static bool TryList(IList list, Type target, out object converted)
        {
            converted = null;
            Type elem = ListElement(target);
            if (elem == null)
            {
                return false;
            }
            Array items = Array.CreateInstance(elem, list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                object one;
                if (Fit(list[i], elem, out one) < 0)
                {
                    return false;
                }
                items.SetValue(one, i);
            }
            if (target.IsArray)
            {
                converted = items;
                return true;
            }
            converted = Activator.CreateInstance(target, new object[] { items });
            return true;
        }

        static Type ListElement(Type target)
        {
            if (target.IsArray && target.GetArrayRank() == 1)
            {
                return target.GetElementType();
            }
            if (target.IsGenericType && target.GetGenericTypeDefinition() == typeof(List<>))
            {
                return target.GetGenericArguments()[0];
            }
            return null;
        }

        // Dictionary<string, object> 转成 Dictionary<string, V>（逐值转换）。
        static bool TryDict(IDictionary dict, Type target, out object converted)
        {
            converted = null;
            if (!target.IsGenericType || target.GetGenericTypeDefinition() != typeof(Dictionary<,>))
            {
                return false;
            }
            Type[] kv = target.GetGenericArguments();
            if (kv[0] != typeof(string))
            {
                return false;
            }
            IDictionary made = (IDictionary)Activator.CreateInstance(target);
            foreach (DictionaryEntry entry in dict)
            {
                object one;
                if (!(entry.Key is string) || Fit(entry.Value, kv[1], out one) < 0)
                {
                    return false;
                }
                made[entry.Key] = one;
            }
            converted = made;
            return true;
        }

        static BridgeException Bad(string message)
        {
            return new BridgeException(400, "bad_request", message);
        }
    }
}
