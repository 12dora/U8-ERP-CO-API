using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace U8Co
{
    // arap/voucher/redo（凭证重做）的请求：按外部业务号 pz_id（Ar_Detail.cPZid = GL_accvouch.coutno_id）找到凭证，
    // 按单据重拼分录、原号保存。目前只收应收销售发票生成的凭证（flag = AR、type = sale_invoice）。
    internal sealed class VoucherRedoAsk
    {
        public string Flag;
        public string Kind;
        public string PzId;
        // 摘要（整张）；空串表示沿用凭证现在的摘要（各发票的往来行摘要，ArapVoucherRedoKeep）。
        public string Digest;
        // 收入科目改写（发票表体 AutoID → 科目编码，同制单的 income_accounts），只含调用方要改的行；没给的行沿用现在的科目。
        public Dictionary<int, string> Income = new Dictionary<int, string>();
        // 列在借贷另一方的对方科目（同制单的 opposite_accounts）；null 时沿用原凭证的，rebuild 时不沿用。
        public OppositeSet Opposite;
        // 按行摘要（发票表体 AutoID → 摘要，同制单的 line_digests），只含调用方要改的行；没给的行（不论给没给）沿用现在认得出的（ArapVoucherRedoKeep.LineDigests）。
        public Dictionary<int, string> LineDigests = new Dictionary<int, string>();
        // expect.rows_hash：预览时的凭证行摘要；与当前不同 409（null 表示不比较）。
        public string ExpectHash;
        // expect.after_hash（rebuild 正式提交必填）：预览时的重拼后分录摘要；与本次重拼结果不同 409（null 表示不比较）。
        public string ExpectAfterHash;
        // repair: true：只补完上次中断的重做（凭证正常时什么也不做），返回凭证现状；不能与 digest、income_accounts、line_digests、expect、rebuild 同给。
        public bool Repair;
        // rebuild: true：按当前制单规则整张重拼（不沿用原凭证收入科目、摘要和附单据数），往来分录按发票合计核对；正式提交须带 expect.rows_hash 与 expect.after_hash。
        public bool Rebuild;
    }

    // 登录前的校验（400）：flag 只能是 AR，type 只能是 sale_invoice，pz_id 同取消制单（AR 开头），digest 同制单，
    // income_accounts、line_digests 同制单（ArapVoucherIncome.Parse、ArapVoucherLineDigest.Parse），expect 收 {rows_hash}（rebuild 另收 after_hash，均为 64 位小写十六进制），
    // repair 是布尔、为 true 时不能再给 digest、income_accounts、line_digests、expect 或 rebuild。
    internal static class ArapVoucherRedoReq
    {
        public const string Action = "arap_voucher_redo";
        public const string Kind = "sale_invoice";
        public const string ExpectField = "expect";
        public const string HashField = "rows_hash";
        public const string AfterHashField = "after_hash";
        public const string RepairField = "repair";
        public const string RebuildField = "rebuild";
        static readonly Regex Hash = new Regex("^[0-9a-f]{64}\\z", RegexOptions.CultureInvariant);

        public static VoucherRedoAsk Parse(Dictionary<string, object> body)
        {
            VoucherDropAsk target = ArapVoucherReq.ParseDropTarget(body);
            string kind = Requests.Field(body, "type") as string;
            string expectedFlag = kind == null ? null : ArapVoucherReq.FlagOf(kind);
            if (expectedFlag == null)
            {
                throw BridgeException.BadField("type", "type 必须是销售发票、采购发票、收付款单、退款单或应收应付单（sale_invoice / purchase_invoice / ar_receipt / ap_payment / ar_bill / ap_bill / ar_refund / ap_refund）");
            }
            if (expectedFlag != target.Flag)
            {
                throw BridgeException.BadField("type", "type（" + kind + "）与 flag（" + target.Flag + "）不一致");
            }
            VoucherRedoAsk ask = new VoucherRedoAsk();
            ask.Flag = target.Flag;
            ask.Kind = kind;
            ask.PzId = target.PzId;
            ask.Digest = ArapVoucherReq.Digest(Requests.Field(body, "digest"));
            ask.Income = ArapVoucherIncome.Parse(Requests.Field(body, ArapVoucherIncome.Field), kind);
            ask.LineDigests = ArapVoucherLineDigest.Parse(Requests.Field(body, ArapVoucherLineDigest.Field), kind);
            VoucherDocRef source = new VoucherDocRef();
            source.Kind = kind;
            ask.Opposite = ArapVoucherOpposite.Parse(Requests.Field(body, ArapVoucherOpposite.Field), new List<VoucherDocRef> { source });
            ask.Rebuild = Rebuild(body);
            ParseExpect(ask, Requests.Field(body, ExpectField));
            ask.Repair = Repair(body, ask.Rebuild);
            return ask;
        }

        internal static void CheckDry(VoucherRedoAsk ask, bool dry)
        {
            if (!ask.Rebuild || dry)
            {
                return;
            }
            if (ask.ExpectHash == null)
            {
                throw BridgeException.BadField(ExpectField, "rebuild 正式提交必须带 expect.rows_hash 和 expect.after_hash（先用 dry_run 预览确认）");
            }
            if (ask.ExpectAfterHash == null)
            {
                throw BridgeException.BadField(ExpectField + "." + AfterHashField, "rebuild 正式提交必须带 expect.after_hash（先用 dry_run 预览确认）");
            }
        }

        static bool Rebuild(Dictionary<string, object> body)
        {
            object value = Requests.Field(body, RebuildField);
            if (value == null)
            {
                return false;
            }
            if (!(value is bool))
            {
                throw BridgeException.BadField(RebuildField, "rebuild 必须是 true 或 false");
            }
            return (bool)value;
        }

        static bool Repair(Dictionary<string, object> body, bool rebuild)
        {
            object value = Requests.Field(body, RepairField);
            if (value == null)
            {
                return false;
            }
            if (!(value is bool))
            {
                throw BridgeException.BadField(RepairField, "repair 必须是 true 或 false");
            }
            bool repair = (bool)value;
            if (repair && rebuild)
            {
                throw BridgeException.BadField(RepairField, "repair 不能与 rebuild 同给");
            }
            if (repair && HasEdits(body))
            {
                throw BridgeException.BadField(RepairField, "repair 只补完上次中断的重做，不能同时给 digest、income_accounts、opposite_accounts、line_digests、expect");
            }
            return repair;
        }

        static bool HasEdits(Dictionary<string, object> body)
        {
            return Requests.Field(body, "digest") != null || Requests.Field(body, ArapVoucherIncome.Field) != null
                || Requests.Field(body, ArapVoucherLineDigest.Field) != null || Requests.Field(body, ExpectField) != null
                || Requests.Field(body, ArapVoucherOpposite.Field) != null;
        }

        static void ParseExpect(VoucherRedoAsk ask, object value)
        {
            if (value == null)
            {
                return;
            }
            Dictionary<string, object> expect = value as Dictionary<string, object>;
            if (expect == null || !ValidExpectKeys(expect, ask.Rebuild))
            {
                throw BridgeException.BadField(ExpectField, ask.Rebuild
                    ? "expect 只收 {rows_hash, after_hash}（预览返回的 rows_hash 与 after_hash）"
                    : "expect 只能是 {rows_hash}（预览返回的 rows_hash）");
            }
            ask.ExpectHash = CheckHash(expect, HashField);
            if (expect.ContainsKey(AfterHashField))
            {
                ask.ExpectAfterHash = CheckHash(expect, AfterHashField);
            }
        }

        static bool ValidExpectKeys(Dictionary<string, object> expect, bool rebuild)
        {
            if (!expect.ContainsKey(HashField))
            {
                return false;
            }
            if (expect.Count == 1)
            {
                return true;
            }
            return rebuild && expect.Count == 2 && expect.ContainsKey(AfterHashField);
        }

        static string CheckHash(Dictionary<string, object> expect, string key)
        {
            string hash = Requests.Field(expect, key) as string;
            if (hash == null || !Hash.IsMatch(hash))
            {
                throw BridgeException.BadField(ExpectField + "." + key, key + " 必须是预览返回的 64 位十六进制串");
            }
            return hash;
        }

        // 同取消制单只锁 "arap:voucher:AR"：与本侧制单、取消制单、重做串行。请求体不合法时（登录前已 400）返回空。
        public static string[] LockKeys(Dictionary<string, object> body)
        {
            try
            {
                return new string[] { "arap:voucher:" + Parse(body).Flag };
            }
            catch (BridgeException)
            {
                return new string[0];
            }
        }

        // 拼分录用的制单请求：单据就是凭证引用的全部发票（按往来分录的顺序），凭证类别、制单日期沿用原凭证，
        // 往来明细 cPZid 是本凭证的单据照常读（VoucherAsk.Redo）。摘要、收入科目、按行摘要是调用方给的（沿用的部分由 ArapVoucherRedoKeep 补上）。
        public static VoucherAsk ToAsk(VoucherRedoAsk redo, List<int> ids, string sign, string date)
        {
            VoucherAsk ask = new VoucherAsk();
            ask.Flag = redo.Flag;
            ask.Kind = redo.Kind;
            ask.Ids = new List<int>(ids);
            ask.Refs = new List<VoucherDocRef>();
            for (int i = 0; i < ids.Count; i++)
            {
                VoucherDocRef item = new VoucherDocRef();
                item.Kind = redo.Kind;
                item.Id = ids[i];
                ask.Refs.Add(item);
            }
            ask.Id = ids.Count > 0 ? ids[0] : 0;
            ask.Merge = ids.Count > 1;
            ask.Sign = sign;
            ask.Date = date;
            ask.Digest = redo.Digest;
            ask.Income = new Dictionary<int, string>(redo.Income);
            ask.LineDigests = new Dictionary<int, string>(redo.LineDigests);
            ask.Opposite = redo.Opposite;
            ask.Redo = redo.PzId;
            return ask;
        }
    }
}
