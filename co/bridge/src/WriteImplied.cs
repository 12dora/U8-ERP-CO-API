using System.Collections.Generic;

namespace U8Co
{
    // 复合写入连带的写入：销售出库单复合修改（SaleOutJointImplied）与取消制单带 with_arap_unverify 时的应收 / 应付弃审。
    // 写入策略（WriteClassGate.Decide）和只读例外（ReadOnlyGate.Joint）都按「单独发这几条请求」判定，与 API write_implied.implied 同一口径。
    internal static class WriteImplied
    {
        // 写入策略（WriteClassGate.Decide）、只读例外（ReadOnlyGate.Joint）与跨月检查（DocMonthGate.Check）都按「单独发这几条请求」判定。
        static readonly string[] KeepKeys = new string[] { "acc", "operator", "user", "date", "year", "pz_id" };

        internal static List<KeyValuePair<WriteRequestInfo, Dictionary<string, object>>> Of(
            WriteRequestInfo info, Dictionary<string, object> body)
        {
            List<KeyValuePair<WriteRequestInfo, Dictionary<string, object>>> list = SaleOutJointImplied.Of(info, body);
            KeyValuePair<WriteRequestInfo, Dictionary<string, object>>? drop = DropUnverify(info, body);
            if (drop.HasValue)
            {
                list.Add(drop.Value);
            }
            return list;
        }

        static KeyValuePair<WriteRequestInfo, Dictionary<string, object>>? DropUnverify(
            WriteRequestInfo info, Dictionary<string, object> body)
        {
            if (info == null || body == null || info.Path != Requests.ArapVoucherDropPath)
            {
                return null;
            }
            object raw = Requests.Field(body, ArapVoucherDrop.WithUnverifyField);
            if (!(raw is bool) || !(bool)raw)
            {
                return null;
            }
            string kind = Requests.Field(body, "type") as string ?? "";
            Dictionary<string, object> one = new Dictionary<string, object>();
            for (int i = 0; i < KeepKeys.Length; i++)
            {
                if (body.ContainsKey(KeepKeys[i]))
                {
                    one[KeepKeys[i]] = body[KeepKeys[i]];
                }
            }
            one["type"] = kind;
            one["action"] = ArapAudit.Unverify;
            WriteRequestInfo dup = new WriteRequestInfo();
            dup.Acc = info.Acc;
            dup.Operator = info.Operator;
            dup.DryRun = info.DryRun;
            dup.Type = kind;
            dup.Op = "unverify";
            dup.Path = ReadOnlyVoucherOps.Root
                + ReadOnlyVoucherOps.RouteOf(ReadOnlyVoucherOps.Find(ReadOnlyVoucherOps.ArapUnverify));
            return new KeyValuePair<WriteRequestInfo, Dictionary<string, object>>(dup, one);
        }
    }
}
