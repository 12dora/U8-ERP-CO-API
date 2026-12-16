using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 组合写入的准入与运行期安全护栏：
    // P1-3（库存单据不能在同一组合里先写后改）、P1-4（按步骤子系统切换 U8 登录，保持同一 ctx.Conn/事务）、
    // P2-4（拒绝长时步骤 WaitMs > HttpWaitMs）、P2-5（dry 组合逐步骤核对预演模式）、
    // P2-7（禁止同一组合内同卡片二次独立连接自动编号新增库存单据）。
    internal static class ComposeGuard
    {
        public const string StUpdateAfterWriteMsg = "库存单据不能在同一组合里先写后改，请拆开调用";
        public const string LongWaitMsg = "长时操作不能参与组合";
        public static readonly string LargeLinesMsg = "超过 "
            + LineCap.ComposeMaxLines.ToString(CultureInfo.InvariantCulture) + " 行的单据不能参与组合写入";

        // 入队前整份计划检查：P2-7（同卡片库存编号重复）与 P1-3（字面 id 的库存先写后改）。
        public static void CheckParsePlan(ComposePlan plan)
        {
            if (plan == null)
            {
                return;
            }
            HashSet<string> writtenDocs = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> stCards = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < plan.Steps.Count; i++)
            {
                ComposeStep step = plan.Steps[i];
                if (step.IsTestStep)
                {
                    continue;
                }
                CheckStepNumberCard(step, stCards);
                CheckStepLiteralStUpdate(step, writtenDocs);
                CollectStepLiteralWritten(step, writtenDocs);
            }
        }

        static void CheckStepNumberCard(ComposeStep step, HashSet<string> stCards)
        {
            string type = StepTypeName(step);
            string card = ComposeRegistry.StBillNoCard(step.ShortPath, type);
            if (card != null && !stCards.Add(card))
            {
                throw new BridgeException(400, ComposeRegistry.NotComposableCode,
                    ComposeRun.StepLabel(step.Index, step.ShortPath)
                    + "不能参与组合：同一组合内暂不支持多次自动编号新增同类库存单据（" + type + "），请拆开调用")
                    .WithCompose(step.Index, step.ShortPath, null);
            }
        }

        static void CheckStepLiteralStUpdate(ComposeStep step, HashSet<string> writtenDocs)
        {
            string type = StepTypeName(step);
            int id = step.Item != null && step.Item.HasId ? step.Item.Id : LiteralId(step.RawBody);
            string key = StUpdateDocKey(step.FullPath, type, id);
            if (key != null && writtenDocs.Contains(key))
            {
                throw new BridgeException(400, ComposeRegistry.NotComposableCode, StUpdateAfterWriteMsg)
                    .WithCompose(step.Index, step.ShortPath, null);
            }
        }

        static void CollectStepLiteralWritten(ComposeStep step, HashSet<string> writtenDocs)
        {
            if (step.Item != null)
            {
                string[] keys = DocLocks.DocKeys(step.Item);
                for (int i = 0; keys != null && i < keys.Length; i++)
                {
                    writtenDocs.Add(keys[i]);
                }
                return;
            }
            string type = StepTypeName(step);
            int id = LiteralId(step.RawBody);
            if (!string.IsNullOrEmpty(type) && id > 0)
            {
                writtenDocs.Add(type + ":" + id.ToString(CultureInfo.InvariantCulture));
            }
        }

        // 运行期 P1-3：拒绝修改本组合前序步骤已新建或已写过的库存单据（含 sale_out 复合修改）。
        public static void CheckRuntimeStUpdate(
            WorkItem stepItem, HashSet<string> createdLocks, HashSet<string> writtenDocLocks)
        {
            if (stepItem == null || stepItem.Type == null || !stepItem.HasId)
            {
                return;
            }
            string key = StUpdateDocKey(stepItem.Path, stepItem.Type.Name, stepItem.Id);
            if (key == null)
            {
                return;
            }
            bool touched = (createdLocks != null && createdLocks.Contains(key))
                || (writtenDocLocks != null && writtenDocLocks.Contains(key));
            if (touched)
            {
                throw new BridgeException(400, ComposeRegistry.NotComposableCode, StUpdateAfterWriteMsg);
            }
        }

        public static void RecordWrittenDocs(WorkItem stepItem, HashSet<string> writtenDocLocks)
        {
            if (stepItem == null || writtenDocLocks == null)
            {
                return;
            }
            string[] keys = DocLocks.DocKeys(stepItem);
            for (int i = 0; keys != null && i < keys.Length; i++)
            {
                writtenDocLocks.Add(keys[i]);
            }
        }

        // 拒绝长时步骤（如 ia/post、ia/period_end、openings/post module=ia）以及超过 200 行的单据步骤。
        public static void CheckWaitMs(WorkItem item)
        {
            if (item == null)
            {
                return;
            }
            if (item.WaitMs > WorkItem.HttpWaitMs)
            {
                throw new BridgeException(400, ComposeRegistry.NotComposableCode, LongWaitMsg);
            }
            if (LineCap.LineCount(item) > LineCap.ComposeMaxLines)
            {
                throw new BridgeException(400, ComposeRegistry.NotComposableCode, LargeLinesMsg);
            }
        }

        // P2-5（解析期）：预演组合要求每一步的 DryRunModes 为 rollback 或受控 SQL 校验集。
        public static void CheckDryStep(ComposeStep step, WriteRequestInfo info, Dictionary<string, object> body)
        {
            string type = DryStepType(step.ShortPath, info, body);
            string action = DryStepAction(info, body);
            string source = StrField(body, "source_type");
            if (!ComposeRegistry.DryRunAllowed(step.ShortPath, type, action, source))
            {
                throw new BridgeException(400, ComposeRegistry.NotComposableCode,
                    ComposeRun.StepLabel(step.Index, step.ShortPath) + "预演模式不支持组合回滚");
            }
        }

        static string DryStepType(string shortPath, WriteRequestInfo info, Dictionary<string, object> body)
        {
            if (shortPath.StartsWith("archives/", StringComparison.Ordinal))
            {
                return StrField(body, "archive");
            }
            return info == null || info.Type == null ? "" : info.Type;
        }

        static string DryStepAction(WriteRequestInfo info, Dictionary<string, object> body)
        {
            string action = StrField(body, "action");
            if (action.Length > 0)
            {
                return action;
            }
            return info == null || info.Op == null ? "" : info.Op;
        }

        static string StrField(Dictionary<string, object> body, string key)
        {
            string val = Requests.Field(body, key) as string;
            return val ?? "";
        }

        // P2-5（运行期，解析带引用步骤之后复核）：以最终 WorkItem 查 DryRunModes.ModeOf。
        public static void CheckDryItem(ComposeStep step, WorkItem item, Dictionary<string, object> body)
        {
            string mode = DryRunModes.ModeOf(item, body);
            bool ok = mode == DryRunModes.Rollback
                || (mode == DryRunModes.Validate
                    && Array.IndexOf(ComposeRegistry.ControlledSqlValidateRoutes, step.ShortPath) >= 0);
            if (!ok)
            {
                throw new BridgeException(400, ComposeRegistry.NotComposableCode,
                    ComposeRun.StepLabel(step.Index, step.ShortPath) + "预演模式不支持组合回滚");
            }
        }

        // P1-4：入队前为组合挑选初始登录子系统（支持首步含 $ref 时从字面分类字段推导）。
        public static string PickSubId(ComposePlan plan)
        {
            for (int i = 0; plan != null && i < plan.Steps.Count; i++)
            {
                ComposeStep step = plan.Steps[i];
                if (!step.IsTestStep)
                {
                    return InferSubId(step);
                }
            }
            return "SA";
        }

        // P1-4：若某步骤的子系统与当前会话子系统不同，照 StockOpening.WithLogin 方式临时切换 U8 登录并保持 ctx.Conn/事务不变。
        public static ApiResult WithStepSubLogin(WorkContext ctx, WorkItem outer, WorkItem stepItem, Func<ApiResult> run)
        {
            string curSub = WorkRun.SubOf(outer);
            string stepSub = WorkRun.SubOf(stepItem);
            if (string.Equals(curSub, stepSub, StringComparison.OrdinalIgnoreCase))
            {
                if (IsNoReuseSub(stepSub))
                {
                    ctx.DropLogin();
                }
                return run();
            }
            WorkItem alt = AltSubItem(outer, stepItem, stepSub);
            U8Session own = ctx.Session;
            U8Session swap;
            LicenseHold.BeginNested();
            try
            {
                swap = LoginCache.Acquire(alt, stepSub);
            }
            finally
            {
                LicenseHold.EndNested();
            }
            try
            {
                ctx.Session = swap;
                CoRows.Note(outer, "login_sub=" + stepSub);
                ApiResult res = run();
                ctx.Scrub(res);
                return res;
            }
            catch (Exception ex)
            {
                // P3-10：在恢复外层会话之前用临时子系统会话的令牌擦除异常消息与 Detail。
                Exception scrubbed = WorkContext.ScrubEx(ctx, ex);
                if (!object.ReferenceEquals(scrubbed, ex))
                {
                    throw scrubbed;
                }
                throw;
            }
            finally
            {
                ctx.Session = own;
                LoginCache.Release(swap, alt, stepSub, false);
                alt.Password = null;
            }
        }

        internal static bool IsNoReuseSub(string sub)
        {
            return sub == "AR" || sub == "AP" || sub == "QM";
        }

        static WorkItem AltSubItem(WorkItem outer, WorkItem stepItem, string subId)
        {
            WorkItem alt = new WorkItem();
            alt.Config = outer.Config;
            alt.Acc = outer.Acc;
            alt.Year = outer.Year;
            alt.Operator = outer.Operator;
            alt.Password = outer.Password;
            alt.Date = outer.Date;
            alt.ClientIp = outer.ClientIp;
            alt.Path = stepItem.Path;
            alt.Route = stepItem.Route;
            alt.Started = outer.Started;
            alt.SubId = subId;
            alt.Type = stepItem.Type;
            return alt;
        }

        static string InferSubId(ComposeStep step)
        {
            if (step.Item != null)
            {
                return WorkRun.SubOf(step.Item);
            }
            string type = StepTypeName(step);
            VoucherKind kind = Kinds.Find(type);
            if (kind != null && !string.IsNullOrEmpty(kind.SubId))
            {
                return kind.SubId;
            }
            return InferNonVoucherSub(step.ShortPath, step.RawBody);
        }

        static string InferNonVoucherSub(string shortPath, Dictionary<string, object> body)
        {
            string arap = InferArapSub(shortPath, body);
            if (arap != null)
            {
                return arap;
            }
            if (shortPath.StartsWith("gl/", StringComparison.Ordinal))
            {
                return "GL";
            }
            if (shortPath.StartsWith("ia/", StringComparison.Ordinal))
            {
                return "IA";
            }
            return "SA";
        }

        static string InferArapSub(string shortPath, Dictionary<string, object> body)
        {
            string flag = StrField(body, "flag").Trim().ToUpperInvariant();
            if (flag == "AR" || flag == "AP")
            {
                return flag;
            }
            if (shortPath == "arap/writeoff")
            {
                Dictionary<string, object> rec = Requests.Field(body, "receipt") as Dictionary<string, object>;
                return StrField(rec, "type") == "ap_payment" ? "AP" : "AR";
            }
            if (shortPath == "openings/arap")
            {
                return StrField(body, "side") == "ap" ? "AP" : "AR";
            }
            return null;
        }

        static string StUpdateDocKey(string fullPath, string type, int id)
        {
            if (fullPath != "/u8co/v1/vouchers/update" || id <= 0 || string.IsNullOrEmpty(type))
            {
                return null;
            }
            VoucherKind kind = Kinds.Find(type);
            if (kind == null || kind.Family != "st")
            {
                return null;
            }
            return kind.Name + ":" + id.ToString(CultureInfo.InvariantCulture);
        }

        static string StepTypeName(ComposeStep step)
        {
            if (step.Item != null && step.Item.Type != null)
            {
                return step.Item.Type.Name ?? "";
            }
            string raw = Requests.Field(step.RawBody, "type") as string;
            if (!string.IsNullOrEmpty(raw))
            {
                return raw;
            }
            return step.PreInfo == null ? "" : step.PreInfo.Type ?? "";
        }

        static int LiteralId(Dictionary<string, object> body)
        {
            object raw = Requests.Field(body, "id");
            if (raw is int && (int)raw > 0)
            {
                return (int)raw;
            }
            if (raw is long && (long)raw > 0 && (long)raw <= int.MaxValue)
            {
                return (int)(long)raw;
            }
            return 0;
        }
    }
}
