using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // POST /u8co/v1/meta/parity_profile 的解析参数。
    internal sealed class ParityProfileAsk
    {
        public ProfileRouteSpec Spec;
        public string DateFrom;
        public string DateTo;
        public int[] ExcludeIds;
    }

    // POST /u8co/v1/meta/parity_profile：在服务器端按 SQL 统计窗口内手工单据的复制列关系计数并分类，生成单据画像 JSON。
    // 纯 SQL 读路由（进读线程池 RouteClass），允许只读账套，权限随目标单据类型（voucher:dispatch / voucher:sale_invoice）。
    internal static class SaleParityProfileRoute
    {
        internal const string Path = "/u8co/v1/meta/parity_profile";
        internal const string Action = "meta_parity_profile";
        internal const string Sub = "SA";
        internal const int MaxExcludeIds = 5000;
        internal static readonly string[] Spec = new string[] { Path, "route", "date_from", "date_to", "exclude_ids" };

        public static ApiResult Run(WorkContext ctx)
        {
            if (ctx == null || ctx.Item == null || ctx.Item.Body == null)
            {
                throw new BridgeException(500, "internal", "查询请求缺少请求体");
            }
            ParityProfileAsk ask = Parse(ctx.Item.Body);
            CoRows.Note(ctx.Item, "单据画像 " + ask.Spec.Route + " " + ask.DateFrom + ".." + ask.DateTo);
            ParityProfile profile = SaleParityProfileSql.Build(ctx.Conn, ask);
            return ApiResult.Ok(profile.ToMap());
        }

        // PermRegistry 规则键：按 route 映射到对应单据的读权限。
        internal static string RuleKey(Dictionary<string, object> body)
        {
            string route = Requests.Field(body, "route") as string;
            ProfileRouteSpec spec = SaleParityProfile.SpecFor(route);
            return spec == null ? null : "voucher:" + spec.TargetKind;
        }

        // 纯请求校验（登录前与 --selftest 共用）。
        internal static ParityProfileAsk Parse(Dictionary<string, object> body)
        {
            if (body == null)
            {
                throw BridgeException.BadField("route", "缺少字段 route");
            }
            string route = body.ContainsKey("route") ? body["route"] as string : null;
            ProfileRouteSpec spec = SaleParityProfile.SpecFor(route);
            if (spec == null)
            {
                throw BridgeException.BadField("route", "route 必须是 dispatch_from_order 或 invoice_from_dispatch");
            }
            string from = NeedDate(body, "date_from");
            string to = NeedDate(body, "date_to");
            if (string.CompareOrdinal(from, to) > 0)
            {
                throw BridgeException.BadField("date_from", "date_from 不能晚于 date_to");
            }
            ParityProfileAsk ask = new ParityProfileAsk();
            ask.Spec = spec;
            ask.DateFrom = from;
            ask.DateTo = to;
            ask.ExcludeIds = ParseExcludeIds(body);
            return ask;
        }

        static string NeedDate(Dictionary<string, object> body, string key)
        {
            object raw;
            string text = body.TryGetValue(key, out raw) ? raw as string : null;
            if (string.IsNullOrEmpty(text))
            {
                throw BridgeException.BadField(key, "缺少日期字段 " + key);
            }
            text = text.Trim();
            DateTime parsed;
            if (!DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
            {
                throw BridgeException.BadField(key, key + " 必须是 yyyy-MM-dd 日期");
            }
            return text;
        }

        static int[] ParseExcludeIds(Dictionary<string, object> body)
        {
            object raw;
            if (!body.TryGetValue("exclude_ids", out raw) || raw == null)
            {
                return new int[0];
            }
            IList list = raw as IList;
            if (list == null || raw is string)
            {
                throw BridgeException.BadField("exclude_ids", "exclude_ids 必须是整数数组");
            }
            if (list.Count > MaxExcludeIds)
            {
                throw BridgeException.BadField("exclude_ids", "exclude_ids 最多 " + MaxExcludeIds + " 个");
            }
            List<int> ids = new List<int>(list.Count);
            HashSet<int> seen = new HashSet<int>();
            for (int i = 0; i < list.Count; i++)
            {
                int id = OneId(list[i], FieldPath.Item("exclude_ids", i));
                if (seen.Add(id))
                {
                    ids.Add(id);
                }
            }
            return ids.ToArray();
        }

        static int OneId(object value, string at)
        {
            long num = value is int ? (int)value : value is long ? (long)value : long.MinValue;
            if (num == long.MinValue)
            {
                throw BridgeException.BadField(at, "exclude_ids 每项必须是整数");
            }
            if (num < 1 || num > int.MaxValue)
            {
                throw BridgeException.BadField(at, "单据 id 无效");
            }
            return (int)num;
        }
    }
}
