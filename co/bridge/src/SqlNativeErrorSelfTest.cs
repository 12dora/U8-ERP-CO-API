using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;

namespace U8Co
{
    // --selftest 的 SQL NativeError 与 CoRows.TryHeadRow 部分：不连库、不建 COM，用托管桩对象模拟 ADO Errors。
    internal static class SqlNativeErrorSelfTest
    {
        public static void Run()
        {
            CheckHas();
            CheckDuplicateAndMissing();
            CheckGuardStaleErrors();
            CheckSysUnreadable();
            CheckTryHeadRow();
        }

        static void CheckHas()
        {
            Expect("null conn", !SqlNativeError.Has(null, 208));
            Expect("no codes", !SqlNativeError.Has(FakeConn(208)));
            Expect("empty errors", !SqlNativeError.Has(FakeConn(), 208));
            Expect("single match", SqlNativeError.Has(FakeConn(208), 208));
            Expect("multi match second", SqlNativeError.Has(FakeConn(0, 2627), 2601, 2627));
            Expect("mismatch", !SqlNativeError.Has(FakeConn(547), 2601, 2627));
            Expect("non ado object", !SqlNativeError.Has(new object(), 208));
            Expect("null native error", !SqlNativeError.Has(new NullNativeConn(), 208));
            FakeAdoConn conn = new FakeAdoConn(new int[] { 2627 });
            SqlNativeError.Clear(conn);
            Expect("clear empties", !SqlNativeError.Has(conn, 2627));
            SqlNativeError.Clear(null);
            SqlNativeError.Clear(new object());
        }

        static void CheckDuplicateAndMissing()
        {
            Exception com = new COMException("any locale text");
            Exception wrapped = new TargetInvocationException(com);
            Exception managed = new InvalidOperationException("managed");
            Exception wrappedManaged = new TargetInvocationException(managed);
            BridgeException bex = new BridgeException(400, "bad_request", "x");
            Expect("dup 2601", SqlNativeError.IsDuplicateKey(FakeConn(2601), com));
            Expect("dup 2627", SqlNativeError.IsDuplicateKey(FakeConn(2627), com));
            Expect("dup wrapped com", SqlNativeError.IsDuplicateKey(FakeConn(2627), wrapped));
            Expect("dup ignores managed", !SqlNativeError.IsDuplicateKey(FakeConn(2627), managed));
            Expect("dup ignores wrapped managed", !SqlNativeError.IsDuplicateKey(FakeConn(2627), wrappedManaged));
            Expect("dup ignores bridge ex", !SqlNativeError.IsDuplicateKey(FakeConn(2627), bex));
            Expect("dup ignores null ex", !SqlNativeError.IsDuplicateKey(FakeConn(2627), null));
            Expect("dup ignores 208", !SqlNativeError.IsDuplicateKey(FakeConn(208), com));
            Expect("missing 208", SqlNativeError.IsMissingObject(FakeConn(208), com));
            Expect("missing wrapped com", SqlNativeError.IsMissingObject(FakeConn(208), wrapped));
            Expect("missing ignores managed", !SqlNativeError.IsMissingObject(FakeConn(208), managed));
            Expect("missing ignores bridge ex", !SqlNativeError.IsMissingObject(FakeConn(208), bex));
            Expect("missing ignores 2627", !SqlNativeError.IsMissingObject(FakeConn(2627), com));
        }

        static void CheckGuardStaleErrors()
        {
            FakeAdoConn staleDup = new FakeAdoConn(new int[] { 2627 });
            Expect("stale dup cleared", GuardThrowsCom(staleDup, SqlNativeError.IsDuplicateKey, delegate
            {
                throw new COMException("timeout");
            }));
            FakeAdoConn staleMissing = new FakeAdoConn(new int[] { 208 });
            Expect("stale missing cleared", GuardThrowsCom(staleMissing, SqlNativeError.IsMissingObject, delegate
            {
                throw new COMException("timeout");
            }));
            FakeAdoConn freshDup = new FakeAdoConn(new int[] { 547 });
            Expect("fresh dup translated", GuardTranslates(freshDup, SqlNativeError.IsDuplicateKey, delegate
            {
                freshDup.Push(2627);
                throw new TargetInvocationException(new COMException("dup"));
            }));
            FakeAdoConn managedWithDup = new FakeAdoConn(new int[] { 2627 });
            bool caughtManaged = false;
            try
            {
                SqlNativeError.Guard(managedWithDup, delegate
                {
                    managedWithDup.Push(2627);
                    throw new InvalidOperationException("bug");
                }, SqlNativeError.IsDuplicateKey, delegate { return new BridgeException(409, "dup", "dup"); });
            }
            catch (InvalidOperationException)
            {
                caughtManaged = true;
            }
            Expect("managed not translated", caughtManaged);
        }

