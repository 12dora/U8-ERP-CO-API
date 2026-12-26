using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 写入策略 sameMonth（跨月检查）：登录之后、处理函数之前（DispatchMore.Try 最先调用，所有写路由含旁路由、应收审核都经过）。
    // U8 的应收、存货期间按审核、记账时的登录日期取，登录日期（请求 date）与单据日期不在同一个月时按规则 warn 或 block。
    // 单据日期：请求体 head 里的表头日期（没给不判断，U8 用登录日期；给了但不是日期 400）；新增、生单之外的操作另按主键读
    // 表头里存的日期（表、列来自 ListKinds），两个都要与登录日期同月（修改把日期改到别的月也拦；销售出库单带新日期时只比新日期，见 MovesDate）。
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
        // 销售出库单复合修改连带的写入（ImpliedAsk）。
        public bool Joint;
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
            string login = DocMonthDates.Day(item.Date);
            if (info == null || login == null)
            {
                return;
            }
            foreach (DocMonthAsk ask in AsksOf(info, item))
            {
                One(ctx, rules, ask, item.Body, login);
            }
            // 复合写入连带的写入（销售出库单复合修改、取消制单带 with_arap_unverify 的应收 / 应付弃审）各按自己的 type、op 再判一次。
            foreach (KeyValuePair<WriteRequestInfo, Dictionary<string, object>> one in WriteImplied.Of(info, item.Body))
            {
                One(ctx, rules, ImpliedAsk(one.Key, one.Value), one.Value, login);
            }
        }

        // 处理函数在事务里锁住连带删除的单据之后、清理和删除之前调用：按这批主键（类型 type、操作 op）判断。
        // 哪些单据会被连带删除要锁住才能确定，所以不在 Check 里判断（删除限额领料单，StockCo.LimitDelete）。
        internal static void Locked(WorkContext ctx, string type, string op, List<int> ids)
        {
            SameMonthPolicy rules = Rules();
            string login = DocMonthDates.Day(ctx.Item.Date);
            if (rules == null || login == null || ids.Count == 0)
            {
                return;
            }
            DocMonthAsk ask = new DocMonthAsk();
            ask.Type = type;
            ask.Op = op;
            ask.Ids = ids;
            One(ctx, rules, ask, new Dictionary<string, object>(), login);
        }

        static void One(WorkContext ctx, SameMonthPolicy rules, DocMonthAsk ask, Dictionary<string, object> body, string login)
        {
            WorkItem item = ctx.Item;
            string mode = ask == null ? "off" : rules.Mode(item.Acc, ask.Type, ask.Op);
            if (mode == "off")
            {
                return;
            }
            string head = DocMonthDates.HeadDate(body, ask.Type);
            bool moves = MovesDate(ask, head) && (ask.Type == "dispatch" || FromDispatch(ctx.Conn, ask));
            List<KeyValuePair<int, string>> docs = moves ? new List<KeyValuePair<int, string>>() : Docs(ctx, ask);
            Dictionary<string, object> hit = FirstOutside(ask, docs, head, login);
            if (hit != null)
            {
                Apply(item, mode, hit);
            }
        }

        // 纯判断（自检覆盖），调用处另要求出库单来源为发货单（FromDispatch）。销售出库单修改带新日期（及连带的弃审、审核）：同一事务里存的日期换成新日期、审核日期是登录日期，只比新日期与登录日期，
        // 不再看存的旧日期（调用方按新日期登录把出库单挪到别的月时不拦；按旧日期登录、改到别的月仍拦）。复合修改连带的发货单变更带
        // dispatch.ddate 时同理只比发货单新日期（原、新日期所在月份的销售管理结账由 StockEditSrc.TakeDispatchDate 查）。其他照旧两个都比。
        internal static bool MovesDate(DocMonthAsk ask, string head)
        {
            if (ask == null || head == null)
            {
                return false;
            }
            if (ask.Type == "dispatch")
            {
                return ask.Joint && ask.Op == VoucherChange.Op;
            }
            return ask.Type == "sale_out" && ask.Op != "create" && ask.Op != "generate";
        }

        // 只放宽来源为发货单的出库单（改日期走 StockEditSrc.TakeDate，原、新月份的库存结账都查过）；来源库存的照旧两个都比。
        static bool FromDispatch(object conn, DocMonthAsk ask)
        {
            if (ask.Ids.Count != 1)
            {
                return false;
            }
            string src = Rows.Scalar(conn, "select cSource from rdrecord32 where ID=?", new object[] { ask.Ids[0] });
            return src != null && src.Trim() == "发货单";
        }

        // 连带写入的单据：请求体的 id（发货单变更是 dispatch.id，出库单审核是出库单本身），或取消制单连带弃审的 pz_id
        // （按凭证来源发票查日期）；连带的发货单变更带 dispatch.ddate 时请求体另有 head {ddate}（SaleOutJointImplied）。
        internal static DocMonthAsk ImpliedAsk(WriteRequestInfo info, Dictionary<string, object> body)
        {
            if (DocMonthDates.Meta(info.Type) == null)
            {
                return null;
            }
            DocMonthAsk ask = new DocMonthAsk();
            ask.Type = info.Type;
            ask.Op = info.Op;
            ask.Joint = true;
            int id = CoRows.AsId(Requests.Field(body, "id"));
            if (id > 0)
            {
                ask.Ids.Add(id);
            }
            else
            {
                string pz = Requests.Field(body, "pz_id") as string;
                if (!string.IsNullOrEmpty(pz))
                {
                    ask.PzId = pz;
                }
            }
            return ask;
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

        // 不连库：制单按每张单据各自的类型分组（兼容同侧混合类型合并制单），凭证重做按请求的 type 与 pz_id，
        // 其余按类型与主键（新增、生单的 id 是来源单据，不读）。
        internal static List<DocMonthAsk> AsksOf(WriteRequestInfo info, WorkItem item)
        {
            List<DocMonthAsk> list = new List<DocMonthAsk>();
            if (info.Path == Requests.ArapVoucherPath)
            {
                VoucherAsk voucher = ArapVoucherReq.Parse(item.Body);
                Dictionary<string, DocMonthAsk> byKind = new Dictionary<string, DocMonthAsk>(StringComparer.Ordinal);
                foreach (VoucherDocRef one in voucher.Refs)
                {
                    DocMonthAsk group;
                    if (!byKind.TryGetValue(one.Kind, out group))
                    {
                        group = new DocMonthAsk();
                        group.Op = info.Op;
                        group.Type = one.Kind;
                        byKind[one.Kind] = group;
                        list.Add(group);
                    }
                    group.Ids.Add(one.Id);
                }
                return list;
            }
            if (info.Path == Requests.ArapVoucherRedoPath)
            {
                VoucherRedoAsk redo = ArapVoucherRedoReq.Parse(item.Body);
                DocMonthAsk ask = new DocMonthAsk();
                ask.Op = info.Op;
                ask.Type = redo.Kind;
                ask.PzId = redo.PzId;
                list.Add(ask);
                return list;
            }
            if (DocMonthDates.Meta(info.Type) == null)
            {
                return list;
            }
            DocMonthAsk plain = new DocMonthAsk();
            plain.Op = info.Op;
            plain.Type = info.Type;
            if (info.Op != "create" && info.Op != "generate" && item.HasId)
            {
                plain.Ids.Add(item.Id);
            }
            list.Add(plain);
            return list;
        }

        // 单项兼容入口（供只测单类型的自检调用）。
        internal static DocMonthAsk AskOf(WriteRequestInfo info, WorkItem item)
        {
            List<DocMonthAsk> asks = AsksOf(info, item);
            return asks.Count > 0 ? asks[0] : null;
        }

        static List<KeyValuePair<int, string>> Docs(WorkContext ctx, DocMonthAsk ask)
        {
            if (ask.PzId != null)
            {
                return DocMonthDates.VoucherSources(ctx.Conn, ask.Type, ask.PzId);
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
