using System;
using System.Collections.Generic;

namespace U8Co
{
    // 写入前按操作员的 U8 功能权限检查。U8 的销售、采购、应收应付、生产订单和档案组件不检查功能权限（只有客户端窗体检查），
    // 所以由桥在登录之后、幂等台账和处理函数之前统一判断（StaExec.Write），预演和组合写入同样经过这里。
    // 操作需要哪些权限只登记在 WritePermCatalog：这里只看交给 U8 组件的写入（source 为 u8），桥自己检查的仍由各处理函数检查。
    // 没有登记依据的操作、认不出的编号不拦。账套主管通过。
    internal static class WritePermGate
    {
        internal const string ConfigKey = "writePermission";
        internal const string Off = "off";
        internal const string Log = "log";
        internal const string Enforce = "enforce";
        // 审计行 perm_missing 里表示没有读到操作员权限。
        internal const string Unread = "unread";
        // 视单据状态不一定发生的连带写入：主操作 → 连带操作。只要求主操作的权限。
        static readonly string[][] Conditional = new string[][]
        {
            new string[] { "vouchers/generate:material_out<-limit_issue", "vouchers/verify#verify:limit_issue" },
            new string[] { "vouchers/delete:limit_issue", "vouchers/delete:material_out" }
        };

        // 配置值；没写这个键为 off。
        internal static string ModeOf(Dictionary<string, object> map)
        {
            return ModeOf(map, ConfigKey);
        }

        internal static string ModeOf(Dictionary<string, object> map, string key)
        {
            object raw;
            if (!map.TryGetValue(key, out raw))
            {
                return Off;
            }
            string text = raw as string;
            if (text != Off && text != Log && text != Enforce)
            {
                throw new InvalidOperationException(key + " 只能写 off、log 或 enforce");
            }
            return text;
        }

        // --check-config 的说明行。
        internal static string Describe(BridgeConfig cfg)
        {
            return ConfigKey + "（写入前检查操作员的 U8 功能权限）: " + (cfg == null ? Off : cfg.WritePermission);
        }

        static bool Applies(WorkItem item)
        {
            return item != null && item.Config != null && item.Config.WritePermission != Off && WriteGate.IsWrite(item.Path);
        }

        public static void Require(WorkContext ctx)
        {
            WorkItem item = ctx == null ? null : ctx.Item;
            if (!Applies(item))
            {
                return;
            }
            bool enforce = item.Config.WritePermission == Enforce;
            List<string> missing = new List<string>();
            try
            {
                foreach (KeyValuePair<ComposeStep, string[]> part in Parts(item))
                {
                    List<List<PermNeed>> lacks = Lacks(ctx, part.Value);
                    if (enforce && lacks.Count > 0)
                    {
                        throw Refused(ctx, lacks[0], part.Key);
                    }
                    AddCodes(missing, lacks);
                }
            }
            catch (Exception)
            {
                // 只记录时读不到权限不影响写入。
                if (enforce)
                {
                    throw;
                }
                missing.Add(Unread);
            }
            item.PermMissing = missing.Count == 0 ? null : missing.ToArray();
        }

        // 请求的各部分和它的操作编号：组合写入每步一项，其余只有一项（键为 null）。
        internal static List<KeyValuePair<ComposeStep, string[]>> Parts(WorkItem item)
        {
            List<KeyValuePair<ComposeStep, string[]>> parts = new List<KeyValuePair<ComposeStep, string[]>>();
            if (item.Compose == null)
            {
                parts.Add(new KeyValuePair<ComposeStep, string[]>(null, WriteOperationIds.Of(item.Path, WriteClass.BodyOf(item))));
                return parts;
            }
            foreach (ComposeStep step in item.Compose.Steps)
            {
                string[] ids = WriteOperationIds.Of(step.FullPath, ComposeRef.StripForGate(step.RawBody));
                parts.Add(new KeyValuePair<ComposeStep, string[]>(step, ids));
            }
            return parts;
        }

        // 每个操作缺的权限组，不缺的不列。没有要检查的操作时不读权限。
        static List<List<PermNeed>> Lacks(WorkContext ctx, string[] ids)
        {
            List<List<PermNeed>> list = new List<List<PermNeed>>();
            foreach (string id in ids)
            {
                PermNeed[] needs = Checked(ids, id);
                List<PermNeed> lack = needs.Length == 0 ? null : WritePermCatalog.Missing(PermCheck.Of(ctx), needs);
                if (lack != null && lack.Count > 0)
                {
                    list.Add(lack);
                }
            }
            return list;
        }

        // 操作 id 在这个请求里由本检查负责的权限组。
        internal static PermNeed[] Checked(string[] ids, string id)
        {
            foreach (string[] pair in Conditional)
            {
                if (id == pair[1] && Array.IndexOf(ids, pair[0]) >= 0)
                {
                    return new PermNeed[0];
                }
            }
            return Array.FindAll(WritePermCatalog.Of(id), delegate(PermNeed need) { return need.Source == PermNeed.U8; });
        }

        static void AddCodes(List<string> missing, List<List<PermNeed>> lacks)
        {
            foreach (List<PermNeed> lack in lacks)
            {
                foreach (PermNeed need in lack)
                {
                    string codes = string.Join("|", need.Any);
                    if (!missing.Contains(codes))
                    {
                        missing.Add(codes);
                    }
                }
            }
        }

        static BridgeException Refused(WorkContext ctx, List<PermNeed> lack, ComposeStep step)
        {
            BridgeException ex = new BridgeException(403, "no_permission", Message(lack, PermFuncLoad.Titles(ctx, lack)));
            return step == null ? ex : ex.WithCompose(step.Index, step.ShortPath, null);
        }

        // 如「没有发货单审核（SA03020102）权限」。不分子类型的组用「、」分开；同一子类型的几组用「和」，各子类型之间用「或」。
        internal static string Message(List<PermNeed> lack, Dictionary<string, string> titles)
        {
            List<string> common = new List<string>();
            List<string> subtypes = new List<string>();
            List<string> texts = new List<string>();
            foreach (PermNeed need in lack)
            {
                string text = TextOf(need, titles);
                int at = subtypes.IndexOf(need.Subtype);
                if (need.Subtype == null)
                {
                    common.Add(text);
                }
                else if (at < 0)
                {
                    subtypes.Add(need.Subtype);
                    texts.Add(text);
                }
                else
                {
                    texts[at] += "和" + text;
                }
            }
            if (texts.Count > 0)
            {
                common.Add(string.Join("或", texts.ToArray()));
            }
            return "没有" + string.Join("、", common.ToArray()) + "权限";
        }

        static string TextOf(PermNeed need, Dictionary<string, string> titles)
        {
            return string.Join("或", Array.ConvertAll(need.Any, delegate(string code)
            {
                string title = PermCheckOps.TitleOf(need, code, titles);
                return title == null ? code : title + "（" + code + "）";
            }));
        }
    }
}
