using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace U8Co
{
    // arap/voucher 的请求：一张单据（id）或同类型的 2 到 20 张单据（ids，合并制单）生成一张凭证。
    internal sealed class VoucherAsk
    {
        public string Flag;
        public string Kind;
        // 第一张单据的主键；合并制单时是 ids 的第一个。
        public int Id;
        // 全部单据主键，按请求顺序；单张时只有 Id 一个。
        public List<int> Ids = new List<int>();
        // 全部单据引用（{type, id}，允许同侧混合类型合并制单）。
        public List<VoucherDocRef> Refs = new List<VoucherDocRef>();
        public bool Merge;
        // 凭证类别；空串表示按规则选（有银行 / 现金科目的收款单「收」、付款单「付」，其余「转」）。
        public string Sign;
        // 制单日期；空串表示单据日期。
        public string Date;
        // 摘要；空串表示按单据取（往来明细上的摘要，没有就「销售 / 购 / 收 / 付」加往来单位名称）。
        public string Digest;
        // 可选指定的凭证号（1 到 32767）；0 表示由 U8 自动分配下一号。
        public int No;
        // 调用方指定的现金流量项目（科目编码 → 项目编码，ArapCashItems）；没给是空表。
        public CashItemMap CashItems = new CashItemMap();
        // 销售发票收入科目改写（发票表体 AutoID → 科目编码，ArapVoucherIncome）；没给是空表。
        public Dictionary<int, string> Income = new Dictionary<int, string>();
        // 对方分录换到借贷另一方、金额取负的科目（ArapVoucherOpposite）；没给是 null。
        public OppositeSet Opposite;
        // 销售发票按行摘要（发票表体 AutoID → 摘要，ArapVoucherLineDigest）；没给是空表。
        public Dictionary<int, string> LineDigests = new Dictionary<int, string>();
        // 预演时先在同一事务里对未应收（应付）审核的发票做审核登记（ArapVoucherPreAudit），只能和 dry_run 一起用。
        public bool WithVerify;
        // 仅预演可用：强制走 U8 制单引擎（AP_ZD bCheck=true）生成分录，用于与常规路径对照（不写库）。
        public bool UseEngine;
        // 预演里实际模拟了审核的发票主键（原来已审核的不在内）。
        public List<int> Simulated = new List<int>();
        // 凭证重做（arap/voucher/redo）：被重做凭证的外部业务号；往来明细 cPZid 是它的单据照常读（其余已制单的仍拒绝）。制单为空串。
        public string Redo = "";

        // 给了只有桥自己拼分录才认的改写（U8 制单引擎不认），不走引擎。
        public bool BridgeOnly { get { return Income.Count > 0 || Opposite != null; } }

        // 同一请求、另一个摘要（凭证重做按发票各自沿用现在的摘要，ArapVoucherRedoKeep）。其余字段共用。
        public VoucherAsk WithDigest(string digest)
        {
            VoucherAsk copy = (VoucherAsk)MemberwiseClone();
            copy.Digest = digest;
            return copy;
        }
    }

    // arap/voucher/delete 的请求：按凭证的外部业务号（Ar_Detail / Ap_Detail.cPZid = GL_accvouch.coutno_id）取消制单。
    // 可选 type（sale_invoice 须 flag=AR，purchase_invoice 须 flag=AP）：要求凭证只由该类发票原始行生成并返回 sources。
    // 可选 with_arap_unverify（须同时指定 type）：在同一事务里取消制单后对全部来源发票执行应收 / 应付弃审。
    // 可选 ids（同制单的 ids，可以混合类型）：要求凭证恰好由这些单据生成（ArapVoucherDropSet）并返回 sources，不能和 with_arap_unverify 一起用。
    internal sealed class VoucherDropAsk
    {
        public string Flag;
        public string PzId;
        public string Kind = "";
        public List<VoucherDocRef> Refs = new List<VoucherDocRef>();
        public bool WithUnverify;
    }

    // arap/voucher（制单）、arap/voucher/delete（取消制单）在登录前的校验（400）。登录子系统就是 flag（AR / AP）。
    // 制单：flag、type（sale_invoice / purchase_invoice / ar_receipt / ap_payment / ar_bill / ap_bill，另有退款单
    // ar_refund / ap_refund，须与 flag 同侧）、
    // id（单据主键），可选 sign、voucher_date、digest、cash_items（ArapCashItems）、income_accounts（ArapVoucherIncome，只收销售发票）、
    // opposite_accounts（ArapVoucherOpposite，只收发票和应收应付单）、
    // line_digests（ArapVoucherLineDigest，只收销售发票）、
    // with_arap_verify（ArapVoucherPreAudit，只收发票，只能和 dry_run 一起用）。请求里的 date 是登录日期（公共字段），制单日期另用 voucher_date。
    // 合并制单：ids = [{type, id}, …] 代替 id（两者只能给一个），2 到 20 张、同侧（可混合类型）、顶层 type 须在其中、不重复。
    internal static class ArapVoucherReq
    {
        public const string Action = "arap_voucher";
        public const string DropAction = "arap_voucher_delete";
        public const int DigestMax = 120;
        public const int MergeMax = 20;
        public const string UseEngineField = "use_engine";
        internal static readonly string[] DropKinds = ArapAuditSpec.Kinds;
        static readonly Regex PzId = new Regex("^(AR|AP)[0-9]{1,20}\\z", RegexOptions.CultureInvariant);

        // 能制单的单据类型，应收、应付各一组；待制单清单 reports/arap_pending_vouchers 取同一份名单。
        internal static readonly string[] ArKinds = new string[] { "sale_invoice", "ar_receipt", "ar_bill", "ar_refund" };
        internal static readonly string[] ApKinds = new string[] { "purchase_invoice", "ap_payment", "ap_bill", "ap_refund" };

        // 单据类型 → AR / AP；不支持制单的返回 null。
        public static string FlagOf(string kind)
        {
            if (Array.IndexOf(ArKinds, kind) >= 0)
            {
                return "AR";
            }
            return Array.IndexOf(ApKinds, kind) >= 0 ? "AP" : null;
        }

        // meta 的 ops.arap_voucher。
        public static bool Handles(VoucherKind kind)
        {
            return kind != null && FlagOf(kind.Name) != null;
        }

        public static VoucherAsk Parse(Dictionary<string, object> body)
        {
            VoucherAsk ask = new VoucherAsk();
            ask.Flag = Flag(body);
            string topKind = Requests.Field(body, "type") as string;
            object ids = Requests.Field(body, "ids");
            if (ids != null)
            {
                ParseMerged(body, ask, topKind, ids);
            }
            else
            {
                ParseSingle(body, ask, topKind);
            }
            ask.Id = ask.Ids[0];
            object sign = Requests.Field(body, "sign");
            ask.Sign = sign == null ? "" : GlReq.SignText(sign, "sign");
            ask.Date = GlReq.OptDate(Requests.Field(body, "voucher_date"), "voucher_date");
            ask.Digest = Digest(Requests.Field(body, "digest"));
            object no = Requests.Field(body, "no");
            ask.No = no == null ? 0 : GlReq.IntIn(no, "no", 1, short.MaxValue);
            ask.CashItems = ArapCashItems.Parse(Requests.Field(body, "cash_items"));
            ask.Income = ArapVoucherIncome.Parse(Requests.Field(body, ArapVoucherIncome.Field), ask.Kind, ask.Refs);
            ask.Opposite = ArapVoucherOpposite.Parse(Requests.Field(body, ArapVoucherOpposite.Field), ask.Refs);
            ask.LineDigests = ArapVoucherLineDigest.Parse(Requests.Field(body, ArapVoucherLineDigest.Field), ask.Kind, ask.Refs);
            ask.WithVerify = ArapVoucherPreAudit.Parse(Requests.Field(body, ArapVoucherPreAudit.Field), ask.Kind, ask.Refs);
            ask.UseEngine = ParseUseEngine(Requests.Field(body, UseEngineField), ask);
            return ask;
        }

        static bool ParseUseEngine(object raw, VoucherAsk ask)
        {
            if (raw == null)
            {
                return false;
            }
            if (!(raw is bool))
            {
                throw Bad("use_engine 只能是 true 或 false", UseEngineField);
            }
            bool on = (bool)raw;
            if (on && ask.WithVerify)
            {
                throw Bad("use_engine 不能与 with_arap_verify 同时使用", UseEngineField);
            }
            if (on && ask.BridgeOnly)
            {
                throw Bad("use_engine 不能与 income_accounts、opposite_accounts 同时使用", UseEngineField);
            }
            return on;
        }

        // ids 是否混合了多种单据类型（不同单据表的行主键可能相同，income_accounts / line_digests 据此限制）。
        internal static bool MixedKinds(List<VoucherDocRef> refs)
        {
            if (refs == null || refs.Count < 2)
            {
                return false;
            }
            string first = refs[0].Kind;
            for (int i = 1; i < refs.Count; i++)
            {
                if (refs[i].Kind != first)
                {
                    return true;
                }
            }
            return false;
        }

        static void ParseSingle(Dictionary<string, object> body, VoucherAsk ask, string kind)
        {
            CheckKind(kind, ask.Flag, "type");
            ask.Kind = kind;
            int id = Id(Requests.Field(body, "id"), "id");
            ask.Ids.Add(id);
            VoucherDocRef one = new VoucherDocRef();
            one.Kind = kind;
            one.Id = id;
            ask.Refs.Add(one);
        }

        static void ParseMerged(Dictionary<string, object> body, VoucherAsk ask, string topKind, object ids)
        {
            if (body.ContainsKey("id"))
            {
                throw Bad("id 与 ids 只能给一个（一张单据用 id，合并制单用 ids）", "ids");
            }
            ask.Refs = MergedRefs(ids, topKind, ask.Flag);
            ask.Kind = topKind ?? ask.Refs[0].Kind;
            foreach (VoucherDocRef one in ask.Refs)
            {
                ask.Ids.Add(one.Id);
            }
            ask.Merge = true;
        }

        // ids 的单据引用；顶层 type 给了就须与 flag 同侧且出现在 ids 中（制单、取消制单共用）。
        static List<VoucherDocRef> MergedRefs(object ids, string topKind, string flag)
        {
            if (topKind != null)
            {
                CheckKind(topKind, flag, "type");
            }
            List<VoucherDocRef> refs = Refs(ids, flag);
            if (topKind != null && !HasKind(refs, topKind))
            {
                throw Bad("合并制单的顶层 type 须出现在 ids 中", "type");
            }
            return refs;
        }

        internal static bool HasKind(List<VoucherDocRef> refs, string kind)
        {
            foreach (VoucherDocRef one in refs)
            {
                if (one.Kind == kind)
                {
                    return true;
                }
            }
            return false;
        }

        static void CheckKind(string kind, string flag, string field)
        {
            string side = FlagOf(kind);
            if (side == null)
            {
                throw Bad("type 只能是 sale_invoice、purchase_invoice、ar_receipt、ap_payment、ar_bill、ap_bill、ar_refund、ap_refund", field);
            }
            if (side != flag)
            {
                throw Bad("type 与 flag 不一致（应收 AR：sale_invoice、ar_receipt、ar_bill、ar_refund；应付 AP：purchase_invoice、ap_payment、ap_bill、ap_refund）",
                    field);
            }
        }

        public static VoucherDropAsk ParseDrop(Dictionary<string, object> body)
        {
            VoucherDropAsk ask = ParseDropTarget(body);
            object ids = Requests.Field(body, "ids");
            if (ids != null)
            {
                string topKind = DropTopKind(body);
                ask.Refs = MergedRefs(ids, topKind, ask.Flag);
                ask.Kind = topKind ?? ask.Refs[0].Kind;
                if (DropWithUnverify(Requests.Field(body, ArapVoucherDrop.WithUnverifyField), ask.Kind))
                {
                    throw Bad("with_arap_unverify 不能与 ids 同时使用", ArapVoucherDrop.WithUnverifyField);
                }
                return ask;
            }
            ask.Kind = DropKind(Requests.Field(body, "type"), ask.Flag);
            ask.WithUnverify = DropWithUnverify(Requests.Field(body, ArapVoucherDrop.WithUnverifyField), ask.Kind);
            return ask;
        }

        // 取消制单带 ids 时的顶层 type：省略或 null 为 null，给了必须是字符串。
        static string DropTopKind(Dictionary<string, object> body)
        {
            object raw = Requests.Field(body, "type");
            if (raw != null && !(raw is string))
            {
                throw Bad("type 必须是字符串", "type");
            }
            return raw as string;
        }

        // 只校验 flag 与 pz_id（取消制单、凭证重做共用）；type、with_arap_unverify 另校。
        internal static VoucherDropAsk ParseDropTarget(Dictionary<string, object> body)
        {
            VoucherDropAsk ask = new VoucherDropAsk();
            ask.Flag = Flag(body);
            string no = Requests.Field(body, "pz_id") as string;
            if (no == null || !PzId.IsMatch(no))
            {
                throw Bad("pz_id 必须是 AR 或 AP 后接数字的凭证外部业务号（如 AR0000000004727）", "pz_id");
            }
            if (no.Substring(0, 2) != ask.Flag)
            {
                throw Bad("pz_id 与 flag 不一致（AR 开头是应收、AP 开头是应付）", "pz_id");
            }
            ask.PzId = no;
            return ask;
        }

        // 取消制单可选 type：只收 sale_invoice（flag=AR）或 purchase_invoice（flag=AP）；缺省或 null 为空串。
        static string DropKind(object raw, string flag)
        {
            if (raw == null)
            {
                return "";
            }
            string kind = raw as string;
            if (kind == null || Array.IndexOf(DropKinds, kind) < 0)
            {
                throw Bad("type 只能是 sale_invoice 或 purchase_invoice", "type");
            }
            if (FlagOf(kind) != flag)
            {
                throw Bad("type 与 flag 不一致（sale_invoice 须为 AR，purchase_invoice 须为 AP）", "type");
            }
            return kind;
        }

        // 取消制单可选 with_arap_unverify：缺省或 null 为 false；必须是布尔；为 true 时必须同时给 type。
        static bool DropWithUnverify(object raw, string kind)
        {
            if (raw == null)
            {
                return false;
            }
            if (!(raw is bool))
            {
                throw Bad("with_arap_unverify 只能是 true 或 false", ArapVoucherDrop.WithUnverifyField);
            }
            bool on = (bool)raw;
            if (on && kind.Length == 0)
            {
                throw Bad("with_arap_unverify 必须同时指定 type（sale_invoice 或 purchase_invoice）", ArapVoucherDrop.WithUnverifyField);
            }
            return on;
        }

        // 制单：单据键 "<type>:<id>"、新凭证编号 "new:gl"（GlLocks.New，与总账新增同一个键）、
        // "arap:voucher:<AR|AP>"。取消制单：凭证和单据入队前查不到，只锁 "arap:voucher:<AR|AP>"。请求体不合法时（登录前已 400）返回空。
        public static string[] LockKeys(Dictionary<string, object> body, bool drop)
        {
            try
            {
                if (drop)
                {
                    return new string[] { "arap:voucher:" + ParseDrop(body).Flag };
                }
                VoucherAsk ask = Parse(body);
                List<string> keys = new List<string>();
                foreach (VoucherDocRef one in ask.Refs)
                {
                    keys.Add(one.Kind + ":" + one.Id.ToString(CultureInfo.InvariantCulture));
                }
                keys.Add(GlLocks.New);
                keys.Add("arap:voucher:" + ask.Flag);
                return keys.ToArray();
            }
            catch (BridgeException)
            {
                return new string[0];
            }
        }

        static string Flag(Dictionary<string, object> body)
        {
            string flag = Requests.Field(body, "flag") as string;
            if (flag != "AR" && flag != "AP")
            {
                throw Bad("flag 只能是 AR 或 AP", "flag");
            }
            return flag;
        }

        // 合并制单的请求带 ids（不是 JSON null）。公共校验据此不要求顶层 id。
        public static bool Merging(Dictionary<string, object> body)
        {
            return body != null && Requests.Field(body, "ids") != null;
        }

        // ids：JSON 数组，元素 {type, id}，2 到 MergeMax 个，同侧（允许不同类型混合合并），(type, id) 不重复。
        internal static List<VoucherDocRef> Refs(object value, string flag)
        {
            IList list = value as IList;
            if (list == null)
            {
                throw Bad("ids 必须是 JSON 数组", "ids");
            }
            if (list.Count < 2 || list.Count > MergeMax)
            {
                throw Bad("ids 必须是 2 到 " + MergeMax.ToString(CultureInfo.InvariantCulture) + " 张单据（一张单据请用 id）", "ids");
            }
            List<VoucherDocRef> refs = new List<VoucherDocRef>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < list.Count; i++)
            {
                string at = FieldPath.Item("ids", i);
                VoucherDocRef one = OneRef(list[i], flag, at);
                string key = one.Kind + ":" + one.Id.ToString(CultureInfo.InvariantCulture);
                if (!seen.Add(key))
                {
                    throw Bad("ids 有重复的单据", at);
                }
                refs.Add(one);
            }
            return refs;
        }

        static VoucherDocRef OneRef(object value, string flag, string at)
        {
            Dictionary<string, object> one = value as Dictionary<string, object>;
            if (one == null || one.Count != 2 || !one.ContainsKey("type") || !one.ContainsKey("id"))
            {
                throw Bad("ids 的每一项必须是 {type, id}", at);
            }
            string kind = Requests.Field(one, "type") as string;
            CheckKind(kind, flag, FieldPath.Join(at, "type"));
            VoucherDocRef item = new VoucherDocRef();
            item.Kind = kind;
            item.Id = Id(Requests.Field(one, "id"), FieldPath.Join(at, "id"));
            return item;
        }

        static int Id(object value, string field)
        {
            long number;
            if (value is int)
            {
                number = (int)value;
            }
            else if (value is long)
            {
                number = (long)value;
            }
            else
            {
                throw Bad("id 必须是整数", field);
            }
            if (number < 1 || number > int.MaxValue)
            {
                throw Bad("id 无效", field);
            }
            return (int)number;
        }

        internal static string Digest(object value)
        {
            if (value == null)
            {
                return "";
            }
            string text = value as string;
            if (text == null)
            {
                throw Bad("digest 必须是字符串", "digest");
            }
            text = text.Trim();
            if (text.Length > DigestMax)
            {
                throw Bad("digest 最多 " + DigestMax.ToString(CultureInfo.InvariantCulture) + " 字", "digest");
            }
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsControl(text[i]))
                {
                    throw Bad("digest 不能含控制字符", "digest");
                }
            }
            return text;
        }

        static BridgeException Bad(string message)
        {
            return new BridgeException(400, "bad_request", message);
        }

        static BridgeException Bad(string message, string field)
        {
            return new BridgeException(400, "bad_request", message, field);
        }
    }
}
