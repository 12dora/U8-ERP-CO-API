using System;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace U8Co
{
    // 在桥进程里直接用 U8 总账的 .NET 组件（U8 新界面经 FAG HTTP 池调用的那一套）：<u8Home>\LZW 的 UFIDA.U8.GL.Dal、
    // UFIDA.U8.GL.Rules 等，AnyCPU、net4.8，32 位桥能加载。一律反射晚绑定，不引用这些程序集。
    // 依赖（Dto、Utils、Dapper 等）只在调用期间（Enter / Leave，按线程）按短名在 Dirs 的子目录里找，带防重入；
    // 卫星资源和移动审批程序集不找。类型、方法缺了抛 503 u8_unavailable，消息前缀由使用方给（Label）。
    // 记账（GlPostNet）、凭证整理（GlCompact）、总账选项（GlOptions）共用；登录上下文见 GlNetCtx。
    internal sealed class GlNet
    {
        internal static readonly string[] Dirs = new string[] { "LZW", "LServer", "Framework", "U8Framework", "Interop", "" };
        static readonly object Gate = new object();
        static bool _hooked;

        [ThreadStatic]
        static int _active;

        [ThreadStatic]
        static bool _busy;

        readonly string _label;

        // label：503 消息的前缀，如「U8 总账记账组件不可用：」。
        public GlNet(string label)
        {
            _label = label ?? "";
        }

        public static void Enter()
        {
            lock (Gate)
            {
                if (!_hooked)
                {
                    AppDomain.CurrentDomain.AssemblyResolve += Resolve;
                    _hooked = true;
                }
            }
            _active++;
        }

        public static void Leave()
        {
            if (_active > 0)
            {
                _active--;
            }
        }

        static Assembly Resolve(object sender, ResolveEventArgs args)
        {
            if (_active == 0 || _busy || args == null)
            {
                return null;
            }
            string name = U8Resolve.ShortName(args.Name);
            if (!U8Resolve.SafeName(name) || U8Resolve.Optional(name) || U8Resolve.IsMobile(name))
            {
                return null;
            }
            _busy = true;
            try
            {
                return U8Resolve.FindUnder(Paths.U8Home, Dirs, name, true);
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                _busy = false;
            }
        }

        // u8Home\<dir>\<name>.dll（每个程序集只在一个子目录里找，与 CompatAssemblies 的登记一致）。
        public Assembly Need(string dir, string name)
        {
            Assembly asm;
            try
            {
                asm = U8Resolve.FindUnder(Paths.U8Home, new string[] { dir }, name, true);
            }
            catch (Exception ex)
            {
                throw Unavailable(dir + "\\" + name + ".dll 加载失败：" + GlPostTx.FirstLine(ex.Message));
            }
            if (asm == null)
            {
                throw Unavailable("u8Home\\" + dir + " 下没有 " + name + ".dll");
            }
            return asm;
        }

        public Type NeedType(Assembly asm, string name)
        {
            Type type;
            try
            {
                type = asm.GetType(name, false);
            }
            catch (Exception ex)
            {
                throw Unavailable("类型 " + name + " 加载失败：" + GlPostTx.FirstLine(ex.Message));
            }
            if (type == null)
            {
                throw Unavailable("没有类型 " + name);
            }
            return type;
        }

        // 程序集加类型名：Need 再 NeedType。
        public Type TypeIn(string dir, string asm, string name)
        {
            return NeedType(Need(dir, asm), name);
        }

        // 公共实例方法，按参数类型精确匹配。
        public MethodInfo NeedMethod(Type type, string name, Type[] args)
        {
            MethodInfo method = type.GetMethod(name, BindingFlags.Public | BindingFlags.Instance, null, args, null);
            if (method == null)
            {
                throw Unavailable(type.Name + "." + name + " 的签名与预期不符");
            }
            return method;
        }

        public BridgeException Unavailable(string what)
        {
            return new BridgeException(503, "u8_unavailable", _label + what);
        }

        public static object Create(Type type)
        {
            try
            {
                return Activator.CreateInstance(type);
            }
            catch (TargetInvocationException ex)
            {
                throw Inner(ex);
            }
        }

        public static object Call(MethodInfo method, object target, object[] args)
        {
            try
            {
                return method.Invoke(target, args);
            }
            catch (TargetInvocationException ex)
            {
                throw Inner(ex);
            }
        }

        // 新建 type 的实例再调用 method（U8 的 Rule / Dao 都是无参构造、用完即弃）。
        public static object New(Type type, MethodInfo method, object[] args)
        {
            return Call(method, Create(type), args);
        }

        // 把 U8 抛的原异常连同堆栈原样抛出；没有内层异常时抛外层。
        static Exception Inner(TargetInvocationException ex)
        {
            if (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            }
            return ex;
        }
    }
}
