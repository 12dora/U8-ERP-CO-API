using System;
using System.Reflection;

namespace U8Co
{
    // --selftest 的事务丢失判断部分：U8 组件拒绝时事务已不在是 504，事务还在是 409；提交后的回读失败是 504。
    // 连接和组件用普通对象代替，不连库、不建 COM。
    internal static class StockCallInSelfTest
    {
        public static void Run()
        {
            CheckRunIn();
            CheckPosition();
            CheckGone();
        }

        // 准备步骤读写过表之后事务才开始：U8 返回 false 又结束了事务，不能按没写处理。
        static void CheckRunIn()
        {
            FakeConn conn = new FakeConn();
            FakeCo co = new FakeCo(conn);
            StockAt at = StockCall.AtFor("Take", new object[] { 0, 0, "", conn, 0, "" }, new int[] { 2 }, null);
            at.Before = delegate { conn.Tran = 1; };
            Expect("lost after before", Code(delegate { StockCall.RunIn(Context(conn), co, at); }) == "outcome_unknown");
            co.Ends = false;
            conn.Tran = 0;
            Expect("refused in transaction", Code(delegate { StockCall.RunIn(Context(conn), co, at); }) == "u8_rejected");
            // 准备之后仍读到 0：事务还没有真正开始，U8 没有写。
            at.Before = null;
            conn.Tran = 0;
            Expect("never started", Code(delegate { StockCall.RunIn(Context(conn), co, at); }) == "u8_rejected");
        }

        // 写货位：返回 false、或返回 true 但错误说明非空，都算失败。
        static void CheckPosition()
        {
            foreach (bool ok in new bool[] { false, true })
            {
                FakeConn conn = new FakeConn();
                FakeCo co = new FakeCo(conn);
                co.Ok = ok;
                conn.Tran = 1;
                Expect("position lost " + ok, Code(delegate { StockPosLines.Call(Context(conn), co, 1, "x"); }) == "outcome_unknown");
                conn.Tran = 1;
                co.Ends = false;
                Expect("position refused " + ok, Code(delegate { StockPosLines.Call(Context(conn), co, 1, "x"); }) == "u8_rejected");
            }
        }

        static void CheckGone()
        {
            WorkContext ctx = new WorkContext();
            ctx.Item = new WorkItem();
            ctx.ConnString = "Provider=none";
            try
            {
                SaleOrderCo.Gone(ctx, Kinds.Find("sale_order"), 1234567);
            }
            catch (BridgeException ex)
            {
                Expect("gone " + ex.Code, ex.Status == 504 && ex.Code == "outcome_unknown" && ex.Message.Contains("1234567"));
                return;
            }
            Expect("gone", false);
        }

        static WorkContext Context(FakeConn conn)
        {
            WorkContext ctx = new WorkContext();
            ctx.Item = new WorkItem();
            typeof(WorkContext).GetField("_conn", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(ctx, conn);
            return ctx;
        }

        static string Code(Action act)
        {
            try
            {
                act();
                return "";
            }
            catch (BridgeException ex)
            {
                return ex.Code;
            }
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("StockCallInSelfTest " + name);
            }
        }

        // 查询只答 @@TRANCOUNT；自己兼作记录集、字段集合和字段。
        public sealed class FakeConn
        {
            public int Tran;

            public object Execute(string sql)
            {
                return this;
            }

            public bool EOF
            {
                get { return false; }
            }

            public object Fields
            {
                get { return this; }
            }

            public object Item(int index)
            {
                return this;
            }

            public object Value
            {
                get { return Tran; }
            }

            public void Close()
            {
            }
        }

        public sealed class FakeCo
        {
            readonly FakeConn _conn;
            public bool Ok;
            // 失败时结束事务。
            public bool Ends = true;

            public FakeCo(FakeConn conn)
            {
                _conn = conn;
            }

            public bool Take(object a, object b, ref string err, object conn, object c, object msg)
            {
                return Refuse(ref err);
            }

            public bool SavePositionByTempTable(object conn, string table, int state, ref string err)
            {
                return Refuse(ref err);
            }

            bool Refuse(ref string err)
            {
                err = "拒绝";
                _conn.Tran = Ends ? 0 : _conn.Tran;
                return Ok;
            }
        }
    }
}
