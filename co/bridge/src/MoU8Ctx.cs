using System;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Transactions;

namespace U8Co
{
    // 生产制造 .NET 组件（UFSoft.U8.U8M.BFDispatcher 的 MOMExecutor 等）的线程上下文，生产订单生单（MoGenU8）与
    // 修改（MoOrderU8）共用。程序集晚绑定（构建不引用），只在 U8Resolve.Enter 期间按短名加载。
    //
    // 线程上下文照 U8 API 框架（UFSoft.U8.U8M.API 的 UAPAPIBase：构造时 TargetProviderFactory.SetCustomBFProvider(
    // new U8MEntranceHelper())，__InitContext 里 ThreadDBConnInfo.SetSingleDBConnectionType(true)、
    // ThreadContext.SetLoginInfo(U8Login.userToken)）。MomCallContextCache 那一步只是取 U8Login，桥直接用本次登录。
    // 这几样都是 [ThreadStatic]，写线程会被不同请求、不同操作员、不同账套复用：Open 先记下原值，Dispose 逐项恢复
    // （自定义 BF 提供者、ServerToken、U8LoginInfo、DBConnectionType，每项各自 try，一项失败不跳过其余）。
    // 单连接模式下 U8M 的 DAC 都用 ConnectionCourier 按线程缓存的连接（GetCurrentConnection 不核对 token），
    // U8 API 框架每次调用后由 NoTransactionImple.Dispose 关掉它；这里同样在 Enter（换 token 之前）和 Dispose（恢复之前）
    // 调 ConnectionCourier.Instance.CloseCurrentConnection()，Dispose 另调 RemoveCustomTransaction()，
    // 免得同一线程上随后的调用（其他账套的 U8 API、下一次调用）用到这次账套的连接。
    internal sealed class MoU8Ctx : IDisposable
    {
        internal const string Dispatcher = "UFSoft.U8.U8M.BFDispatcher";
        internal const string ContextSrv = "UFSoft.U8.Framework.ContextSrv";
        internal const string DbConn = "UFSoft.U8.Framework.DBConnection";
        static readonly object Gate = new object();
        static Net _net;

        readonly Net _n;
        object _container;
        object _oldToken;
        object _oldInfo;
        object _oldDb;
        object _oldProvider;
        bool _set;

        MoU8Ctx(Net n)
        {
            _n = n;
        }

        // BF 代理方法的最后一个参数（IContextContainer）。
        public object Container
        {
            get { return _container; }
        }

        // 必须在 U8Resolve.Enter 之后调用。加载失败（缺 dll、签名不符）抛 503 com_unavailable，这时还没碰 U8。
        public static MoU8Ctx Open(string token)
        {
            Net n;
            try
            {
                n = Load();
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw MoApi.Failed(ex);
            }
            MoU8Ctx u8 = new MoU8Ctx(n);
            try
            {
                u8.Enter(token);
            }
            catch (Exception ex)
            {
                u8.Dispose();
                Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                throw MoApi.Failed(inner);
            }
            return u8;
        }

        void Enter(string token)
        {
            _oldToken = _n.Token.GetValue(null, null);
            _oldInfo = _n.Info.GetValue(null, null);
            _oldDb = _n.DbType.GetValue(null);
            _oldProvider = _n.Provider.GetValue(null);
            _set = true;
            CloseConnection();
            _n.SetProvider.Invoke(null, new object[] { Activator.CreateInstance(_n.Entrance) });
            _n.SetSingle.Invoke(null, new object[] { true });
            _n.SetLogin.Invoke(null, new object[] { token });
            _container = Activator.CreateInstance(_n.Container);
        }

        public void Dispose()
        {
            if (!_set)
            {
                return;
            }
            _set = false;
            Try(delegate { CloseConnection(); });
            Try(delegate { _n.RemoveTrans.Invoke(_n.Courier.GetValue(null, null), null); });
            Try(delegate { _n.SetProvider.Invoke(null, new object[] { _oldProvider }); });
            Try(delegate { _n.Token.SetValue(null, _oldToken, null); });
            Try(delegate { _n.Info.SetValue(null, _oldInfo, null); });
            Try(delegate { _n.DbType.SetValue(null, _oldDb); });
        }

