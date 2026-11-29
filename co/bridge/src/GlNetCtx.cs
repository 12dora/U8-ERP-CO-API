using System;
using System.Globalization;
using System.Reflection;

namespace U8Co
{
    // U8 总账 .NET 组件要的登录信息。U8 的 DAL 从 HttpLoginContext.UserData 取连接串（ConnString4Dn）、操作员姓名
    // （UserName）、账套号（AccID），部分方法还要 iYear、operDate、UserId、cSubID。连接串只进 UserData，不记日志。
    internal sealed class GlNetLogin
    {
        public string Conn = "";
        public string UserName = "";
        public string Acc = "";
        public int Year;
        public string Date = "";
        public string UserId = "";
        public string Sub = "GL";

        // 照登录对象：操作员姓名、账套号、操作员编码、登录日期；conn 是 GlPostSql.Text 转好的 SqlClient 连接串。
        public static GlNetLogin Of(WorkContext ctx, string conn, int year)
        {
            GlNetLogin login = new GlNetLogin();
            login.Conn = conn ?? "";
            login.UserName = GlState.Operator(ctx);
            login.Acc = ctx.Item.Acc ?? "";
            login.Year = year;
            login.Date = GlState.LoginDate(ctx);
            login.UserId = ctx.Item.Operator ?? "";
            return login;
        }
    }

    internal delegate void GlNetWork();

    // LServer 的 UFIDA.U8.U8HttpPoolContext（HttpLoginContext.UserData，[ThreadStatic] 公共静态字段）和 Framework 的
    // UFSoft.U8.Framework.LoginContext（UserData）。首次用到时核对类型和字段，缺了 503；成功的结果缓存，失败下次重试。
    internal sealed class GlNetCtx
    {
        static readonly string[] UserFields = new string[] { "ConnString4Dn", "UserName", "AccID" };
        static readonly object Gate = new object();
        static GlNetCtx _loaded;

        Type _user;
        FieldInfo _slot;

        // 必须在 GlNet.Enter 之后调用。
        public static GlNetCtx Load(GlNet net)
        {
            lock (Gate)
            {
                if (_loaded == null)
                {
                    _loaded = Build(net);
                }
                return _loaded;
            }
        }

        static GlNetCtx Build(GlNet net)
        {
            GlNetCtx ctx = new GlNetCtx();
            ctx._user = net.TypeIn("Framework", "UFSoft.U8.Framework.LoginContext", "UFSoft.U8.Framework.LoginContext.UserData");
            Type pool = net.TypeIn("LServer", "UFIDA.U8.U8HttpPoolContext", "UFIDA.U8.U8HttpPoolContext.HttpLoginContext");
            ctx._slot = pool.GetField("UserData", BindingFlags.Public | BindingFlags.Static);
            if (ctx._slot == null || !ctx._slot.FieldType.IsAssignableFrom(ctx._user))
            {
                throw net.Unavailable("HttpLoginContext.UserData 不是 UserData 类型的静态字段");
            }
            foreach (string field in UserFields)
            {
                FieldInfo f = ctx._user.GetField(field, BindingFlags.Public | BindingFlags.Instance);
                if (f == null || f.FieldType != typeof(string))
                {
                    throw net.Unavailable("UserData 没有字符串字段 " + field);
                }
            }
            return ctx;
        }

        public object NewUser(GlNetLogin login)
        {
            object user = Activator.CreateInstance(_user);
            Set(user, "ConnString4Dn", login.Conn);
            Set(user, "UserName", login.UserName);
            Set(user, "AccID", login.Acc);
            Set(user, "iYear", login.Year.ToString(CultureInfo.InvariantCulture));
            Set(user, "operDate", login.Date);
            Set(user, "UserId", login.UserId);
            Set(user, "cSubID", login.Sub);
            // 工作站名：U8 按它读写按工作站保存的选项（GL_AccInformation_Client.cStation），同在这台机器上运行的 U8 客户端。
            Set(user, "OrginalHostname", Station());
            return user;
        }

        // 本机名，只留字母、数字、下划线和连字符（U8 把它拼进 SQL）。
        internal static string Station()
        {
            string name = "";
            try
            {
                name = Environment.MachineName ?? "";
            }
            catch (InvalidOperationException)
            {
            }
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            foreach (char c in name)
            {
                if (c < 128 && (char.IsLetterOrDigit(c) || c == '_' || c == '-'))
                {
                    sb.Append(c);
                }
            }
            return sb.Length > 0 ? sb.ToString() : "u8co-bridge";
        }

        void Set(object user, string name, string value)
        {
            FieldInfo f = _user.GetField(name, BindingFlags.Public | BindingFlags.Instance);
            if (f != null && f.FieldType == typeof(string))
            {
                f.SetValue(user, value ?? "");
            }
        }

        // [ThreadStatic]：只在当前（写工人）线程上生效。返回原来的值，调用方必须在 finally 里 Restore。
        public object Bind(object user)
        {
            object previous = _slot.GetValue(null);
            _slot.SetValue(null, user);
            return previous;
        }

        public void Restore(object previous)
        {
            try
            {
                _slot.SetValue(null, previous);
            }
            catch (Exception)
            {
            }
        }

        // 在当前线程上带着 login 的上下文执行 work：Enter、绑定 UserData，结束后还原并 Leave。
        public static void Run(GlNet net, GlNetLogin login, GlNetWork work)
        {
            GlNet.Enter();
            try
            {
                GlNetCtx ctx = Load(net);
                object previous = ctx.Bind(ctx.NewUser(login));
                try
                {
                    work();
                }
                finally
                {
                    ctx.Restore(previous);
                }
            }
            finally
            {
                GlNet.Leave();
            }
        }
    }
}
