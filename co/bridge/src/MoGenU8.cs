using System;
using System.Collections;
using System.Data;
using System.Reflection;

namespace U8Co
{
    // 生产订单参照销售订单生成调用的 U8 组件，与 U8 界面 MO05001 同一套：UFSoft.U8.U8M.BFDispatcher 的
    // MOMExecutor.BFMomProcess_GetMOGenBaseData（列表）、MOMExecutor.BFBatchProcess_SaveMOGenQtyData（保存），
    // U8MCommonExecutor.BFSystem_GetMinSystemDate / GetMaxSystemDate（列表的日期范围）。代理方法按自己的方法名拼 BF 动作，
    // 所以一律反射调用真实的公共静态方法，不自己拼动作名。线程上下文（登录 token、单连接、BF 提供者及其恢复）见 MoU8Ctx。
    internal sealed class MoGenU8 : IDisposable
    {
        internal const string Dispatcher = MoU8Ctx.Dispatcher;
        internal const string ContextSrv = MoU8Ctx.ContextSrv;
        internal const string DbConn = MoU8Ctx.DbConn;
        static readonly object Gate = new object();
        static Net _net;

        readonly Net _n;
        readonly MoU8Ctx _ctx;

        MoGenU8(Net n, MoU8Ctx ctx)
        {
            _n = n;
            _ctx = ctx;
        }

        // 必须在 U8Resolve.Enter 之后调用。加载失败（缺 dll、签名不符）抛 503 com_unavailable，这时还没碰 U8。
        public static MoGenU8 Open(string token)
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
            return new MoGenU8(n, MoU8Ctx.Open(token));
        }

        public void Dispose()
        {
            _ctx.Dispose();
        }

        // 制单信息与 MO05001._Save 同源（UserContextGetter.U8LoginInfo 的 UserAccountId、UserId、OperDate）。
        public MoGenWho Who()
        {
            object info = _ctx.LoginInfo();
            if (info == null)
            {
                throw new BridgeException(503, "com_unavailable", "U8 登录上下文不可用");
            }
            Type t = info.GetType();
            MoGenWho who = new MoGenWho();
            who.AccId = Values.Text(Field(t, "UserAccountId").GetValue(info));
            who.UserId = Values.Text(Field(t, "UserId").GetValue(info));
            who.OperDate = (DateTime)Field(t, "OperDate").GetValue(info);
            return who;
        }

        public DateTime[] Range()
        {
            DateTime min = (DateTime)MoU8Refl.Call(_n.MinDate, new object[] { _ctx.Container });
            DateTime max = (DateTime)MoU8Refl.Call(_n.MaxDate, new object[] { _ctx.Container });
            return new DateTime[] { min, max };
        }

        // 没有符合条件的行时 U8 返回 null（BOMomProcess.GetMOGenBaseData），这里给空表。
        public DataTable List(Hashtable args)
        {
            DataSet ds = MoU8Refl.Call(_n.Get, new object[] { args, _ctx.Container }) as DataSet;
            if (ds == null || !ds.Tables.Contains(MoGenArgs.Table))
            {
                return new DataTable(MoGenArgs.Table);
            }
            return ds.Tables[MoGenArgs.Table];
        }

        // 返回每行结果 {Id, Cnt, MoId, MoDId, MoCode}，下标 0.. 按处理顺序（即请求顺序）。
        public Hashtable Save(Hashtable args)
        {
            return MoU8Refl.Call(_n.Save, new object[] { args, _ctx.Container }) as Hashtable;
        }

        static FieldInfo Field(Type t, string name)
        {
            FieldInfo f = t.GetField(name, BindingFlags.Public | BindingFlags.Instance);
            if (f == null)
            {
                throw new BridgeException(503, "com_unavailable", "U8 登录上下文缺少字段 " + name);
            }
            return f;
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

        // 生单用到的代理方法；成功后缓存。
        sealed class Net
        {
            public MethodInfo Get;
            public MethodInfo Save;
            public MethodInfo MinDate;
            public MethodInfo MaxDate;

            public static Net Build()
            {
                Assembly bf = MoU8Refl.Asm(Dispatcher);
                Net n = new Net();
                Type mom = MoU8Refl.Need(bf, Dispatcher + ".MOMExecutor");
                Type common = MoU8Refl.Need(bf, Dispatcher + ".U8MCommonExecutor");
                n.Get = MoU8Refl.Proxy(mom, "BFMomProcess_GetMOGenBaseData", 2);
                n.Save = MoU8Refl.Proxy(mom, "BFBatchProcess_SaveMOGenQtyData", 2);
                n.MinDate = MoU8Refl.Proxy(common, "BFSystem_GetMinSystemDate", 1);
                n.MaxDate = MoU8Refl.Proxy(common, "BFSystem_GetMaxSystemDate", 1);
                return n;
            }
        }
    }
}
