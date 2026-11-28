using System;
using System.Collections.Generic;

namespace U8Co
{
    // 通用报表的权限，按 U8 报表引擎的规则：
    // 功能：查询功能号 = 前缀 + "_01"；前缀先按视图（UAP_ReportView_AuthId.ViewGuid），再按报表（ReportGuid），
    //   都没有时取 Rpt_GlbDef_Base.WhereEx。报表不受控（IsReportApplyAuthControl = 0）时 U8 不查，这里也不查。
    //   前缀是 GUID 形式（如「IA[__]…_001」）时同样要求持有这个功能号：账套主管放行，其他人要在 UA_HoldAuth 里有它。
    // 视图：再要求视图功能号 前缀 + ViewIndex（ViewIndex 为 77 时持有 前缀 + "01" 也算，同 U8 的 uap_reportview_checkauth）。
    // 字段：U8 自己的字段权限组件 U8ColAuthsvr.clsColAuth 给出该视图不可见的列（逗号分隔），这些列从结果里去掉。
    // 数据权限：带组件（ClassName）的报表由组件自己按登录对象过滤（U8 引擎只对无组件的报表另加行权限），桥不再过滤。
    internal static class UapAuth
    {
        internal const string ColAuthProgId = "U8ColAuthsvr.clsColAuth";

        // 前缀 + "_01"；没有前缀时 null。
        public static string FunctionId(UapReport r, UapView v)
        {
            string prefix = v != null && v.AuthPrefix != null ? v.AuthPrefix : r.AuthPrefix;
            return prefix == null ? null : prefix + "_01";
        }

        public static void Require(PermContext p, UapReport r, UapView v)
        {
            if (!r.AuthControl || (p != null && p.Supervisor))
            {
                return;
            }
            if (p == null)
            {
                throw new BridgeException(403, "no_permission", "取不到操作员的权限");
            }
            string id = FunctionId(r, v);
            if (id == null)
            {
                throw new BridgeException(403, "no_permission", "报表没有登记查询功能权限，只有账套主管可以运行");
            }
            if (!p.HasAny(new string[] { id }))
            {
                throw new BridgeException(403, "no_permission", "没有「" + (r.Name ?? r.Id) + "」的查询权限（U8 功能 " + id + "）");
            }
            if (!ViewAllowed(p, v))
            {
                throw new BridgeException(403, "no_permission", "没有视图「" + (v.Name ?? v.Id) + "」的权限（U8 功能 " + ViewAuth(v) + "）");
            }
        }

        internal static string ViewAuth(UapView v)
        {
            return v == null || v.AuthPrefix == null || v.ViewIndex == null ? null : v.AuthPrefix + v.ViewIndex;
        }

        // 视图没有登记功能号时不另查。
        internal static bool ViewAllowed(PermContext p, UapView v)
        {
            string id = ViewAuth(v);
            if (id == null || p.Supervisor || p.HasAny(new string[] { id }))
            {
                return true;
            }
            return v.ViewIndex == "77" && p.HasAny(new string[] { v.AuthPrefix + "01" });
        }

        // 只返回该操作员可见的视图（说明接口用）。
        public static List<UapView> Visible(PermContext p, UapReport r, List<UapView> views)
        {
            if (!r.AuthControl || (p != null && p.Supervisor))
            {
                return views;
            }
            List<UapView> list = new List<UapView>();
            if (p == null)
            {
                return list;
            }
            for (int i = 0; i < views.Count; i++)
            {
                if (ViewAllowed(p, views[i]))
                {
                    list.Add(views[i]);
                }
            }
            return list;
        }

        // 调 U8 字段权限组件：Init(UfDbName, 操作员) 后 GetAuthString(<u8ColAuth cBusObId='视图' cFuncId='N'/>)。
        // 失败时不放行（502），消息不带组件原文（可能含连接串）。
        public static HashSet<string> Denied(object login, string viewId, string user)
        {
            object svc = null;
            try
            {
                svc = ComUtil.Create(ColAuthProgId);
                if (svc == null)
                {
                    throw new BridgeException(503, "com_unavailable", "U8 字段权限组件未注册");
                }
                string db = Values.Text(ComUtil.Get(login, "UfDbName"));
                ComUtil.Call(svc, "Init", new object[] { db, user });
                object text = ComUtil.Call(svc, "GetAuthString", new object[] { Request(viewId) });
                return Parse(Values.Text(text));
            }
            catch (BridgeException)
            {
                throw;
            }
            catch (Exception)
            {
                throw new BridgeException(502, "report_failed", "读取字段权限失败");
            }
            finally
            {
                ComUtil.Final(svc);
            }
        }

        internal static string Request(string viewId)
        {
            string id = (viewId ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
                .Replace("'", "&apos;").Replace("\"", "&quot;");
            return "<u8ColAuth cBusObId='" + id + "' cFuncId='N'/>";
        }

        // U8 的写法：逗号分隔的不可见列名，比较不分大小写、去首尾空白。
        internal static HashSet<string> Parse(string text)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] parts = (text ?? "").Split(',');
            for (int i = 0; i < parts.Length; i++)
            {
                string name = parts[i].Trim();
                if (name.Length > 0)
                {
                    set.Add(name);
                }
            }
            return set;
        }

        // 去掉不可见的列；返回被去掉的列名（按结果表顺序）。
        internal static List<string> Apply(List<UapColumn> cols, HashSet<string> denied)
        {
            List<string> gone = new List<string>();
            if (denied == null || denied.Count == 0)
            {
                return gone;
            }
            for (int i = cols.Count - 1; i >= 0; i--)
            {
                if (denied.Contains(cols[i].Name))
                {
                    gone.Insert(0, cols[i].Name);
                    cols.RemoveAt(i);
                }
            }
            return gone;
        }
    }
}