        // 在 U8 自己的事务里执行（TransactionCreator 的 RequiresNew，ReadCommitted）：step 正常返回才提交，抛异常就整体回滚，异常原样抛出。
        // U8 客户端里这层事务由业务函数所在的服务进程提供，桥进程里没有，要自己开。Enter 已设 ServerToken，
        // 否则 TransactionCreator 给的是空事务。范围内 U8 的数据访问共用一条连接，结束时关闭。返回是否升级成了分布式事务。
        public bool InTransaction(Action step)
        {
            using (IDisposable scope = (IDisposable)MoU8Refl.Call(_n.NewScope, null))
            {
                if (Transaction.Current == null)
                {
                    throw new BridgeException(503, "com_unavailable", "U8 生产制造组件没有开启事务，未保存");
                }
                step();
                bool wide = Transaction.Current.TransactionInformation.DistributedIdentifier != Guid.Empty;
                MoU8Refl.Unwrap(delegate { return _n.Complete.Invoke(scope, null); });
                return wide;
            }
        }

        // UserContextGetter.U8LoginInfo（制单信息）；取不到返回 null。
        public object LoginInfo()
        {
            return _n.LoginInfo.GetValue(null, null);
        }

        // 本线程 ConnectionCourier 缓存的连接（没有时 CloseCurrentConnection 什么也不做）。
        void CloseConnection()
        {
            _n.CloseConn.Invoke(_n.Courier.GetValue(null, null), null);
        }

        static void Try(Action step)
        {
            try
            {
                step();
            }
            catch (Exception)
            {
            }
        }

        static Net Load()
        {
            lock (Gate)
            {
                if (_net == null)
                {
                    _net = Net.Build();
                }
                return _net;
            }
        }

        // 反射拿到的类型和成员；成功后缓存（进程内 U8 程序集不会换）。
        sealed class Net
        {
            public MethodInfo SetProvider;
            public Type Entrance;
            public MethodInfo SetLogin;
            public PropertyInfo Token;
            public PropertyInfo Info;
            public PropertyInfo LoginInfo;
            public Type Container;
            public FieldInfo DbType;
            public MethodInfo SetSingle;
            public FieldInfo Provider;
            public PropertyInfo Courier;
            public MethodInfo CloseConn;
            public MethodInfo RemoveTrans;
            public MethodInfo NewScope;
            public MethodInfo Complete;

            public static Net Build()
            {
                Assembly bf = MoU8Refl.Asm(Dispatcher);
                Assembly cs = MoU8Refl.Asm(ContextSrv);
                Assembly db = MoU8Refl.Asm(DbConn);
                Net n = new Net();
                Type factory = MoU8Refl.Need(bf, Dispatcher + ".BFTarget.TargetProviderFactory");
                n.SetProvider = MoU8Refl.Proxy(factory, "SetCustomBFProvider", 1);
                // 原来的自定义提供者没有公共 getter，读私有 [ThreadStatic] 字段（按当前线程取值）。
                n.Provider = factory.GetField("m_cstBFProvider", BindingFlags.NonPublic | BindingFlags.Static);
                n.Entrance = MoU8Refl.Need(bf, Dispatcher + ".BFTarget.U8MEntranceHelper");
                Type thread = MoU8Refl.Need(cs, ContextSrv + ".ThreadContext");
                n.SetLogin = MoU8Refl.Method(thread, "SetLoginInfo", new Type[] { typeof(string) });
                n.Token = MoU8Refl.Prop(thread, "ServerToken");
                n.Info = MoU8Refl.Prop(thread, "U8LoginInfo");
                n.LoginInfo = MoU8Refl.Prop(MoU8Refl.Need(cs, ContextSrv + ".UserContextGetter"), "U8LoginInfo");
                n.Container = MoU8Refl.Need(cs, ContextSrv + ".DefaultContextContainer");
                Type conn = MoU8Refl.Need(db, DbConn + ".ThreadDBConnInfo");
                n.DbType = conn.GetField("DBConnectionType", BindingFlags.Public | BindingFlags.Static);
                n.SetSingle = MoU8Refl.Method(conn, "SetSingleDBConnectionType", new Type[] { typeof(bool) });
                Type courier = MoU8Refl.Need(db, DbConn + ".ConnectionCourier");
                n.Courier = MoU8Refl.Prop(courier, "Instance");
                n.CloseConn = MoU8Refl.Instance(courier, "CloseCurrentConnection");
                n.RemoveTrans = MoU8Refl.Instance(courier, "RemoveCustomTransaction");
                // 方法名是 U8 的原拼写。
                n.NewScope = MoU8Refl.Method(MoU8Refl.Need(db, DbConn + ".TransactionCreator"), "CreateReuiresNewTransactionScope", Type.EmptyTypes);
                n.Complete = MoU8Refl.Instance(MoU8Refl.Need(db, DbConn + ".IU8TransactionScope"), "Complete");
                if (n.DbType == null || n.Provider == null)
                {
                    throw MoU8Refl.Missing(n.DbType == null ? "ThreadDBConnInfo.DBConnectionType" : "TargetProviderFactory.m_cstBFProvider");
                }
                return n;
            }
        }
    }

