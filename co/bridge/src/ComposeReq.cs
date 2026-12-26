using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // 组合写入请求（POST /u8co/v1/transactions）的入队前解析与闸门（DESIGN §2、§3）：
    // 复用各单路由的 Requests.ParseStep 和 WriteClassGate.Pre/Post，不复制路由字段表。
    internal static class ComposeReq
    {
        public const string Path = "/u8co/v1/transactions";
        public const string ShortName = "transactions";
        public const string AuditOp = "compose";
        public const string RoutePrefix = "/u8co/v1/";

        internal static readonly string[] Spec = new string[] { Path, "steps" };

        static readonly string[] OuterKeys = new string[] { "acc", "year", "operator", "password_enc", "date", "steps" };
        static readonly string[] StepKeys = new string[] { "path", "body", "as" };
        static readonly string[] ForbiddenStepBodyKeys = new string[]
        {
            "acc", "year", "operator", "password", "password_enc", "date",
            DryRunReq.Field, IdemReq.KeyField, IdemReq.CallerField, IdemReq.TrustField
        };

        sealed class Envelope
        {
            public string Acc;
            public string Year;
            public string Operator;
            public string Date;
            public string PasswordEnc;
            public string Caller;
            public string Trust;
            public bool Dry;
            public IdemAsk Idem;
        }

        public static WorkItem Parse(BridgeConfig cfg, Dictionary<string, object> body, AuditDraft draft)
        {
            Envelope env = ParseEnvelope(cfg, body, draft);
            IList rawSteps = StepsOrReadOnly(cfg, body, env, draft);
            ComposePlan plan = ParseSteps(cfg, env, rawSteps, draft);
            string password = Requests.Decrypt(cfg, env.PasswordEnc);
            PreParseRefFree(cfg, env, plan, draft);
            ComposeGuard.CheckParsePlan(plan);
            plan.UnionLocks = ComposeLocks.UnionOf(plan);
            plan.PasswordEnc = env.PasswordEnc;
            return BuildOuter(cfg, env, password, plan, draft);
        }

        static Envelope ParseEnvelope(BridgeConfig cfg, Dictionary<string, object> body, AuditDraft draft)
        {
            bool dry = DryRunReq.Take(body, Path);
            DryRunReq.Mark(draft, dry ? DryRunReq.Requested : null);
            string caller = WriteClassGate.CallerOf(body, Path);
            string trust = WriteClassGate.TrustOf(body, Path);
            IdemAsk idem = IdemReq.Take(body, Path);
            draft.Caller = caller;
            draft.Trust = trust;
            draft.Op = AuditOp;
            draft.Action = AuditOp;
            DryRunReq.RefuseIdem(dry, idem);
            RejectUnknown(body, OuterKeys, "请求体");
            Envelope env = ReadEnvelopeFields(cfg, body, draft);
            env.Caller = caller;
            env.Trust = trust;
            env.Dry = dry;
            env.Idem = idem;
            return env;
        }

        static Envelope ReadEnvelopeFields(BridgeConfig cfg, Dictionary<string, object> body, AuditDraft draft)
        {
            string acc = NeedString(body, "acc");
            if (!Requests.Digits(acc, 3))
            {
                throw BridgeException.BadField("acc", "账套号必须是 3 位数字");
            }
            if (!BridgeConfig.AllowsAccount(cfg, acc))
            {
                draft.Acc = acc;
                throw new BridgeException(403, "account_not_allowed", "账套不在允许列表内");
            }
            string year = NeedString(body, "year");
            if (!Requests.Digits(year, 4))
            {
                throw BridgeException.BadField("year", "年度必须是 4 位数字");
            }
            string user = Requests.CheckOperator(NeedString(body, "operator"));
            string date = NeedString(body, "date");
            Requests.CheckDate(date);
            string passwordEnc = NeedString(body, "password_enc");
            draft.Acc = acc;
            draft.Year = year;
            draft.Operator = user;
            Envelope env = new Envelope();
            env.Acc = acc;
            env.Year = year;
            env.Operator = user;
            env.Date = date;
            env.PasswordEnc = passwordEnc;
            return env;
        }

        static IList StepsOrReadOnly(BridgeConfig cfg, Dictionary<string, object> body, Envelope env, AuditDraft draft)
        {
            try
            {
                return RequireSteps(cfg, body);
            }
            catch (BridgeException)
            {
                BridgeException ro = ReadOnlyGate.RefuseWhole(cfg, draft, env.Acc);
                if (ro != null)
                {
                    throw ro;
                }
                throw;
            }
        }

        static IList RequireSteps(BridgeConfig cfg, Dictionary<string, object> body)
        {
            object raw;
            if (!body.TryGetValue("steps", out raw) || !(raw is IList))
            {
                throw BridgeException.BadField("steps", "steps 必须是非空数组");
            }
            IList list = (IList)raw;
            int max = cfg == null ? ComposeConfig.DefaultMaxSteps : cfg.ComposeMaxSteps;
            if (list.Count < 1 || list.Count > max)
            {
                throw BridgeException.BadField("steps", "steps 数量必须是 1 到 " + max.ToString());
            }
            return list;
        }

        static ComposePlan ParseSteps(BridgeConfig cfg, Envelope env, IList rawSteps, AuditDraft draft)
        {
            ComposePlan plan = new ComposePlan();
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            ComposeGateMerge gate = new ComposeGateMerge();
            try
            {
                for (int i = 0; i < rawSteps.Count; i++)
                {
                    ComposeStep step = ParseOneStep(cfg, env, rawSteps[i], i, names, gate);
                    plan.Steps.Add(step);
                    if (!string.IsNullOrEmpty(step.As))
                    {
                        names.Add(step.As);
                    }
                }
            }
            finally
            {
                draft.Policy = gate.Policy;
                draft.ReadOnlyMatch = gate.ReadOnlyMatch;
            }
            return plan;
        }

        static ComposeStep ParseOneStep(
            BridgeConfig cfg, Envelope env, object raw, int index, HashSet<string> earlier, ComposeGateMerge gate)
        {
            Dictionary<string, object> obj = raw as Dictionary<string, object>;
            if (obj == null)
            {
                throw BridgeException.BadField(FieldPath.Item("steps", index), "steps 的每一项必须是 JSON 对象")
                    .WithCompose(index, "", null);
            }
            RejectStepKeys(obj, index);
            string shortPath = ReadStepPath(obj, index);
            string asName = ReadStepAs(obj, index, earlier, shortPath);
            Dictionary<string, object> stepBody = ReadStepBody(obj, index, shortPath);
            ComposeStep step = MakeStep(index, shortPath, asName, stepBody);
            InspectAndGateStep(cfg, env, step, earlier, gate);
            return step;
        }

        static ComposeStep MakeStep(int index, string shortPath, string asName, Dictionary<string, object> stepBody)
        {
            ComposeStep step = new ComposeStep();
            step.Index = index;
            step.ShortPath = shortPath;
            step.FullPath = RoutePrefix + shortPath;
            step.As = asName;
            step.RawBody = stepBody;
            step.IsTestStep = ComposeTestSteps.IsTestStepShort(shortPath);
            return step;
        }

        static void InspectAndGateStep(
            BridgeConfig cfg, Envelope env, ComposeStep step, HashSet<string> earlier, ComposeGateMerge gate)
        {
            try
            {
                step.HasRefs = ComposeRef.InspectBody(step.RawBody, earlier);
                if (step.IsTestStep)
                {
                    ComposeTestSteps.PreCheck(cfg, env.Acc, step.ShortPath, step.RawBody);
                    return;
                }
                GateNormalStep(cfg, env, step, gate);
            }
            catch (BridgeException ex)
            {
                throw ex.WithCompose(step.Index, step.ShortPath, null);
            }
        }

        static void GateNormalStep(BridgeConfig cfg, Envelope env, ComposeStep step, ComposeGateMerge gate)
        {
            if (!WriteGate.IsWrite(step.FullPath))
            {
                throw new BridgeException(400, ComposeRegistry.NotComposableCode,
                    ComposeRun.StepLabel(step.Index, step.ShortPath) + "不能参与组合：非写路由或未知路径");
            }
            Dictionary<string, object> gateBody = step.HasRefs ? ComposeRef.StripForGate(step.RawBody) : step.RawBody;
            WriteRequestInfo info = WriteClass.Of(step.FullPath, gateBody);
            if (info == null)
            {
                throw new BridgeException(400, ComposeRegistry.NotComposableCode,
                    ComposeRun.StepLabel(step.Index, step.ShortPath) + "不能参与组合：未登记");
            }
            string refused = ComposeRegistry.Check(step.ShortPath, info.Type, info.Op, step.RawBody, env.Dry);
            if (refused != null)
            {
                throw new BridgeException(400, ComposeRegistry.NotComposableCode,
                    ComposeRun.StepLabel(step.Index, step.ShortPath) + "不能参与组合：" + refused);
            }
            if (env.Dry)
            {
                ComposeGuard.CheckDryStep(step, info, step.RawBody);
            }
            AuditDraft stepDraft = StepDraft(env, step.FullPath);
            try
            {
                step.PreInfo = WriteClassGate.Pre(cfg, gateBody, stepDraft, env.Acc, env.Operator);
            }
            catch (BridgeException)
            {
                gate.Refuse(stepDraft.Policy, stepDraft.ReadOnlyMatch);
                throw;
            }
            gate.Merge(stepDraft.Policy, stepDraft.ReadOnlyMatch);
        }

        static void PreParseRefFree(BridgeConfig cfg, Envelope env, ComposePlan plan, AuditDraft draft)
        {
            for (int i = 0; i < plan.Steps.Count; i++)
            {
                ComposeStep step = plan.Steps[i];
                if (step.IsTestStep)
                {
                    continue;
                }
                if (step.HasRefs)
                {
                    step.StaticLocks = ComposeLocks.StaticKeysFor(step.FullPath, step.RawBody, env.Date, env.Dry,
                        delegate(Dictionary<string, object> sb) { return TryParseSentinel(cfg, env, step.FullPath, sb, draft); });
                    continue;
                }
                step.Item = ParseOneStepItem(cfg, env, step, draft.Ip, draft.Start);
            }
        }

        static WorkItem TryParseSentinel(
            BridgeConfig cfg, Envelope env, string fullPath, Dictionary<string, object> sentinelBody, AuditDraft draft)
        {
            Dictionary<string, object> injected = InjectEnvelope(sentinelBody, env, fullPath);
            AuditDraft stepDraft = StepDraft(env, fullPath);
            stepDraft.Ip = draft.Ip;
            stepDraft.Start = draft.Start;
            return Requests.ParseStep(cfg, fullPath, injected, stepDraft);
        }

        static WorkItem ParseOneStepItem(BridgeConfig cfg, Envelope env, ComposeStep step, string ip, DateTime start)
        {
            Dictionary<string, object> injected = InjectEnvelope(step.RawBody, env, step.FullPath);
            AuditDraft stepDraft = StepDraft(env, step.FullPath);
            stepDraft.Ip = ip;
            stepDraft.Start = start;
            try
            {
                WorkItem item = Requests.ParseStep(cfg, step.FullPath, injected, stepDraft);
                if (item == null)
                {
                    throw new BridgeException(400, ComposeRegistry.NotComposableCode,
                        ComposeRun.StepLabel(step.Index, step.ShortPath) + "路径无法解析");
                }
                ComposeGuard.CheckWaitMs(item);
                return item;
            }
            catch (BridgeException ex)
            {
                throw ex.WithCompose(step.Index, step.ShortPath, null);
            }
        }

        // 运行时（带引用的步骤替换 $ref 后）复用同一单路由解析路径，随后再过 WriteClassGate.Post。
        internal static WorkItem ParseResolvedStep(WorkItem outer, ComposeStep step, Dictionary<string, object> resolved)
        {
            Envelope env = EnvelopeFromOuter(outer);
            Dictionary<string, object> injected = InjectEnvelope(resolved, env, step.FullPath);
            AuditDraft stepDraft = StepDraft(env, step.FullPath);
            stepDraft.Ip = outer.ClientIp;
            stepDraft.Start = outer.Started;
            WorkItem item = Requests.ParseStep(outer.Config, step.FullPath, injected, stepDraft);
            if (item == null)
            {
                throw new BridgeException(400, ComposeRegistry.NotComposableCode,
                    ComposeRun.StepLabel(step.Index, step.ShortPath) + "路径无法解析");
            }
            ComposeGuard.CheckWaitMs(item);
            if (outer.DryRun)
            {
                ComposeGuard.CheckDryItem(step, item, resolved);
            }
            WriteClassGate.Post(item);
            return item;
        }

        static Envelope EnvelopeFromOuter(WorkItem outer)
        {
            Envelope env = new Envelope();
            env.Acc = outer.Acc;
            env.Year = outer.Year;
            env.Operator = outer.Operator;
            env.Date = outer.Date;
            env.PasswordEnc = outer.Compose == null ? "" : outer.Compose.PasswordEnc;
            env.Caller = outer.Caller;
            env.Trust = outer.Trust;
            env.Dry = outer.DryRun;
            return env;
        }

        // STA 入队后（WriteClassGate.Post）：委托 ComposeGateMerge 对每一步复核（AND）。
        internal static void PostGate(WorkItem outer)
        {
            ComposeGateMerge.PostGate(outer);
        }

        internal static string[] LockKeys(WorkItem outer)
        {
            return outer == null || outer.Compose == null ? new string[0] : outer.Compose.UnionLocks;
        }

        static WorkItem BuildOuter(
            BridgeConfig cfg, Envelope env, string password, ComposePlan plan, AuditDraft draft)
        {
            WorkItem item = new WorkItem();
            item.Config = cfg;
            item.Acc = env.Acc;
            item.Year = env.Year;
            item.Operator = env.Operator;
            item.Password = password;
            item.Date = env.Date;
            item.ClientIp = draft.Ip;
            item.Signed = AuditSigned.Of(draft);
            item.Path = Path;
            item.Route = Path;
            item.Action = AuditOp;
            item.Started = draft.Start;
            item.Caller = env.Caller;
            item.Trust = env.Trust;
            item.Policy = draft.Policy;
            item.ReadOnlyMatch = draft.ReadOnlyMatch;
            item.DryRun = env.Dry;
            item.DryRunMode = env.Dry ? DryRunModes.Rollback : null;
            DryRunReq.Mark(draft, item.DryRunMode);
            item.Idem = env.Idem;
            item.SubId = ComposeGuard.PickSubId(plan);
            item.Compose = plan;
            return item;
        }

        static Dictionary<string, object> InjectEnvelope(Dictionary<string, object> stepBody, Envelope env, string fullPath)
        {
            Dictionary<string, object> map = new Dictionary<string, object>(stepBody.Count + 8);
            foreach (KeyValuePair<string, object> pair in stepBody)
            {
                map[pair.Key] = pair.Value;
            }
            map["acc"] = env.Acc;
            map["year"] = env.Year;
            map["operator"] = env.Operator;
            map["date"] = env.Date;
            map["password_enc"] = env.PasswordEnc;
            if (!string.IsNullOrEmpty(env.Caller))
            {
                map[IdemReq.CallerField] = env.Caller;
            }
            if (!string.IsNullOrEmpty(env.Trust))
            {
                map[IdemReq.TrustField] = env.Trust;
            }
            if (env.Dry && ComposeRegistry.DryOnly(fullPath))
            {
                map[DryRunReq.Field] = true;
            }
            return map;
        }

        static AuditDraft StepDraft(Envelope env, string fullPath)
        {
            AuditDraft d = new AuditDraft();
            d.Path = fullPath;
            d.Route = fullPath;
            d.Acc = env.Acc;
            d.Year = env.Year;
            d.Operator = env.Operator;
            d.Caller = env.Caller;
            d.Trust = env.Trust;
            if (env.Dry)
            {
                d.DryRun = DryRunReq.Requested;
            }
            return d;
        }

        static void RejectStepKeys(Dictionary<string, object> obj, int index)
        {
            foreach (string key in obj.Keys)
            {
                if (Array.IndexOf(StepKeys, key) < 0)
                {
                    throw BridgeException.BadField(FieldPath.Item("steps", index) + "." + key, "步骤含未知字段 " + key)
                        .WithCompose(index, "", null);
                }
            }
        }

        static string ReadStepPath(Dictionary<string, object> obj, int index)
        {
            object raw;
            string path = obj.TryGetValue("path", out raw) ? raw as string : null;
            if (string.IsNullOrEmpty(path) || path.StartsWith("/", StringComparison.Ordinal))
            {
                throw BridgeException.BadField(FieldPath.Item("steps", index) + ".path",
                    "path 必须是不带 /u8co/v1/ 前缀的写路由路径").WithCompose(index, path ?? "", null);
            }
            if (path == ShortName)
            {
                throw BridgeException.BadField(FieldPath.Item("steps", index) + ".path",
                    "组合写入不支持嵌套 transactions").WithCompose(index, path, null);
            }
            return path;
        }

        static string ReadStepAs(Dictionary<string, object> obj, int index, HashSet<string> earlier, string shortPath)
        {
            object raw;
            if (!obj.TryGetValue("as", out raw) || raw == null)
            {
                return null;
            }
            string name = raw as string;
            if (!ComposeRef.ValidAsName(name))
            {
                throw BridgeException.BadField(FieldPath.Item("steps", index) + ".as",
                    "as 必须匹配 [a-z][a-z0-9_]{0,31}").WithCompose(index, shortPath, null);
            }
            if (earlier.Contains(name))
            {
                throw BridgeException.BadField(FieldPath.Item("steps", index) + ".as",
                    "步骤名称 as 重复：" + name).WithCompose(index, shortPath, null);
            }
            return name;
        }

        static Dictionary<string, object> ReadStepBody(Dictionary<string, object> obj, int index, string shortPath)
        {
            object raw;
            Dictionary<string, object> stepBody = obj.TryGetValue("body", out raw) ? raw as Dictionary<string, object> : null;
            if (stepBody == null)
            {
                throw BridgeException.BadField(FieldPath.Item("steps", index) + ".body", "body 必须是 JSON 对象")
                    .WithCompose(index, shortPath, null);
            }
            for (int i = 0; i < ForbiddenStepBodyKeys.Length; i++)
            {
                string key = ForbiddenStepBodyKeys[i];
                if (stepBody.ContainsKey(key))
                {
                    throw BridgeException.BadField(FieldPath.Item("steps", index) + ".body." + key,
                        "步骤 body 不能包含信封或预演字段 " + key).WithCompose(index, shortPath, null);
                }
            }
            return stepBody;
        }

        static void RejectUnknown(Dictionary<string, object> body, string[] known, string label)
        {
            foreach (string key in body.Keys)
            {
                if (Array.IndexOf(known, key) < 0)
                {
                    throw new BridgeException(400, "bad_request", label + "含未知字段", FieldPath.Clean(key));
                }
            }
        }

        static string NeedString(Dictionary<string, object> body, string key)
        {
            object raw;
            if (!body.TryGetValue(key, out raw) || !(raw is string))
            {
                throw BridgeException.BadField(key, "缺少字段 " + key);
            }
            return (string)raw;
        }
    }
}
