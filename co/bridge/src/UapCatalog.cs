using System;
using System.Collections.Generic;

namespace U8Co
{
    // 一张报表运行前要的元数据：报表、视图（已按权限筛过）、选中的视图、过滤项（枚举已补全）。
    internal sealed class UapSpec
    {
        public UapReport Report;
        public List<UapView> Views;
        public UapView View;
        public List<UapFilterItem> Items;
    }

    // reports/uap/catalog、reports/uap/describe：只读 UFMeta 与账套库的元数据。目录跑在读线程池（只用 ctx.Conn 和权限快照）；
    // 说明在写线程池，用登录对象调 U8 字段权限组件去掉不可见列。
    internal static class UapCatalog
    {
        // Dispatch 路由表：目录、说明（只读 SQL）与执行 U8 报表组件（UapRun）。
        internal static void AddRoutes(Dictionary<string, Handler> map)
        {
            map.Add(UapReq.CatalogPath, Catalog);
            map.Add(UapReq.DescribePath, Describe);
            map.Add(UapReq.RunPath, UapRun.Run);
        }

        public static ApiResult Catalog(WorkContext ctx)
        {
            UapArgs a = UapReq.Parse(UapReq.CatalogName, ctx.Item.Body);
            string after = a.After == null ? "" : Reports.Uncursor(a.After, 1)[0];
            List<UapReport> rows = UapMeta.Catalog(ctx.Conn, ctx.Item.Acc, a, after);
            bool more = rows.Count > a.Limit;
            List<object> items = new List<object>();
            for (int i = 0; i < rows.Count && i < a.Limit; i++)
            {
                Dictionary<string, object> item = ReportJson(rows[i], true);
                item["has_class"] = rows[i].ClassName != null;
                item["runnable"] = Runnable(rows[i]);
                items.Add(item);
            }
            Dictionary<string, object> body = Reports.Body();
            body["items"] = items;
            body["next"] = more ? Reports.Cursor(rows[a.Limit - 1].Id) : null;
            CoRows.Note(ctx.Item, "uap_catalog=" + items.Count);
            return ApiResult.Ok(body);
        }

        // 有组件、是 COM 组件（ProgID，不是「类型, 程序集」）、有过滤定义。
        internal static bool Runnable(UapReport r)
        {
            return r.ClassName != null && r.ClassName.IndexOf(',') < 0 && r.FilterId != null;
        }

        public static ApiResult Describe(WorkContext ctx)
        {
            UapArgs a = UapReq.Parse(UapReq.DescribeName, ctx.Item.Body);
            UapSpec spec = Load(ctx, a);
            Dictionary<string, object> body = Reports.Body();
            Dictionary<string, object> report = ReportJson(spec.Report, false);
            report["function_id"] = UapAuth.FunctionId(spec.Report, spec.View);
            body["report"] = report;
            body["filters"] = FiltersJson(spec.Items);
            body["views"] = ViewsJson(spec.Views);
            List<UapColumn> cols = CaptionColumns(UapMeta.Captions(ctx.Conn, ctx.Item.Acc, spec.View.Id));
            // 字段权限同 run：U8 字段权限组件给出的不可见列不出现在说明里。
            List<string> masked = UapAuth.Apply(cols, UapAuth.Denied(ctx.Session.Login, spec.View.Id, ctx.Item.Operator));
            body["columns"] = ColumnsJson(cols);
            if (masked.Count > 0)
            {
                body[PermMask.Key] = new List<object>(masked.ToArray());
            }
            CoRows.Note(ctx.Item, "uap_report=" + spec.Report.Id);
            return ApiResult.Ok(body);
        }

        // 报表、可见视图、选中视图、功能权限、过滤项。describe 与 run（第一页）共用。
        internal static UapSpec Load(WorkContext ctx, UapArgs a)
        {
            UapSpec s = new UapSpec();
            s.Report = UapMeta.Find(ctx.Conn, ctx.Item.Acc, a.Report);
            PermContext p = PermCheck.Of(ctx);
            List<UapView> all = UapMeta.Views(ctx.Conn, ctx.Item.Acc, s.Report.Id, ctx.Item.Operator);
            s.Views = UapAuth.Visible(p, s.Report, all);
            s.View = ChooseView(all, s.Views, a.View);
            UapAuth.Require(p, s.Report, s.View);
            if (s.Report.FilterId == null)
            {
                s.Items = new List<UapFilterItem>();
                return s;
            }
            string xml = UapMeta.FilterXml(ctx.Conn, ctx.Item.Acc, s.Report.FilterId);
            if (xml == null)
            {
                throw new BridgeException(422, "report_not_runnable", "报表的过滤定义不存在");
            }
            s.Items = UapFilterXml.Parse(xml, UapMeta.LangXml(ctx.Conn, ctx.Item.Acc, s.Report.FilterId));
            FillEnums(ctx.Conn, s.Items);
            return s;
        }

