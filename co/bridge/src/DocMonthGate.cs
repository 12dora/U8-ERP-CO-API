using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 写入策略 sameMonth（跨月检查）：登录之后、处理函数之前（DispatchMore.Try 最先调用，所有写路由含旁路由、应收审核都经过）。
    // U8 的应收、存货期间按审核、记账时的登录日期取，登录日期（请求 date）与单据日期不在同一个月时按规则 warn 或 block。
    // 单据日期：请求体 head 里的表头日期（没给不判断，U8 用登录日期；给了但不是日期 400）；新增、生单之外的操作另按主键读
    // 表头里存的日期（表、列来自 ListKinds），两个都要与登录日期同月（修改把日期改到别的月也拦）。
    // 制单 arap/voucher 按来源单据的类型、op voucher 判断每张单据；凭证重做 arap/voucher/redo 按凭证引用的销售发票、op voucher_redo。
    // 核销不是单据类型，不判断。block：409 cross_month（预演同样拒绝；4xx 不占幂等键、放掉台账 claimed）；
    // warn：照常执行，审计行 policy 记 cross_month_warn，另记一条审计事件。策略关闭或没有 sameMonth 段时什么都不做。
    // 要判断的单据：策略看到的 type、op，以及已有单据的来源（主键列表，或凭证重做的凭证号）。
    internal sealed class DocMonthAsk
    {
        public string Type;
        public string Op;
        public List<int> Ids = new List<int>();
        public string PzId;
    }

    internal static class DocMonthGate
    {
        public const string Code = "cross_month";
        public const string Message = "登录日期与单据日期不在同一个月";
        public const string WarnPolicy = "cross_month_warn";
        const string Block = "block";

        public static void Check(WorkContext ctx)
        {
            SameMonthPolicy rules = Rules();
            WorkItem item = ctx == null ? null : ctx.Item;
            if (rules == null || item == null)
            {
                return;
            }
            WriteRequestInfo info = item.WriteInfo ?? WriteClass.Of(item);
            DocMonthAsk ask = info == null ? null : AskOf(info, item);
            string login = DocMonthDates.Day(item.Date);
            if (ask == null || login == null)
            {
                return;
            }
            string mode = rules.Mode(item.Acc, ask.Type, ask.Op);
            if (mode == "off")
            {
                return;
            }
            string head = DocMonthDates.HeadDate(item.Body, ask.Type);
            Dictionary<string, object> hit = FirstOutside(ask, Docs(ctx, ask), head, login);
            if (hit != null)
            {
                Apply(item, mode, hit);
            }
        }

        static SameMonthPolicy Rules()
        {
            if (WritePolicy.State == "off")
            {
                return null;
            }
            WritePolicySnapshot snap = WritePolicy.Current;
            return snap == null ? null : snap.SameMonth;
        }

        // 不连库：制单按请求的单据，凭证重做记下凭证号，其余按类型与主键（新增、生单的 id 是来源单据，不读）。
        internal static DocMonthAsk AskOf(WriteRequestInfo info, WorkItem item)
        {
            DocMonthAsk ask = new DocMonthAsk();
            ask.Op = info.Op;
            if (info.Path == Requests.ArapVoucherPath)
            {
                VoucherAsk voucher = ArapVoucherReq.Parse(item.Body);
                ask.Type = voucher.Kind;
                ask.Ids = voucher.Ids;
                return ask;
            }
            if (info.Path == Requests.ArapVoucherRedoPath)
            {
                ask.Type = ArapVoucherRedoReq.Kind;
                ask.PzId = ArapVoucherReq.ParseDrop(item.Body).PzId;
                return ask;
            }
            if (DocMonthDates.Meta(info.Type) == null)
            {
                return null;
            }
            ask.Type = info.Type;
            if (info.Op != "create" && info.Op != "generate" && item.HasId)
            {
                ask.Ids.Add(item.Id);
            }
            return ask;
        }

        static List<KeyValuePair<int, string>> Docs(WorkContext ctx, DocMonthAsk ask)
        {
            if (ask.PzId != null)
            {
                return DocMonthDates.RedoSources(ctx.Conn, ask.PzId);
            }
            List<KeyValuePair<int, string>> docs = new List<KeyValuePair<int, string>>();
            foreach (int id in ask.Ids)
            {
                docs.Add(new KeyValuePair<int, string>(id, DocMonthDates.ById(ctx.Conn, ask.Type, id)));
            }
            return docs;
        }

        // 第一个与登录日期不同月的日期：先看已有单据（存的日期），再看请求体 head 的新日期。
        // detail {type, op, doc_date, login_date}，多张单据时另有 id；都同月为 null。
        internal static Dictionary<string, object> FirstOutside(
            DocMonthAsk ask, List<KeyValuePair<int, string>> docs, string head, string login)
        {
            for (int i = 0; i < docs.Count; i++)
            {
                Dictionary<string, object> hit = Outside(ask, docs[i].Value, login, docs.Count > 1 ? docs[i].Key : -1);
                if (hit != null)
                {
                    return hit;
                }
            }
            return Outside(ask, head, login, -1);
        }

        // id < 0 表示不写 id（单张单据或新增）。
        static Dictionary<string, object> Outside(DocMonthAsk ask, string doc, string login, int id)
        {
            if (doc == null || DocMonthDates.SameMonth(doc, login))
            {
                return null;
            }
            Dictionary<string, object> detail = new Dictionary<string, object>();
            detail["type"] = ask.Type;
            detail["op"] = ask.Op;
            detail["doc_date"] = doc;
            detail["login_date"] = login;
            if (id >= 0)
            {
                detail["id"] = id;
            }
            return detail;
        }

        static void Apply(WorkItem item, string mode, Dictionary<string, object> hit)
        {
            if (mode == Block)
            {
                item.Policy = Code;
                throw Refuse(hit);
            }
            item.Policy = WarnPolicy;
            Dictionary<string, object> fields = new Dictionary<string, object>(hit);
            fields["acc"] = item.Acc ?? "";
            fields["path"] = item.Path ?? "";
            AuditEvent.Write(WarnPolicy, fields);
        }

        internal static BridgeException Refuse(Dictionary<string, object> detail)
        {
            return new BridgeException(409, Code, Message).WithDetail(detail);
        }
    }
}