    // 生产制造组件的反射小工具（MoU8Ctx、MoGenU8、MoOrderU8 共用）。缺成员一律 503 com_unavailable。
    internal static class MoU8Refl
    {
        // 先用进程里已加载的同名程序集（U8 API 框架可能已从同一目录加载过），否则按短名加载，由 U8Resolve 在 U8 目录里找。
        internal static Assembly Asm(string name)
        {
            Assembly[] all = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < all.Length; i++)
            {
                if (string.Equals(all[i].GetName().Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return all[i];
                }
            }
            return Assembly.Load(name);
        }

        internal static Type Need(Assembly asm, string name)
        {
            Type t = asm.GetType(name, false);
            if (t == null)
            {
                throw Missing(name);
            }
            return t;
        }

        // 代理方法：公共静态、按名字和参数个数找（MOMExecutor 里同名方法没有重载）。
        internal static MethodInfo Proxy(Type t, string name, int args)
        {
            MethodInfo[] all = t.GetMethods(BindingFlags.Public | BindingFlags.Static);
            MethodInfo hit = null;
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i].Name == name && all[i].GetParameters().Length == args)
                {
                    if (hit != null)
                    {
                        throw Missing(t.Name + "." + name + "（有重载）");
                    }
                    hit = all[i];
                }
            }
            if (hit == null)
            {
                throw Missing(t.Name + "." + name);
            }
            return hit;
        }

        internal static MethodInfo Method(Type t, string name, Type[] args)
        {
            MethodInfo m = t.GetMethod(name, BindingFlags.Public | BindingFlags.Static, null, args, null);
            if (m == null)
            {
                throw Missing(t.Name + "." + name);
            }
            return m;
        }

        internal static MethodInfo Instance(Type t, string name)
        {
            MethodInfo m = t.GetMethod(name, BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (m == null)
            {
                throw Missing(t.Name + "." + name);
            }
            return m;
        }

        internal static PropertyInfo Prop(Type t, string name)
        {
            PropertyInfo p = t.GetProperty(name, BindingFlags.Public | BindingFlags.Static);
            if (p == null)
            {
                throw Missing(t.Name + "." + name);
            }
            return p;
        }

        internal static BridgeException Missing(string what)
        {
            return new BridgeException(503, "com_unavailable", "U8 生产制造组件不可用：缺少 " + what);
        }

        // 执行一次反射调用，TargetInvocationException 换成内层异常原样抛（保留堆栈）。
        internal static object Unwrap(Func<object> call)
        {
            try
            {
                return call();
            }
            catch (TargetInvocationException ex)
            {
                if (ex.InnerException != null)
                {
                    ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                }
                throw;
            }
        }

        internal static object Call(MethodInfo m, object[] args)
        {
            return Unwrap(delegate { return m.Invoke(null, args); });
        }
    }
}
