using System;
using System.Collections;
using System.Data;
using System.Reflection;

namespace U8Co
{
    // U8 自己的总账 .NET 组件（U8 界面「记账」走的那一套，经 FAG HTTP 池调用）在桥进程里直接用：
    // <u8Home>\LZW 的 UFIDA.U8.GL.Dal（BalanceDao.VouchPostGather、GetTrialBalance）和 UFIDA.U8.GL.Rules
    // （BalanceRule.VouchPostAll、QcCheck）。加载、依赖解析、反射调用见 GlNet，登录上下文（HttpLoginContext.UserData）见 GlNetCtx。
    // 调用方在 GlNet.Enter / Leave 之间使用。首次用到时核对类型、方法、字段，缺了 503。
    internal sealed class GlPostNet
    {
        static readonly object Gate = new object();
        static readonly GlNet Net = new GlNet("U8 总账记账组件不可用：");
        static GlPostNet _loaded;

        GlNetCtx _ctx;
        Type _dao;
        Type _rule;
        MethodInfo _gather;
        MethodInfo _trial;
        MethodInfo _postAll;
        MethodInfo _qcCheck;

        // 必须在 GlNet.Enter 之后调用。成功的结果缓存，失败下次重试。
        public static GlPostNet Load()
        {
            lock (Gate)
            {
                if (_loaded == null)
                {
                    _loaded = Build();
                }
                return _loaded;
            }
        }

        static GlPostNet Build()
        {
            GlPostNet net = new GlPostNet();
            net._dao = Net.TypeIn("LZW", "UFIDA.U8.GL.Dal", "UFIDA.U8.GL.Dal.BalanceDao");
            net._rule = Net.TypeIn("LZW", "UFIDA.U8.GL.Rules", "UFIDA.U8.GL.Rules.BalanceRule");
            net._ctx = GlNetCtx.Load(Net);
            net._gather = Net.NeedMethod(net._dao, "VouchPostGather",
                new Type[] { typeof(int), typeof(byte), typeof(string), typeof(byte), typeof(int) });
            net._trial = Net.NeedMethod(net._dao, "GetTrialBalance", new Type[] { typeof(int), typeof(int), typeof(bool) });
            net._postAll = Net.NeedMethod(net._rule, "VouchPostAll", new Type[] { typeof(int), typeof(int) });
            net._qcCheck = Net.NeedMethod(net._rule, "QcCheck", new Type[] { typeof(int), typeof(int), typeof(int) });
            return net;
        }

        // U8 的 DAL 从 HttpLoginContext.UserData 取连接串（ConnString4Dn）、操作员姓名（UserName → cbook）、账套号（AccID）；
        // QcCheck 的 ZzPub 还要 operDate。连接串只进这个对象，不记日志。
        public object NewUser(string conn, GlPostReq req, WorkItem item, string date)
        {
            GlNetLogin login = new GlNetLogin();
            login.Conn = conn;
            login.UserName = req.Poster;
            login.Acc = item.Acc ?? "";
            login.Year = req.Year;
            login.Date = date;
            login.UserId = item.Operator ?? "";
            return _ctx.NewUser(login);
        }

        // [ThreadStatic]：只在当前（写工人）线程上生效。调用方必须在 finally 里 Unbind。
        public void Bind(object user)
        {
            _ctx.Bind(user);
        }

        // 记账线程上原本没有 UserData，清空即还原。
        public void Unbind()
        {
            _ctx.Restore(null);
        }

        public DataSet Gather(GlPostReq req)
        {
            object[] args = new object[] { req.Period, (byte)(req.Cash ? 1 : 0), req.Cond, (byte)(req.Master ? 1 : 0), req.Year };
            return GlNet.New(_dao, _gather, args) as DataSet;
        }

        public void PostAll(GlPostReq req)
        {
            GlNet.New(_rule, _postAll, new object[] { req.Period, req.Year });
        }

        // 照 UCPost.QCCheck：期初对账按第 0 期（BalanceCheck(0, 年度)），checktype -1 全做。会写 GL_merror 和 GL_mend 第 0 期的 bpri_check。
        public IDictionary QcCheck(int year)
        {
            return GlNet.New(_rule, _qcCheck, new object[] { 0, year, -1 }) as IDictionary;
        }

        // 期初试算（UCTrial 用的 GetTrialBalance(期间, 年度)）：期间 0 时一级科目按类汇总第 1 期的 mb，
        // 期间 1（年中建账的建账年度）时汇总第 1 期的 me（借正贷负）。
        public IEnumerable Trial(int period, int year)
        {
            return GlNet.New(_dao, _trial, new object[] { period, year, false }) as IEnumerable;
        }
    }
}
