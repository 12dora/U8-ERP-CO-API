using System;
using System.Collections.Generic;

namespace U8Co
{
    // 销售单据写后一致性校验（唯一属主）：提交前在同一事务里核对，不符按配置（SaleParityConfig）回滚 409 parity_violation 或记 parity_warnings。
    // 只读路由 vouchers/parity 共用同一套规则（SaleParityRules）与查询（SaleParitySql）。
    internal static class SaleParity
    {
        public const string ErrorCode = "parity_violation";

        public static bool Supports(string kind)
        {
            return kind == "sale_order" || kind == "dispatch" || kind == "sale_return" || kind == "sale_invoice";
        }

        // 只读检查单张单据（单据不存在返回 null）。
        public static List<ParityViolation> Check(object conn, string kind, int id)
        {
            ParityCheckResult res = CheckDoc(conn, kind, id, false, false);
            return res == null ? null : res.Violations;
        }

        internal static ParityCheckResult CheckDoc(object conn, string kind, int id, bool inTx, bool modifyOnly)
        {
            if (!Supports(kind) || id <= 0)
            {
                ParityCheckResult empty = new ParityCheckResult();
                empty.Code = "";
                empty.Version = "";
                empty.Violations = new List<ParityViolation>();
                return empty;
            }
            ParityDoc doc = SaleParitySql.ReadDoc(conn, kind, id);
            if (doc == null)
            {
                return null;
            }
            ParitySettings settings = SaleParitySql.ReadSettings(conn, doc);
            Dictionary<int, List<OutLink>> outs = modifyOnly ? null : SaleParitySql.ReadOuts(conn, doc);
            ParityCheckResult res = new ParityCheckResult();
            res.Code = doc.Code ?? "";
            res.Version = doc.Version ?? "";
            res.Violations = SaleParityRules.Evaluate(doc, settings, outs, inTx, modifyOnly);
            return res;
        }

        // 写路径提交前调用：enforce 抛 409 parity_violation（detail.violations 带明细），warn 记录到 ctx.ParityWarnings，off 跳过。
        public static void Enforce(WorkContext ctx, string kind, int id)
        {
            EnforceMode(ctx, kind, id, false);
        }

        public static void EnforceModify(WorkContext ctx, string kind, int id)
        {
            EnforceMode(ctx, kind, id, true);
        }

        // 经 StockCall.AfterCheck 包一层：事务仍在时抛 409 回滚，U8 已自行提交（@@TRANCOUNT=0）时改报 504 outcome_unknown。
        public static void EnforceAfter(WorkContext ctx, string kind, int id, string label, bool modifyOnly)
        {
            if (ctx == null || !Supports(kind) || id <= 0)
            {
                return;
            }
            string acc = ctx.Item == null ? "" : ctx.Item.Acc;
            ParityRuleConfig cfg = SaleParityConfig.For(ctx.Config, acc);
            if (cfg.Mode == ParityRuleConfig.ModeOff && (modifyOnly || ProfileFor(ctx.Config, acc, kind) == null))
            {
                return;
            }
            string tag = string.IsNullOrEmpty(label) ? kind : label;
            StockCall.AfterCheck(ctx, delegate(object conn) { EnforceInTx(ctx, conn, kind, id, modifyOnly, cfg); }, tag);
        }

        static void EnforceMode(WorkContext ctx, string kind, int id, bool modifyOnly)
        {
            if (ctx == null || !Supports(kind) || id <= 0)
            {
                return;
            }
            string acc = ctx.Item == null ? "" : ctx.Item.Acc;
            ParityRuleConfig cfg = SaleParityConfig.For(ctx.Config, acc);
            if (cfg.Mode == ParityRuleConfig.ModeOff && (modifyOnly || ProfileFor(ctx.Config, acc, kind) == null))
            {
                return;
            }
            EnforceInTx(ctx, ctx.Conn, kind, id, modifyOnly, cfg);
        }

        static void EnforceInTx(
            WorkContext ctx, object conn, string kind, int id, bool modifyOnly, ParityRuleConfig cfg)
        {
            if (cfg.Mode != ParityRuleConfig.ModeOff)
            {
                CheckP0xInTx(ctx, conn, kind, id, modifyOnly, cfg);
            }
            if (!modifyOnly)
            {
                QueueProfileCheck(ctx, kind, id);
            }
        }

        static void CheckP0xInTx(
            WorkContext ctx, object conn, string kind, int id, bool modifyOnly, ParityRuleConfig cfg)
        {
            ParityCheckResult res = CheckDoc(conn, kind, id, true, modifyOnly);
            List<ParityViolation> raw = res == null ? null : res.Violations;
            List<ParityViolation> list = SaleParityRules.FilterSkipped(raw, cfg.SkipRules);
            if (list.Count == 0)
            {
                return;
            }
            List<object> maps = ToMaps(list);
            string summary = SaleParityRules.Summary(list);
            CoRows.Note(ctx.Item, "写后一致性(" + cfg.Mode + ") " + summary);
            if (cfg.Mode == ParityRuleConfig.ModeWarn)
            {
                AddWarnings(ctx, maps);
                return;
            }
            Dictionary<string, object> detail = new Dictionary<string, object>();
            detail["violations"] = maps;
            throw new BridgeException(409, ErrorCode, summary).WithDetail(detail);
        }