        static bool GuardThrowsCom(object conn, Func<object, Exception, bool> match, Action body)
        {
            try
            {
                SqlNativeError.Guard(conn, body, match, delegate { return new BridgeException(409, "hit", "hit"); });
                return false;
            }
            catch (COMException)
            {
                return true;
            }
        }

        static bool GuardTranslates(object conn, Func<object, Exception, bool> match, Action body)
        {
            try
            {
                SqlNativeError.Guard(conn, body, match, delegate { return new BridgeException(409, "hit", "hit"); });
                return false;
            }
            catch (BridgeException ex)
            {
                return ex.Status == 409 && ex.Code == "hit";
            }
        }

        static void CheckSysUnreadable()
        {
            Expect("sys 229", ReportsMgmtSales.SysUnreadable(FakeConn(229)));
            Expect("sys 208", ReportsMgmtSales.SysUnreadable(FakeConn(208)));
            Expect("sys 916", ReportsMgmtSales.SysUnreadable(FakeConn(916)));
            Expect("sys 4060", ReportsMgmtSales.SysUnreadable(FakeConn(4060)));
            Expect("sys other", !ReportsMgmtSales.SysUnreadable(FakeConn(547)));
        }

        static void CheckTryHeadRow()
        {
            VoucherKind unknown = new VoucherKind();
            unknown.Name = "unsupported_demo";
            unknown.Family = "other";
            Dictionary<string, object> row;
            Expect("try head unsupported", !CoRows.TryHeadRow(null, unknown, 1, out row) && row == null);
            bool threw = false;
            try
            {
                CoRows.HeadRow(null, unknown, 1);
            }
            catch (BridgeException ex)
            {
                threw = ex.Status == 400 && ex.Code == "bad_request";
            }
            Expect("head unsupported throws 400", threw);
        }

        internal static object FakeConn(params int[] codes)
        {
            return new FakeAdoConn(codes);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("sql native error " + name);
            }
        }

        sealed class FakeAdoConn
        {
            readonly FakeAdoErrors _errors;

            public FakeAdoConn(int[] codes)
            {
                _errors = new FakeAdoErrors(codes);
            }

            public object Errors
            {
                get { return _errors; }
            }

            public void Push(int code)
            {
                _errors.Push(code);
            }
        }

        sealed class FakeAdoErrors
        {
            readonly List<int> _codes;

            public FakeAdoErrors(int[] codes)
            {
                _codes = new List<int>(codes ?? new int[0]);
            }

            public int Count
            {
                get { return _codes.Count; }
            }

            public object Item(int index)
            {
                return new FakeAdoErr(_codes[index]);
            }

            public void Clear()
            {
                _codes.Clear();
            }

            public void Push(int code)
            {
                _codes.Add(code);
            }
        }

        sealed class FakeAdoErr
        {
            readonly int _code;

            public FakeAdoErr(int code)
            {
                _code = code;
            }

            public int NativeError
            {
                get { return _code; }
            }
        }

        sealed class NullNativeConn
        {
            public object Errors
            {
                get { return new NullNativeErrors(); }
            }
        }

        sealed class NullNativeErrors
        {
            public int Count
            {
                get { return 1; }
            }

            public object Item(int index)
            {
                return new NullNativeErr();
            }
        }

        sealed class NullNativeErr
        {
            public object NativeError
            {
                get { return DBNull.Value; }
            }
        }
    }
}
