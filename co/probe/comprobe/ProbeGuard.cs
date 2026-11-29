using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace U8Co
{
    // 带密对象（不透明句柄）和调用目标的规则，全进程一份（ProbeCall、ProbeNet、ProbeDict、NetOut、ProbeOut 都用这里）：
    // 1) 带密句柄只能当参数传给 U8 组件（COM 对象或非框架程序集里的 .NET 类型），永远不能当 call / get / set / net.* / dict.*
    //    的目标；唯一例外是 net.methods（只列签名，不碰值）。所以 GetType、ToString、属性读取这条路整个不存在。
    // 2) 反射、读私有字段的序列化器（BinaryFormatter、DataContract、XmlSerializer）、互操作类型（System.Type、System.Reflection.*、
    //    Marshal、Activator、委托等）不能当目标，也不能 net.new：它们能把任何对象的私有字段读出来或序列化成字节。只序列化公共成员的
    //    JSON 序列化器（Newtonsoft.Json，U8 客户端保存凭证就用它）可以当目标：带密对象的公共成员本身就带密，参数这一关（规则 3）挡住。
    // 3) 带密句柄（含装在数组、列表、字典里的）不能传给框架程序集（mscorlib、System.*、Microsoft.*、Newtonsoft.*）的方法：
    //    框架方法会 ToString、序列化或反射它。
    // 4) 名字像连接串、口令的属性、字段（conn / pwd / password / ufdbname / secret / credential）及其 get_ / set_ 访问器
    //    在任何对象上都不许读写、不许调；普通方法名不管（CreateConnection 之类照常可调）。
    // 带密只看公共成员和点名类型（见 TypeHit），U8 的服务对象（BalanceRule、AccInformationDao 等）照常能当目标。
    internal static class ProbeGuard
    {
        // 点名的带密类型（不看成员也按带密处理）。
        static readonly string[] OpaqueTypes = new string[] { "UFSoft.U8.Framework.LoginContext.UserData" };
        const BindingFlags PublicData = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;
        const int MaxScan = 10000;
        const int MaxDepth = 4;
        // 名字按词判断（驼峰、下划线、数字处断开）：某个词以这些开头算像口令（cPwd、ConnString4Dn、DbConnection），
        // 只是词中间带这几个字母不算（cBankReconNo 的 Recon 里有 conn，不是连接串）。
        static readonly string[] SecretWords = new string[] { "conn", "pwd", "passw", "secret", "credential" };
        // 整个名字（小写）里出现就算的写法：全小写连写的连接串、口令名和 U8 登录对象的 UfDbName。
        static readonly string[] SecretWhole = new string[] { "ufdbname", "connstr", "connectionstring", "password", "passwd" };
        static readonly string[] BlockedSpaces = new string[]
        {
            "System.Reflection", "System.Runtime.Serialization", "System.Xml.Serialization",
            "System.Runtime.InteropServices", "System.Runtime.Remoting", "System.Linq.Expressions",
            "System.Runtime.CompilerServices", "System.CodeDom", "Microsoft.CSharp"
        };
        static readonly Dictionary<Type, bool> TypeHits = new Dictionary<Type, bool>();
        // 拿带密句柄当参数的调用返回的 .NET 对象也按带密处理（它可能装着传进去的东西）。
        static readonly ConditionalWeakTable<object, object> Marked = new ConditionalWeakTable<object, object>();

        // 用 token 不算：门户模拟要把用户令牌当参数传。
        public static bool Secretish(string name)
        {
            string lower = (name ?? "").ToLowerInvariant();
            for (int i = 0; i < SecretWhole.Length; i++)
            {
                if (lower.Contains(SecretWhole[i]))
                {
                    return true;
                }
            }
            foreach (string word in Words(name ?? ""))
            {
                for (int i = 0; i < SecretWords.Length; i++)
                {
                    if (word.StartsWith(SecretWords[i], StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        // 在第 i 个字符前断词：非字母；小写后接大写；大写缩写后接一个新词（DBConn 在 C 处断开）。
        static bool Cut(string name, int i)
        {
            char c = name[i];
            if (!char.IsLetter(c))
            {
                return true;
            }
            if (i == 0 || !char.IsUpper(c))
            {
                return false;
            }
            return char.IsLower(name[i - 1]) || Acronym(name, i);
        }

        static bool Acronym(string name, int i)
        {
            return char.IsUpper(name[i - 1]) && i + 1 < name.Length && char.IsLower(name[i + 1]);
        }

        // cBankReconNo → c、bank、recon、no；ConnString4Dn → conn、string、dn；u8_pwd → u、pwd；DBConn → db、conn。
        static List<string> Words(string name)
        {
            List<string> words = new List<string>();
            StringBuilder cur = new StringBuilder();
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (Cut(name, i) && cur.Length > 0)
                {
                    words.Add(cur.ToString().ToLowerInvariant());
                    cur.Length = 0;
                }
                if (char.IsLetter(c))
                {
                    cur.Append(c);
                }
            }
            if (cur.Length > 0)
            {
                words.Add(cur.ToString().ToLowerInvariant());
            }
            return words;
        }

        // 属性、字段名（get / set / net.get / net.set 的 prop）和字典键：名字像连接串、口令就拒绝。
        public static void Member(string name)
        {
            if (Secretish(name))
            {
                throw Refuse("不能读写连接串、口令类成员 " + name);
            }
        }

        // 方法名（call / net.call 的 method）：只拦这类属性的访问器（get_ConnString4Dn、set_Password），普通方法照常可调。
        public static void Method(string name)
        {
            string text = name ?? "";
            bool accessor = text.StartsWith("get_", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("set_", StringComparison.OrdinalIgnoreCase);
            if (accessor && Secretish(text.Substring(4)))
            {
                throw Refuse("不能调用连接串、口令类属性的访问器 " + name);
            }
        }

        // obj 为 null 表示静态成员或 net.new。
        public static void Target(object obj, Type type)
        {
            if (obj != null && IsOpaque(obj))
            {
                throw Refuse("带密句柄（" + Display(obj) + "）只能当参数传，不能当调用目标");
            }
            Type actual = obj != null && !Marshal.IsComObject(obj) ? obj.GetType() : type;
            if (Blocked(type) || Blocked(actual))
            {
                throw Refuse("不能调用反射、序列化或互操作类型 " + (actual ?? type).FullName);
            }
        }

        // 目标是框架类型时，参数（以及数组、列表、字典里的元素）不能有带密句柄。COM 目标不经这里。
        public static void Args(Type target, object[] args)
        {
            if (target == null || !Framework(target) || args == null)
            {
                return;
            }
            for (int i = 0; i < args.Length; i++)
            {
                if (HoldsOpaque(args[i]))
                {
                    throw Refuse("带密句柄不能传给框架方法 " + target.FullName);
                }
            }
        }

        public static bool AnyOpaque(object[] args)
        {
            for (int i = 0; args != null && i < args.Length; i++)
            {
                if (HoldsOpaque(args[i]))
                {
                    return true;
                }
            }
            return false;
        }

        public static void Mark(object result)
        {
            if (result == null || result is string || Marshal.IsComObject(result) || result is IConvertible)
            {
                return;
            }
            object seen;
            if (!Marked.TryGetValue(result, out seen))
            {
                Marked.Add(result, result);
            }
        }

        // 带密句柄当参数的调用：返回值和按引用写回的参数都可能装着它。
        public static void MarkAll(object ret, object[] args, int[] refs)
        {
            Mark(ret);
            for (int i = 0; refs != null && i < refs.Length; i++)
            {
                Mark(args[refs[i]]);
            }
        }

        public static bool IsOpaque(object value)
        {
            if (value == null || value is IConvertible || Marshal.IsComObject(value))
            {
                return false;
            }
            object seen;
            if (Marked.TryGetValue(value, out seen) || TypeHit(value.GetType()))
            {
                return true;
            }
            return !Framework(value.GetType()) && SecretValues(value, 0);
        }

        public static string Display(object value)
        {
            return value == null ? "null" : ProbeNetList.Display(value.GetType());
        }

        // 带密句柄本身，或装在数组、列表、字典（可以多层嵌套）里的带密句柄。最多看 MaxDepth 层、共 MaxScan 项；
        // 超出上限按带密处理（宁可拒绝把很大很深的容器交给框架方法，也不放过）。
        static bool HoldsOpaque(object value)
        {
            int budget = MaxScan;
            return Holds(value, 0, ref budget);
        }

        static bool Holds(object value, int depth, ref int budget)
        {
            // string 也是 IConvertible。
            if (value == null || value is IConvertible || Marshal.IsComObject(value))
            {
                return false;
            }
            if (--budget < 0 || IsOpaque(value))
            {
                return true;
            }
            IEnumerable seq = value as IEnumerable;
            if (seq == null)
            {
                return false;
            }
            if (depth >= MaxDepth)
            {
                return true;
            }
            IDictionary map = value as IDictionary;
            if (map != null)
            {
                return AnyIn(map.Keys, depth, ref budget) || AnyIn(map.Values, depth, ref budget);
            }
            return AnyIn(seq, depth, ref budget);
        }

        static bool AnyIn(IEnumerable seq, int depth, ref int budget)
        {
            foreach (object item in seq)
            {
                if (Holds(item, depth + 1, ref budget))
                {
                    return true;
                }
            }
            return false;
        }

        // 类型级：U8 的 UserData（或 OpaqueTypes 里点名的类型），或有名字像连接串、口令的公共字段、属性。
        // 只看公共成员：探针只能碰到公共成员（反射类型不能当目标），私有字段、普通方法名不算（BalanceRule 这类服务对象照常可调）。
        static bool TypeHit(Type type)
        {
            lock (TypeHits)
            {
                bool hit;
                if (!TypeHits.TryGetValue(type, out hit))
                {
                    hit = Array.IndexOf(OpaqueTypes, type.FullName) >= 0 || SecretMembers(type);
                    TypeHits[type] = hit;
                }
                return hit;
            }
        }

        static bool SecretMembers(Type type)
        {
            foreach (MemberInfo m in type.GetMembers(PublicData))
            {
                PropertyInfo p = m as PropertyInfo;
                FieldInfo f = m as FieldInfo;
                if (p == null && f == null)
                {
                    continue;
                }
                Type declared = p != null ? p.PropertyType : f.FieldType;
                if (Secretish(m.Name) || Array.IndexOf(OpaqueTypes, declared.FullName) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        // 实例级（只看非框架类型的公共字段和公共属性；值类型属性跳过）：值是 ProbeSecret 认得的口令、连接串，
        // 或本身带密的对象（点名类型、已标记、或再往下一层的公共成员带密）。
        static bool SecretValues(object value, int depth)
        {
            Type type = value.GetType();
            foreach (FieldInfo f in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (ValueSecret(Read(f, null, value), value, depth))
                {
                    return true;
                }
            }
            foreach (PropertyInfo p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                bool plain = !p.PropertyType.IsValueType && p.GetIndexParameters().Length == 0 && p.GetGetMethod() != null;
                if (plain && ValueSecret(Read(null, p, value), value, depth))
                {
                    return true;
                }
            }
            return false;
        }

        static object Read(FieldInfo f, PropertyInfo p, object owner)
        {
            try
            {
                return f != null ? f.GetValue(owner) : p.GetValue(owner, null);
            }
            catch (Exception)
            {
                return null;
            }
        }

        static bool ValueSecret(object field, object owner, int depth)
        {
            string text = field as string;
            if (text != null)
            {
                // 判带密只认整值或足够长的登记串，不按短口令做子串匹配（输出擦除仍按 IsSecret）。
                return ProbeSecret.IsSecretValue(text);
            }
            if (field == null || field == owner || field is IConvertible || Marshal.IsComObject(field))
            {
                return false;
            }
            object mark;
            if (Marked.TryGetValue(field, out mark) || TypeHit(field.GetType()))
            {
                return true;
            }
            return depth < 1 && !Framework(field.GetType()) && SecretValues(field, depth + 1);
        }

        static bool Blocked(Type type)
        {
            if (type == null)
            {
                return false;
            }
            return BlockedKind(type) || BlockedSpace(type.Namespace ?? "");
        }

        static bool BlockedKind(Type type)
        {
            if (typeof(MemberInfo).IsAssignableFrom(type) || typeof(Assembly).IsAssignableFrom(type))
            {
                return true;
            }
            if (typeof(ParameterInfo).IsAssignableFrom(type) || typeof(Delegate).IsAssignableFrom(type))
            {
                return true;
            }
            return type == typeof(Activator) || type == typeof(AppDomain) || type == typeof(Marshal);
        }

        static bool BlockedSpace(string ns)
        {
            for (int i = 0; i < BlockedSpaces.Length; i++)
            {
                if (ns == BlockedSpaces[i] || ns.StartsWith(BlockedSpaces[i] + ".", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        static bool Framework(Type type)
        {
            string name = type.Assembly.GetName().Name;
            return name == "mscorlib" || name == "System" || name.StartsWith("System.", StringComparison.Ordinal)
                || name.StartsWith("Microsoft.", StringComparison.Ordinal) || name.StartsWith("Newtonsoft.", StringComparison.Ordinal);
        }

        static BridgeException Refuse(string message)
        {
            return new BridgeException(403, "secret_refused", message);
        }
    }
}
