using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Data.SqlClient;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;

namespace U8Co
{
    // U8 自己的 .NET 组件（如总账 <u8Home>\LZW\UFIDA.U8.GL.Rules）的依赖装在下面几个子目录里，U8 自己的 exe 靠 probing 找到。
    // net.context / net.load 之后，ProbeHost 的解析器先按短名在这里找（与桥 GlPostNet 同一顺序、同样的过滤：
    // 短名不能含路径字符或 ..，卫星资源、.XmlSerializers 和友空间移动审批程序集不找），找不到再走原来的目录。只读，不写这些目录。
    internal static class ProbeNetHost
    {
        static readonly string[] Dirs = new string[] { "LZW", "LServer", "Framework", "U8Framework", "Interop", "" };
        static readonly string[] LoadDirs = new string[] { "LZW", "LServer", "Framework", "U8Framework", "Interop" };
        static readonly string[] MobilePrefixes = new string[] { "YonYou.U8.MA.", "Yonyouup.U8.MA.", "UFIDA.U8.MA." };
        static volatile bool _hooked;

        public static void Hook()
        {
            _hooked = true;
        }

        // ProbeHost 的解析器调用（它自己防重入）。skip 为 true 时原来的目录也不再找。
        public static Assembly Resolve(string name, out bool skip)
        {
            skip = false;
            if (!_hooked)
            {
                return null;
            }
            if (!SafeName(name) || Optional(name) || IsMobile(name))
            {
                skip = true;
                return null;
            }
            return Find(Dirs, name);
        }

        // net.load：<u8Home>\<dir>\<name>.dll，dir 只能是 LoadDirs 之一。
        public static Assembly Load(string dir, string name)
        {
            if (Array.IndexOf(LoadDirs, dir) < 0)
            {
                throw new BridgeException(400, "bad_request", "dir 只能是 " + string.Join("、", LoadDirs));
            }
            if (!SafeName(name))
            {
                throw new BridgeException(400, "bad_request", "程序集名无效");
            }
            Hook();
            Assembly asm;
            try
            {
                asm = Find(new string[] { dir }, name);
            }
            catch (Exception ex)
            {
                throw ProbeNetCtx.Unavailable(dir + "\\" + name + ".dll 加载失败：" + FirstLine(ex.Message));
            }
            if (asm == null)
            {
                throw new BridgeException(404, "not_found", "u8Home\\" + dir + " 下没有 " + name + ".dll");
            }
            return asm;
        }