        // 指定了视图：在全部视图里找（无权的由 Require 回 403）。没指定：在有权的视图里取缺省（有权视图里没有缺省时取第一个），
        // 一个有权的都没有时按全部视图的缺省，由 Require 回 403。
        internal static UapView ChooseView(List<UapView> all, List<UapView> visible, string wanted)
        {
            if (wanted != null || visible.Count == 0)
            {
                return UapMeta.PickView(all, wanted);
            }
            for (int i = 0; i < visible.Count; i++)
            {
                if (visible[i].Default)
                {
                    return visible[i];
                }
            }
            return visible[0];
        }

        static void FillEnums(object conn, List<UapFilterItem> items)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].EnumType == null)
                {
                    continue;
                }
                List<string[]> rows = UapMeta.EnumRows(conn, items[i].EnumType);
                items[i].Options = rows.Count == 0 ? null : rows;
            }
        }

        internal static Dictionary<string, object> ReportJson(UapReport r, bool withAuth)
        {
            Dictionary<string, object> m = new Dictionary<string, object>();
            m["id"] = r.Id;
            m["menu"] = r.Menu;
            m["sub"] = r.Sub;
            m["name"] = r.Name;
            m["class_name"] = r.ClassName;
            m["readonly_verified"] = r.ClassName != null && UapConfig.Verified(r.ClassName);
            if (withAuth)
            {
                m["function_id"] = UapAuth.FunctionId(r, null);
            }
            return m;
        }

        internal static List<object> FiltersJson(List<UapFilterItem> items)
        {
            List<object> list = new List<object>();
            for (int i = 0; i < items.Count; i++)
            {
                UapFilterItem it = items[i];
                Dictionary<string, object> m = new Dictionary<string, object>();
                m["name"] = it.Name;
                m["caption"] = it.Caption;
                m["type"] = it.Type;
                m["ref_type"] = it.RefType;
                m["range"] = it.Range;
                m["required"] = it.Required;
                m["default"] = it.Default;
                m["multi"] = it.Multi;
                m["options"] = OptionsJson(it.Options);
                list.Add(m);
            }
            return list;
        }

        static List<object> OptionsJson(List<string[]> options)
        {
            if (options == null)
            {
                return null;
            }
            List<object> list = new List<object>();
            for (int i = 0; i < options.Count; i++)
            {
                Dictionary<string, object> m = new Dictionary<string, object>();
                m["value"] = options[i][0];
                m["label"] = options[i][1];
                list.Add(m);
            }
            return list;
        }

        static List<object> ViewsJson(List<UapView> views)
        {
            List<object> list = new List<object>();
            for (int i = 0; i < views.Count; i++)
            {
                Dictionary<string, object> m = new Dictionary<string, object>();
                m["id"] = views[i].Id;
                m["name"] = views[i].Name;
                m["default"] = views[i].Default;
                list.Add(m);
            }
            return list;
        }

        // 说明里的列来自 U8 的列字典（视图），类型要运行后才知道，这里为 null。同名列只取第一条。
        internal static List<UapColumn> CaptionColumns(List<string[]> captions)
        {
            List<UapColumn> cols = new List<UapColumn>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < captions.Count; i++)
            {
                if (seen.Add(captions[i][0]))
                {
                    UapColumn c = new UapColumn();
                    c.Name = captions[i][0];
                    c.Caption = captions[i][1];
                    cols.Add(c);
                }
            }
            return cols;
        }

        static List<object> ColumnsJson(List<UapColumn> cols)
        {
            List<object> list = new List<object>();
            for (int i = 0; i < cols.Count; i++)
            {
                Dictionary<string, object> m = new Dictionary<string, object>();
                m["name"] = cols[i].Name;
                m["caption"] = cols[i].Caption;
                m["type"] = null;
                list.Add(m);
            }
            return list;
        }
    }
}
