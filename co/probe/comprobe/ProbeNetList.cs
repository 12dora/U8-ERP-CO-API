using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

namespace U8Co
{
    // net.methods：列出类型的公共方法（名字、是否静态、参数类型和名字、返回类型）和公共构造函数，供发现用，只读。
    // 可选 name 只列同名的方法。属性访问器等特殊名字的方法不列。
    internal static class ProbeNetList
    {
        const int MaxMethods = 400;

        public static void Methods(ProbeRun run, Dictionary<string, object> step, NetTarget target)
        {
            string name = StepIo.Opt(step, "name");
            BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
            if (target.Static)
            {
                flags |= BindingFlags.FlattenHierarchy;
            }
            List<MethodInfo> list = new List<MethodInfo>();
            foreach (MethodInfo m in target.Type.GetMethods(flags))
            {
                if (!m.IsSpecialName && (name == null || m.Name == name))
                {
                    list.Add(m);
                }
            }
            list.Sort(delegate(MethodInfo a, MethodInfo b) { return string.CompareOrdinal(a.Name, b.Name); });
            Line line = ProbeOut.Begin(run, step, true);
            line.Str("type", Display(target.Type));
            line.Num("count", list.Count);
            line.Raw("methods", MethodsJson(list));
            if (name == null)
            {
                line.Raw("ctors", CtorsJson(target.Type.GetConstructors()));
            }
            ProbeOut.Emit(line);
        }

        static string MethodsJson(List<MethodInfo> list)
        {
            StringBuilder buf = new StringBuilder();
            buf.Append('[');
            int shown = Math.Min(MaxMethods, list.Count);
            for (int i = 0; i < shown; i++)
            {
                MethodInfo m = list[i];
                buf.Append(i > 0 ? "," : "");
                buf.Append("{\"name\":").Append(Line.Quote(m.Name));
                buf.Append(",\"static\":").Append(m.IsStatic ? "true" : "false");
                buf.Append(",\"returns\":").Append(Line.Quote(Display(m.ReturnType)));
                buf.Append(",\"params\":").Append(Params(m)).Append('}');
            }
            buf.Append(']');
            return buf.ToString();
        }

        static string CtorsJson(ConstructorInfo[] ctors)
        {
            StringBuilder buf = new StringBuilder();
            buf.Append('[');
            for (int i = 0; i < ctors.Length && i < MaxMethods; i++)
            {
                buf.Append(i > 0 ? "," : "").Append(Params(ctors[i]));
            }
            buf.Append(']');
            return buf.ToString();
        }

        static string Params(MethodBase method)
        {
            StringBuilder buf = new StringBuilder();
            buf.Append('[');
            ParameterInfo[] ps = method.GetParameters();
            for (int i = 0; i < ps.Length; i++)
            {
                buf.Append(i > 0 ? "," : "").Append(Line.Quote(Param(ps[i])));
            }
            buf.Append(']');
            return buf.ToString();
        }

        static string Param(ParameterInfo p)
        {
            Type type = p.ParameterType;
            string prefix = "";
            if (type.IsByRef)
            {
                prefix = p.IsOut ? "out " : "ref ";
                type = type.GetElementType();
            }
            return prefix + Display(type) + " " + p.Name;
        }

        // 例：Int32 BalanceRule.FilingVoucher(Int32 iyear, Int32 iperiod, Int32 sortType)
        public static string Signature(MethodBase method)
        {
            StringBuilder buf = new StringBuilder();
            MethodInfo info = method as MethodInfo;
            if (info != null)
            {
                buf.Append(Display(info.ReturnType)).Append(' ');
            }
            buf.Append(method.DeclaringType == null ? "" : method.DeclaringType.Name);
            buf.Append(info != null ? "." + method.Name : "");
            buf.Append('(');
            ParameterInfo[] ps = method.GetParameters();
            for (int i = 0; i < ps.Length; i++)
            {
                buf.Append(i > 0 ? ", " : "").Append(Param(ps[i]));
            }
            buf.Append(')');
            return buf.ToString();
        }

        // System 命名空间的类型写短名，其余写全名；泛型写成 List<String> 的样子。
        public static string Display(Type type)
        {
            if (type.IsArray)
            {
                return Display(type.GetElementType()) + "[]";
            }
            string name = type.Namespace == "System" ? type.Name : (type.FullName ?? type.Name);
            if (!type.IsGenericType)
            {
                return name;
            }
            string bare = type.Namespace == "System" || type.Namespace == "System.Collections.Generic" ? type.Name : name;
            int tick = bare.IndexOf('`');
            if (tick >= 0)
            {
                bare = bare.Substring(0, tick);
            }
            Type[] args = type.GetGenericArguments();
            StringBuilder buf = new StringBuilder(bare);
            buf.Append('<');
            for (int i = 0; i < args.Length; i++)
            {
                buf.Append(i > 0 ? "," : "").Append(Display(args[i]));
            }
            buf.Append('>');
            return buf.ToString();
        }
    }
}