        public static string FileVersion(Assembly asm)
        {
            try
            {
                string text = FileVersionInfo.GetVersionInfo(asm.Location).FileVersion;
                return text ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        static Assembly Find(string[] dirs, string name)
        {
            string home = ProbeConf.Current.U8Home;
            for (int i = 0; i < dirs.Length; i++)
            {
                string dir = Path.Combine(home, dirs[i]);
                string path = Path.Combine(dir, name + ".dll");
                if (!string.Equals(Path.GetDirectoryName(path), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (File.Exists(path))
                {
                    return Assembly.LoadFrom(path);
                }
            }
            return null;
        }

        public static bool SafeName(string name)
        {
            if (name == null || name.Length == 0 || name.Length > 200 || name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name.IndexOf("..", StringComparison.Ordinal) < 0;
        }

        static bool Optional(string name)
        {
            return name.EndsWith(".XmlSerializers", StringComparison.OrdinalIgnoreCase);
        }

        static bool IsMobile(string name)
        {
            for (int i = 0; i < MobilePrefixes.Length; i++)
            {
                if (name.StartsWith(MobilePrefixes[i], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        public static string FirstLine(string text)
        {
            string value = text ?? "";
            int cut = value.IndexOfAny(new char[] { '\r', '\n' });
            return cut < 0 ? value : value.Substring(0, cut);
        }
    }

    // net.context：照桥 GlPostNet 建 U8 的登录上下文。U8 的 .NET DAL 从 HttpLoginContext.UserData（[ThreadStatic] 公共静态字段）
    // 取连接串 ConnString4Dn、操作员姓名 UserName、账套号 AccID 等。只在探针主线程上生效，重新 login 后要再跑一次。
    // 连接串只进这个对象：不输出、不进变量表。
    internal static class ProbeNetCtx
    {
        const string LoginAsm = "UFSoft.U8.Framework.LoginContext";
        const string UserType = "UFSoft.U8.Framework.LoginContext.UserData";
        const string PoolAsm = "UFIDA.U8.U8HttpPoolContext";
        const string PoolType = "UFIDA.U8.U8HttpPoolContext.HttpLoginContext";
        static readonly string[] Required = new string[] { "ConnString4Dn", "UserName", "AccID" };

        public static void Context(ProbeRun run, Dictionary<string, object> step)
        {
            if (run.Login == null || run.ConnText == null)
            {
                throw new BridgeException(400, "bad_request", "尚未登录");
            }
            Dictionary<string, string> extra = Extra(step);
            Type user = ProbeNet.TypeIn(ProbeNetHost.Load("Framework", LoginAsm), UserType);
            Type pool = ProbeNet.TypeIn(ProbeNetHost.Load("LServer", PoolAsm), PoolType);
            FieldInfo slot = pool.GetField("UserData", BindingFlags.Public | BindingFlags.Static);
            if (slot == null || !slot.FieldType.IsAssignableFrom(user))
            {
                throw Unavailable("HttpLoginContext.UserData 不是 UserData 类型的静态字段");
            }
            object data = Activator.CreateInstance(user);
            List<string> names = Fill(user, data, Defaults(run), extra);
            slot.SetValue(null, data);
            Line line = ProbeOut.Begin(run, step, true);
            // var：把这个 UserData 存成不透明句柄（可当 call / net.call 的参数，输出不展开）。
            ProbeOut.Keep(run, step, data, line);
            line.Raw("fields", Names(names));
            ProbeOut.Emit(line);
        }

        // 与 GlPostNet.NewUser 相同的字段：会计年度取登录日期的年份，cSubID 取 login 的子系统。
        static List<KeyValuePair<string, string>> Defaults(ProbeRun run)
        {
            List<KeyValuePair<string, string>> list = new List<KeyValuePair<string, string>>();
            string date = run.LoginDate ?? "";
            string conn = SqlText(run.ConnText);
            ProbeSecret.HideConn(conn);
            list.Add(Pair("ConnString4Dn", conn));
            list.Add(Pair("UserName", Values.Text(ComUtil.Get(run.Login, "cUserName")).Trim()));
            list.Add(Pair("AccID", ProbeConf.Current.Account));
            list.Add(Pair("iYear", date.Length >= 4 ? date.Substring(0, 4) : ""));
            list.Add(Pair("operDate", date));
            list.Add(Pair("UserId", run.LoginUser ?? ""));
            list.Add(Pair("cSubID", run.LoginSub ?? ""));
            return list;
        }

        static KeyValuePair<string, string> Pair(string key, string value)
        {
            return new KeyValuePair<string, string>(key, value);
        }

        static List<string> Fill(Type user, object data, List<KeyValuePair<string, string>> defaults, Dictionary<string, string> extra)
        {
            List<string> names = new List<string>();
            foreach (KeyValuePair<string, string> kv in defaults)
            {
                FieldInfo f = StringField(user, kv.Key);
                if (f == null)
                {
                    if (Array.IndexOf(Required, kv.Key) >= 0)
                    {
                        throw Unavailable("UserData 没有字符串字段 " + kv.Key);
                    }
                    continue;
                }
                f.SetValue(data, kv.Value);
                names.Add(kv.Key);
            }
            foreach (KeyValuePair<string, string> kv in extra)
            {
                FieldInfo f = StringField(user, kv.Key);
                if (f == null)
                {
                    throw new BridgeException(400, "bad_request", "UserData 没有字符串字段 " + kv.Key);
                }
                f.SetValue(data, kv.Value);
                if (!names.Contains(kv.Key))
                {
                    names.Add(kv.Key);
                }
            }
            return names;
        }

        static FieldInfo StringField(Type user, string name)
        {
            FieldInfo f = user.GetField(name, BindingFlags.Public | BindingFlags.Instance);
            return f != null && f.FieldType == typeof(string) ? f : null;
        }

        // fields：另设或改写的字符串字段（如 {"cSubID":"GL"}）。连接串、口令类字段不许经脚本设置。
        static Dictionary<string, string> Extra(Dictionary<string, object> step)
        {
            Dictionary<string, string> extra = new Dictionary<string, string>(StringComparer.Ordinal);
            object raw = StepIo.Raw(step, "fields");
            if (raw == null)
            {
                return extra;
            }
            Dictionary<string, object> map = raw as Dictionary<string, object>;
            if (map == null)
            {
                throw new BridgeException(400, "bad_request", "fields 必须是对象");
            }
            foreach (KeyValuePair<string, object> kv in map)
            {
                if (!ProbeRun.Ident(kv.Key) || Secretish(kv.Key))
                {
                    throw new BridgeException(400, "bad_request", "fields 不能设置字段 " + kv.Key);
                }
                string value = kv.Value as string;
                if (value == null)
                {
                    throw new BridgeException(400, "bad_request", "fields 的值必须是字符串");
                }
                extra[kv.Key] = value;
            }
            return extra;
        }

        public static bool Secretish(string name)
        {
            return ProbeGuard.Secretish(name);
        }

        static string Names(List<string> names)
        {
            StringBuilder buf = new StringBuilder();
            buf.Append('[');
            for (int i = 0; i < names.Count; i++)
            {
                if (i > 0)
                {
                    buf.Append(',');
                }
                buf.Append(Line.Quote(names[i]));
            }
            buf.Append(']');
            return buf.ToString();
        }

        // 照桥 GlPostSql.Text：登录对象的 UfDbName（OLE DB）去掉 Provider 和 SqlClient 不认的键，按 SqlConnectionStringBuilder
        // 规范化，再像 U8 的 InternalConnectionString 那样设 MinPoolSize = 1。串里有口令，出错也不回显。
        static string SqlText(string oledb)
        {
            DbConnectionStringBuilder source = new DbConnectionStringBuilder();
            try
            {
                source.ConnectionString = oledb ?? "";
            }
            catch (ArgumentException)
            {
                throw new BridgeException(500, "internal", "UfDbName 无法解析");
            }
            SqlConnectionStringBuilder sql = new SqlConnectionStringBuilder();
            foreach (string key in source.Keys)
            {
                if (!string.Equals(key, "provider", StringComparison.OrdinalIgnoreCase))
                {
                    Copy(sql, key, source[key]);
                }
            }
            sql.Pooling = true;
            sql.Enlist = true;
            if (sql.DataSource.Length == 0 || sql.InitialCatalog.Length == 0)
            {
                throw new BridgeException(500, "internal", "UfDbName 缺少服务器或数据库");
            }
            SqlConnectionStringBuilder u8 = new SqlConnectionStringBuilder(sql.ConnectionString);
            u8.MinPoolSize = 1;
            return u8.ConnectionString;
        }

        static void Copy(SqlConnectionStringBuilder sql, string key, object value)
        {
            try
            {
                sql[key] = value;
            }
            catch (ArgumentException)
            {
            }
            catch (KeyNotFoundException)
            {
            }
            catch (FormatException)
            {
            }
            catch (InvalidCastException)
            {
            }
        }

        public static BridgeException Unavailable(string what)
        {
            return new BridgeException(503, "net_unavailable", "U8 .NET 组件不可用：" + what);
        }
    }
}
