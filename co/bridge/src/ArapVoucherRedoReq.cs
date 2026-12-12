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
        // 按行摘要（发票表体 AutoID → 摘要，同制单的 line_digests），只含调用方要改的行；没给的行（不论给没给）沿用现在认得出的（ArapVoucherRedoKeep.LineDigests）。
        public Dictionary<int, string> LineDigests = new Dictionary<int, string>();
        // expect.rows_hash：预览时的凭证行摘要；与当前不同 409（null 表示不比较）。
        public string ExpectHash;
        // repair: true：只补完上次中断的重做（凭证正常时什么也不做），返回凭证现状；不能与 digest、income_accounts、line_digests、expect 同给。
        public bool Repair;
    }

    // 登录前的校验（400）：flag 只能是 AR，type 只能是 sale_invoice，pz_id 同取消制单（AR 开头），digest 同制单，
    // income_accounts、line_digests 同制单（ArapVoucherIncome.Parse、ArapVoucherLineDigest.Parse），expect 只收 {rows_hash: 64 位小写十六进制}，
    // repair 是布尔、为 true 时不能再给 digest、income_accounts、line_digests、expect。
    internal static class ArapVoucherRedoReq
    {
        public const string Action = "arap_voucher_redo";
        public const string Kind = "sale_invoice";
        public const string ExpectField = "expect";
        public const string HashField = "rows_hash";
        public const string RepairField = "repair";
        static readonly Regex Hash = new Regex("^[0-9a-f]{64}\\z", RegexOptions.CultureInvariant);

        public static VoucherRedoAsk Parse(Dictionary<string, object> body)
        {
            VoucherDropAsk target = ArapVoucherReq.ParseDrop(body);
            if (target.Flag != "AR")
            {
                throw BridgeException.BadField("flag", "凭证重做目前只支持应收（flag 为 AR）");
            }
            if (Requests.Field(body, "type") as string != Kind)
            {
                throw BridgeException.BadField("type", "type 只能是 sale_invoice（凭证重做目前只支持销售发票生成的凭证）");
            }
            VoucherRedoAsk ask = new VoucherRedoAsk();
            ask.Flag = target.Flag;
            ask.Kind = Kind;
            ask.PzId = target.PzId;
            ask.Digest = ArapVoucherReq.Digest(Requests.Field(body, "digest"));
            ask.Income = ArapVoucherIncome.Parse(Requests.Field(body, ArapVoucherIncome.Field), Kind);
            ask.LineDigests = ArapVoucherLineDigest.Parse(Requests.Field(body, ArapVoucherLineDigest.Field), Kind);
            ask.ExpectHash = Expect(Requests.Field(body, ExpectField));
            ask.Repair = Repair(body);
            return ask;
        }

        static bool Repair(Dictionary<string, object> body)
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
            bool edits = Requests.Field(body, "digest") != null || Requests.Field(body, ArapVoucherIncome.Field) != null
                || Requests.Field(body, ArapVoucherLineDigest.Field) != null || Requests.Field(body, ExpectField) != null;
            if (repair && edits)
            {
                throw BridgeException.BadField(RepairField, "repair 只补完上次中断的重做，不能同时给 digest、income_accounts、line_digests、expect");
            }
            return repair;
        }

        static string Expect(object value)
        {
            if (value == null)
            {
                return null;
            }
            Dictionary<string, object> expect = value as Dictionary<string, object>;
            if (expect == null || expect.Count != 1 || !expect.ContainsKey(HashField))
            {
                throw BridgeException.BadField(ExpectField, "expect 只能是 {rows_hash}（预览返回的 rows_hash）");
            }
            string hash = Requests.Field(expect, HashField) as string;
            if (hash == null || !Hash.IsMatch(hash))
            {
                throw BridgeException.BadField(ExpectField + "." + HashField, "rows_hash 必须是预览返回的 64 位十六进制串");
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
            ask.Id = ids.Count > 0 ? ids[0] : 0;
            ask.Merge = ids.Count > 1;
            ask.Sign = sign;
            ask.Date = date;
            ask.Digest = redo.Digest;
            ask.Income = new Dictionary<int, string>(redo.Income);
            ask.LineDigests = new Dictionary<int, string>(redo.LineDigests);
            ask.Redo = redo.PzId;
            return ask;
        }
    }
}