        // 画像告警只提醒不阻断：真实写入记下待办，提交之后再算，不占用写事务的锁时间，也不会因画像查询的错误
        // （如死锁受害）连累 U8 事务。预演不做画像检查：预演要回滚，回滚之后单据已不在，事务内算又会冒回滚风险。
        static void QueueProfileCheck(WorkContext ctx, string kind, int id)
        {
            string acc = ctx.Item == null ? "" : ctx.Item.Acc;
            if (ProfileFor(ctx.Config, acc, kind) == null || (ctx.Item != null && ctx.Item.DryRun))
            {
                return;
            }
            if (ctx.ProfileChecks == null)
            {
                ctx.ProfileChecks = new List<KeyValuePair<string, int>>();
            }
            ctx.ProfileChecks.Add(new KeyValuePair<string, int>(kind, id));
        }

        // 写入提交后执行排队的画像检查（DryRunRun.Run 在处理函数返回后调用）；任何错误只变成 profile_error 告警，不影响写入结果。
        public static void RunDeferredProfileChecks(WorkContext ctx)
        {
            if (ctx == null || ctx.ProfileChecks == null || ctx.ProfileChecks.Count == 0)
            {
                return;
            }
            List<KeyValuePair<string, int>> todo = ctx.ProfileChecks;
            ctx.ProfileChecks = null;
            string acc = ctx.Item == null ? "" : ctx.Item.Acc;
            for (int i = 0; i < todo.Count; i++)
            {
                AddProfileWarnings(ctx, CheckProfileWarnings(ctx.Config, acc, ctx.Conn, todo[i].Key, todo[i].Value));
            }
        }

        static void AddProfileWarnings(WorkContext ctx, List<ParityViolation> warns)
        {
            if (warns.Count == 0)
            {
                return;
            }
            AddWarnings(ctx, ToMaps(warns));
            CoRows.Note(ctx.Item, "画像告警 " + SaleParityRules.Summary(warns));
        }

        // 单据画像告警（只读、绝不抛错）：读取或比对出错时只返回一条 profile_error，不影响同一单据的 P0x 结果。
        internal static List<ParityViolation> CheckProfileWarnings(
            BridgeConfig cfg, string acc, object conn, string kind, int id)
        {
            ParityProfile profile = ProfileFor(cfg, acc, kind);
            if (profile == null)
            {
                return new List<ParityViolation>();
            }
            return GuardProfile(delegate { return SaleParityProfileSql.CheckDoc(conn, profile, kind, id); });
        }

        internal static List<ParityViolation> GuardProfile(Func<List<ParityViolation>> check)
        {
            try
            {
                return check();
            }
            catch (Exception)
            {
                List<ParityViolation> list = new List<ParityViolation>();
                ParityViolation v = new ParityViolation();
                v.Rule = SaleParityProfile.RuleError;
                v.Column = "";
                v.Row = "";
                v.Expected = "";
                v.Actual = "画像检查未完成";
                list.Add(v);
                return list;
            }
        }

        static ParityProfile ProfileFor(BridgeConfig cfg, string acc, string kind)
        {
            string route = SaleParityProfile.RouteForKind(kind);
            return route == null ? null : SaleParityProfileConfig.ForRoute(cfg, acc, route);
        }

        static void AddWarnings(WorkContext ctx, List<object> maps)
        {
            if (ctx.ParityWarnings == null)
            {
                ctx.ParityWarnings = new List<object>();
            }
            for (int i = 0; i < maps.Count; i++)
            {
                ctx.ParityWarnings.Add(maps[i]);
            }
        }

        // warn 模式下把违规列表并进响应体的 parity_warnings（绝不混入字符串数组 warnings；正常写入与预演共用）。
        public static void AttachWarnings(WorkContext ctx, ApiResult result)
        {
            if (result == null || result.Body == null)
            {
                return;
            }
            AttachBodyWarnings(ctx, result.Body);
        }

        public static void AttachBodyWarnings(WorkContext ctx, Dictionary<string, object> body)
        {
            if (ctx == null || ctx.ParityWarnings == null || ctx.ParityWarnings.Count == 0 || body == null)
            {
                return;
            }
            List<object> list = body.ContainsKey("parity_warnings") ? body["parity_warnings"] as List<object> : null;
            if (list == null)
            {
                list = new List<object>();
                body["parity_warnings"] = list;
            }
            for (int i = 0; i < ctx.ParityWarnings.Count; i++)
            {
                list.Add(ctx.ParityWarnings[i]);
            }
        }

        internal static List<object> ToMaps(List<ParityViolation> list)
        {
            List<object> maps = new List<object>(list == null ? 0 : list.Count);
            if (list == null)
            {
                return maps;
            }
            for (int i = 0; i < list.Count; i++)
            {
                maps.Add(list[i].ToMap());
            }
            return maps;
        }
    }
}
