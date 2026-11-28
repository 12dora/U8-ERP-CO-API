using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;

namespace U8Co
{
    // 一次报表组件调用的输入。连接串只在内存里，不进日志、审计、异常和响应。
    internal sealed class UapCall
    {
        public UapReport Report;
        public string ViewId;
        public string Acc;
        public string User;
        public string MetaConn;
        public string DataConn;
        public List<UapValue> Values;
        // 登录对象的 UfDbName 与其中的口令：只用于从消息里抹掉。
        public string RawOle;
        public string Password;
        // 请求连接（账套库）：组件报错时用它删掉组件留下的临时表。
        public object Conn;
    }

    internal sealed class UapOutcome
    {
        public string Table;
        public string Kind;
        public string Where;
    }

    // 用 U8 自己的报表组件取数：过滤服务程序集（u8Home\UAP）运行时加载，FilterArgs / FilterItem 反射构造；
    // 打开 U8 的过滤对象 UFGeneralFilter.FilterSrv，把条件值写进它的条件项，再调报表组件的 GetSql(FilterArgs)。
    // 结果是组件填好的全局临时表 tempdb..UFTmpTable<guid>。只在登录对象所在的 STA 线程上调用。
    internal static class UapEngine
    {
        internal const string AssemblyFile = "UFIDA.U8.UAP.Services.ReportFilterService.dll";
        internal const string FilterProgId = "UFGeneralFilter.FilterSrv";
        const string Ns = "UFIDA.U8.UAP.Services.ReportFilterService.";
        const BindingFlags Get = BindingFlags.GetProperty;
        const BindingFlags Set = BindingFlags.SetProperty;
        const BindingFlags Call = BindingFlags.InvokeMethod;
        static readonly Regex TmpName = new Regex(@"\Atempdb\.\.UFTmpTable[0-9A-Za-z_]{1,80}\z", RegexOptions.CultureInvariant);
        static readonly object LoadGate = new object();
        static Assembly _asm;

        internal static bool IsComponentTable(string name)
        {
            return name != null && TmpName.IsMatch(name);
        }

        static Assembly Load(string u8Home)
        {
            lock (LoadGate)
            {
                if (_asm == null)
                {
                    string path = Path.Combine(Path.Combine(u8Home ?? "", "UAP"), AssemblyFile);
                    if (!File.Exists(path))
                    {
                        throw new BridgeException(503, "com_unavailable", "找不到 U8 报表过滤服务程序集");
                    }
                    _asm = Assembly.LoadFrom(path);
                }
                return _asm;
            }
        }

        // 返回组件结果表名；组件报错、被取消 502 report_failed，结果不是临时表 422 report_not_runnable。
        // 任何非 BridgeException 的异常（COM、SQL、反射）都转成 502 并去掉连接串、口令，不让原文进 500 响应和审计。
        public static UapOutcome Run(object login, string u8Home, UapCall c, bool wantWhere)
        {
            try
            {
                return RunRaw(login, u8Home, c, wantWhere);
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (TargetInvocationException ex)
            {
                throw UapText.Failed((ex.InnerException ?? ex).Message, c);
            }
            catch (Exception ex)
            {
                throw UapText.Failed(ex.Message, c);
            }
        }

        static UapOutcome RunRaw(object login, string u8Home, UapCall c, bool wantWhere)
        {
            Assembly asm = Load(u8Home);
            object e = Args(asm, login, c);
            object vf = null;
            object rpt = null;
            try
            {
                vf = OpenFilter(login, e, c);
                Invoke(e, "RawFilter", Set, vf);
                rpt = ComUtil.Create(c.Report.ClassName);
                if (rpt == null)
                {
                    throw new BridgeException(422, "report_not_runnable", "报表组件未注册");
                }
                GetSql(rpt, e, c);
                return Outcome(e, vf, wantWhere, c);
            }
            finally
            {
                ComUtil.Final(rpt);
                ComUtil.Final(vf);
            }
        }

        static object Args(Assembly asm, object login, UapCall c)
        {
            Type fa = asm.GetType(Ns + "FilterArgs", true);
            Type fi = asm.GetType(Ns + "FilterItem", true);
            UapReport r = c.Report;
            object e = Activator.CreateInstance(fa, new object[] { r.Id, r.FilterId ?? "", r.FilterClass ?? "", r.ClassName, login });
            Invoke(e, "ViewID", Set, c.ViewId);
            object srv = Invoke(e, "FltSrv", Get);
            for (int i = 0; i < c.Values.Count; i++)
            {
                UapValue v = c.Values[i];
                if (v.V1.Length == 0 && v.V2.Length == 0)
                {
                    continue;
                }
                object item = v.Range ? Activator.CreateInstance(fi, new object[] { v.Key, v.V1, v.V2 })
                    : Activator.CreateInstance(fi, new object[] { v.Key, v.V1 });
                Invoke(srv, "Add", Call, item);
            }
            object args = Invoke(e, "Args", Get);
            Invoke(args, "Add", Call, "NetMetaConnString", c.MetaConn);
            Invoke(args, "Add", Call, "NetDataConnString", c.DataConn);
            Invoke(args, "Add", Call, "columns", "");
            Invoke(e, "AccID", Set, c.Acc);
            Invoke(e, "LangID", Set, "zh-CN");
            Invoke(e, "UserID", Set, c.User);
            // 无界面运行（同 U8 的定时报表服务），组件不弹窗。
            Invoke(e, "bShowUI", Set, false);
            Invoke(Invoke(e, "DataSource", Get), "SelectString", Set, "");
            return e;
        }

        // U8 的过滤对象：参数照抄 FilterArgs.Args，OpenFilter(login, filterId, "", "", ByRef err, ByRef hidden)，
        // 再把每个条件项的值写成调用方的值（没有的写空串，同 U8 引擎）。
        static object OpenFilter(object login, object e, UapCall c)
        {
            object vf = ComUtil.Create(FilterProgId);
            if (vf == null)
            {
                throw new BridgeException(503, "com_unavailable", "U8 过滤组件未注册");
            }
            try
            {
                CopyArgs(e, vf);
                object[] oa = new object[] { login, c.Report.FilterId ?? "", "", "", null, true };
                object ok = ComUtil.CallRef(vf, "OpenFilter", oa, new int[] { 4, 5 });
                if (!Values.Flag(ok))
                {
                    throw UapText.Failed("打开过滤条件失败：" + Values.Text(oa[4]), c);
                }
                SetItems(vf, c.Values);
                return vf;
            }
            catch
            {
                ComUtil.Final(vf);
                throw;
            }
        }

        static void CopyArgs(object e, object vf)
        {
            object args = Invoke(e, "Args", Get);
            object target = ComUtil.Get(vf, "FilterArgs");
            ICollection keys = (ICollection)Invoke(args, "Keys", Get);
            foreach (object k in keys)
            {
                string key = Convert.ToString(k);
                object value = Invoke(args, "Item", Get, key);
                ComUtil.Call(target, "Add", new object[] { value, key });
            }
            ComUtil.ReleaseOne(target);
        }

        static void SetItems(object vf, List<UapValue> values)
        {
            Dictionary<string, UapValue> map = new Dictionary<string, UapValue>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < values.Count; i++)
            {
                map[values[i].Key] = values[i];
            }
            object list = ComUtil.Get(vf, "FilterList");
            int n = Convert.ToInt32(ComUtil.Get(list, "Count"));
            for (int i = 1; i <= n; i++)
            {
                object it = list.GetType().InvokeMember("Item", Call | Get, null, list, new object[] { i });
                UapValue v;
                map.TryGetValue(Values.Text(ComUtil.Get(it, "Key")), out v);
                ComUtil.Set(it, "varValue", v == null ? "" : v.V1);
                if (Values.Flag(ComUtil.Get(it, "RangeInput")))
                {
                    ComUtil.Set(it, "varValue2", v == null ? "" : v.V2);
                }
                ComUtil.ReleaseOne(it);
            }
            ComUtil.ReleaseOne(list);
        }

