using System.Collections.Generic;

namespace U8Co
{
    // 复合写入连带的写入：销售出库单复合修改（SaleOutJointImplied）、取消制单带 with_arap_unverify 时的应收 / 应付弃审、
    // 删除限额领料单连带删除它生成的材料出库单、参照限额领料单生成时可能连带结束上一轮（审核）。
    // 写入策略（WriteClassGate.Decide）、只读例外（经 WriteOperationIds）与跨月检查（DocMonthGate.Check）都按「单独发这几条请求」判定，
    // 与 API write_implied.implied 同一口径。
    internal static class WriteImplied
    {
        const string Delete = "/u8co/v1/vouchers/delete";
        const string Generate = "/u8co/v1/vouchers/generate";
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
            AddLimit(list, info, body);
            return list;
        }

        static void AddLimit(List<KeyValuePair<WriteRequestInfo, Dictionary<string, object>>> list,
            WriteRequestInfo info, Dictionary<string, object> body)
        {
            if (info == null || body == null)
            {
                return;
            }
            if (info.Path == Delete && info.Type == StockLimit.KindName)
            {
                // 连带删除哪些材料出库单要锁住才知道，这里不带主键；跨月检查在删除的事务里做（DocMonthGate.Locked）。
                list.Add(Pair(info, "delete", Delete, Envelope(body, "material_out", null)));
            }
            else if (info.Path == Generate && info.Type == "material_out"
                && Requests.Field(body, "source_type") as string == StockLimit.KindName)
            {
                Dictionary<string, object> round = Envelope(body, StockLimit.KindName, "verify");
                round["id"] = Requests.Field(body, "id");
                list.Add(Pair(info, "verify", SaleOutJointImplied.Verify, round));
            }
        }

        // 单独发时的请求体：信封字段照抄，加类型和（有的话）action。
        static Dictionary<string, object> Envelope(Dictionary<string, object> body, string type, string action)
        {
            Dictionary<string, object> one = new Dictionary<string, object>();
            for (int i = 0; i < KeepKeys.Length; i++)
            {
                if (body.ContainsKey(KeepKeys[i]))
                {
                    one[KeepKeys[i]] = body[KeepKeys[i]];
                }
            }
            one["type"] = type;
            if (action != null)
            {
                one["action"] = action;
            }
            return one;
        }

        static KeyValuePair<WriteRequestInfo, Dictionary<string, object>> Pair(
            WriteRequestInfo info, string op, string path, Dictionary<string, object> body)
        {
            WriteRequestInfo dup = new WriteRequestInfo();
            dup.Acc = info.Acc;
            dup.Operator = info.Operator;
            dup.DryRun = info.DryRun;
            dup.Type = body["type"] as string;
            dup.Op = op;
            dup.Path = path;
            return new KeyValuePair<WriteRequestInfo, Dictionary<string, object>>(dup, body);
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
            return Pair(info, "unverify", SaleOutJointImplied.Verify, Envelope(body, kind, ArapAudit.Unverify));
        }
    }
}