        // 按值传 FilterArgs（按引用传会坏）。组件抛的异常只留首条消息，去掉连接串。
        static void GetSql(object rpt, object e, UapCall c)
        {
            try
            {
                rpt.GetType().InvokeMember("GetSql", Call, null, rpt, new object[] { e });
            }
            catch (TargetInvocationException ex)
            {
                Exception inner = ex.InnerException ?? ex;
                throw UapText.Failed(inner.Message, c);
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw UapText.Failed(ex.Message, c);
            }
        }

        static UapOutcome Outcome(object e, object vf, bool wantWhere, UapCall c)
        {
            object ds = Invoke(e, "DataSource", Get);
            UapOutcome o = new UapOutcome();
            o.Kind = Convert.ToString(Invoke(ds, "Type", Get));
            o.Table = (Convert.ToString(Invoke(ds, "SQL", Get)) ?? "").Trim();
            string err = Convert.ToString(Invoke(e, "ErrString", Get)) ?? "";
            bool canceled = Values.Flag(Invoke(e, "Canceled", Get));
            if (wantWhere)
            {
                o.Where = UapText.Clean(Values.Text(ComUtil.Call(vf, "GetSQLWhere", new object[0])), c);
            }
            if (err.Trim().Length > 0 || canceled)
            {
                UapTable.DropComponent(o.Table, c);
                throw UapText.Failed(canceled ? "报表组件取消了查询" : err, c);
            }
            if (o.Kind != "TemplateTable" || !IsComponentTable(o.Table))
            {
                Dictionary<string, object> detail = new Dictionary<string, object>();
                detail["data_source_type"] = o.Kind;
                throw new BridgeException(422, "report_not_runnable", "该报表的数据源不是临时表（" + o.Kind + "），暂不支持通过接口运行")
                    .WithDetail(detail);
            }
            return o;
        }

        static object Invoke(object target, string name, BindingFlags flags, params object[] args)
        {
            try
            {
                return target.GetType().InvokeMember(name, flags, null, target, flags == Get && args.Length == 0 ? null : args);
            }
            catch (TargetInvocationException ex)
            {
                throw ex.InnerException ?? ex;
            }
        }
    }

    // 组件消息清理：去掉连接串、口令片段，截短。
    internal static class UapText
    {
        static readonly Regex Secret = new Regex(@"(?i)(password|pwd|user id|uid)\s*=[^;""]*", RegexOptions.CultureInvariant);

        internal static string Clean(string text, UapCall c)
        {
            string s = text ?? "";
            if (c != null)
            {
                s = Remove(s, c.MetaConn);
                s = Remove(s, c.DataConn);
                s = Remove(s, c.RawOle);
                s = Remove(s, c.Password);
            }
            s = Secret.Replace(s, "$1=***").Trim();
            return s.Length > 300 ? s.Substring(0, 300) : s;
        }

        static string Remove(string s, string secret)
        {
            return secret == null || secret.Length == 0 ? s : s.Replace(secret, "***");
        }

        internal static BridgeException Failed(string message, UapCall c)
        {
            string text = Clean(message, c);
            return new BridgeException(502, "report_failed", text.Length == 0 ? "报表组件执行失败" : text);
        }
    }
}
