using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest：写入前的功能权限检查（WritePermGate）——配置键、放行、拒绝、只记录、组合写入、连带写入。不连库：权限快照直接放在 ctx.Perm。
    internal static class WritePermGateSelfTest
    {
        const string Verify = "/u8co/v1/vouchers/verify";
        const string VerifyDispatch = "{\"type\":\"dispatch\",\"id\":1,\"action\":\"verify\"}";

        public static void Run()
        {
            CheckMode();
            CheckOff();
            CheckEnforce();
            CheckLog();
            CheckSkipped();
            CheckCompose();
            CheckConditional();
            CheckMessage();
        }

        static void CheckMode()
        {
            Expect("mode default", WritePermGate.ModeOf(Map("{}")) == WritePermGate.Off && new BridgeConfig().WritePermission == WritePermGate.Off);
            foreach (string mode in new string[] { "off", "log", "enforce" })
            {
                BridgeConfig cfg = new BridgeConfig();
                Dictionary<string, object> map = Map("{\"writePermission\":\"" + mode + "\"}");
                BridgeConfig.CheckKeys(map);
                ConfigRules.LoadPerm(cfg, map);
                Expect("mode " + mode, cfg.WritePermission == mode && WritePermGate.Describe(cfg).EndsWith(mode));
            }
            foreach (string bad in new string[] { "\"on\"", "\"Enforce\"", "\"\"", "true", "null" })
            {
                bool refused = false;
                try
                {
                    WritePermGate.ModeOf(Map("{\"writePermission\":" + bad + "}"));
                }
                catch (InvalidOperationException)
                {
                    refused = true;
                }
                Expect("mode refused " + bad, refused);
            }
        }

        // 关闭时不读权限（ctx.Perm 为空、没有连接也不报错）。
        static void CheckOff()
        {
            WorkContext ctx = Ctx(WritePermGate.Off, Verify, VerifyDispatch, null);
            ctx.Perm = null;
            WritePermGate.Require(ctx);
            Expect("off", ctx.Perm == null && ctx.Item.PermMissing == null);
        }

        static void CheckEnforce()
        {
            Pass("held", Verify, VerifyDispatch, "SA03020102");
            Refuse("missing", Verify, VerifyDispatch, "SA03020102", "SA03020103");
            Refuse("legacy route", "/u8co/v1/dispatches/verify", "{\"id\":1,\"action\":\"verify\"}", "SA03020102");
            Refuse("dry run", "/u8co/v1/vouchers/create", "{\"type\":\"sale_order\",\"dry_run\":true}", "SA03010101");
            Refuse("archive", "/u8co/v1/archives/update", "{\"archive\":\"customer\",\"code\":\"C900001\"}", "AS011");
            Pass("one subtype", Verify, "{\"type\":\"sale_invoice\",\"id\":1,\"action\":\"verify\"}", "SA03030303");
            Refuse("no subtype", Verify, "{\"type\":\"sale_invoice\",\"id\":1,\"action\":\"verify\"}", "SA03030203");
            WorkContext ctx = Ctx(WritePermGate.Enforce, Verify, VerifyDispatch, null);
            ctx.Perm.Supervisor = true;
            WritePermGate.Require(ctx);
        }

        static void CheckLog()
        {
            WorkContext ctx = Ctx(WritePermGate.Log, Verify, VerifyDispatch, null);
            WritePermGate.Require(ctx);
            Expect("log missing", string.Join(",", ctx.Item.PermMissing) == "SA03020102");
            Expect("log audit", WorkRun.DraftOf(ctx.Item).PermMissing == ctx.Item.PermMissing);
            ctx = Ctx(WritePermGate.Log, Verify, VerifyDispatch, null, "SA03020102");
            WritePermGate.Require(ctx);
            Expect("log held", ctx.Item.PermMissing == null);
            // 读不到权限（没有连接）只记一项，写入照常。
            ctx = Ctx(WritePermGate.Log, Verify, VerifyDispatch, null);
            ctx.Perm = null;
            WritePermGate.Require(ctx);
            Expect("log unread", string.Join(",", ctx.Item.PermMissing) == WritePermGate.Unread);
        }

        // 桥自己检查的、没有登记依据的操作和读路由不在这里判断。
        static void CheckSkipped()
        {
            Pass("bridge source", "/u8co/v1/vouchers/close", "{\"type\":\"sale_order\",\"id\":1,\"action\":\"close\"}");
            Pass("undeclared", "/u8co/v1/archives/create", "{\"archive\":\"reason\",\"code\":\"1\"}");
            Pass("unknown type", Verify, "{\"type\":\"nope\",\"id\":1,\"action\":\"verify\"}");
            Pass("read", "/u8co/v1/vouchers/load", "{\"type\":\"dispatch\",\"id\":1}");
        }

        // 组合写入逐步判断，拒绝时带步骤位置；只记录时各步缺的合并去重。
        static void CheckCompose()
        {
            WorkContext ctx = Ctx(WritePermGate.Enforce, ComposeReq.Path, "{}", Plan(), "SA03010101");
            BridgeException ex = Thrown(ctx);
            Expect("compose refused", ex != null && ex.Status == 403 && ex.Code == "no_permission" && ex.Message.Contains("SA03010103"));
            ctx = Ctx(WritePermGate.Enforce, ComposeReq.Path, "{}", Plan(), "SA03010101", "SA03010103");
            Expect("compose held", Thrown(ctx) == null);
            ctx = Ctx(WritePermGate.Log, ComposeReq.Path, "{}", Plan());
            WritePermGate.Require(ctx);
            Expect("compose log", string.Join(",", ctx.Item.PermMissing) == "SA03010101,SA03010103");
        }

        static ComposePlan Plan()
        {
            ComposePlan plan = new ComposePlan();
            plan.Steps.Add(Step(0, "vouchers/create", "{\"type\":\"sale_order\"}"));
            plan.Steps.Add(Step(1, "vouchers/verify", "{\"type\":\"sale_order\",\"action\":\"verify\",\"id\":{\"$ref\":\"steps.0.id\"}}"));
            plan.Steps.Add(Step(2, "vouchers/create", "{\"type\":\"sale_order\"}"));
            return plan;
        }

        static ComposeStep Step(int index, string path, string body)
        {
            ComposeStep step = new ComposeStep();
            step.Index = index;
            step.ShortPath = path;
            step.FullPath = "/u8co/v1/" + path;
            step.RawBody = Map(body);
            return step;
        }

        // 不一定发生的连带写入不要求它的权限；单独请求时照常要求。
        static void CheckConditional()
        {
            string generate = "vouchers/generate:material_out<-limit_issue";
            string verify = "vouchers/verify#verify:limit_issue";
            Expect("conditional", WritePermGate.Checked(new string[] { generate, verify }, verify).Length == 0
                && WritePermGate.Checked(new string[] { generate, verify }, generate).Length == 2
                && WritePermGate.Checked(new string[] { verify }, verify).Length == 1);
            string[] ids = WriteOperationIds.Of("/u8co/v1/vouchers/delete", Map("{\"type\":\"limit_issue\",\"id\":1}"));
            Expect("conditional delete", ids.Length == 2 && WritePermGate.Checked(ids, ids[0]).Length == 1
                && WritePermGate.Checked(ids, ids[1]).Length == 0);
        }

        static void CheckMessage()
        {
            Dictionary<string, string> titles = new Dictionary<string, string>();
            titles["SA03020102"] = "发货单审核";
            PermContext none = new PermContext();
            Text(none, "vouchers/verify#verify:dispatch", titles, "没有发货单审核（SA03020102）权限");
            Text(none, "vouchers/update:dispatch", titles, "没有SA03020101权限");
            Text(none, "vouchers/generate:purchase_in<-arrival", titles, "没有ASM0102、ST02300102或ST01230102权限");
            Text(none, "vouchers/verify#verify:sale_invoice", titles, "没有专用发票（SA03030203）或普通发票（SA03030303）权限");
            none.Funcs.Add("PU04300102");
            string text = WritePermGate.Message(WritePermCatalog.Missing(none, WritePermCatalog.Of("vouchers/generate:purchase_invoice<-purchase_in")), titles);
            Expect("message pairs " + text, text.StartsWith("没有普通发票（PU04300202）和普通发票（PU04300213）或")
                && text.EndsWith("或专用发票（PU04300113）权限"));
        }

        static void Text(PermContext p, string id, Dictionary<string, string> titles, string expected)
        {
            string text = WritePermGate.Message(WritePermCatalog.Missing(p, WritePermCatalog.Of(id)), titles);
            Expect("message " + text, text == expected);
        }

        static void Pass(string name, string path, string body, params string[] held)
        {
            BridgeException ex = Thrown(Ctx(WritePermGate.Enforce, path, body, null, held));
            Expect("pass " + name + (ex == null ? "" : " " + ex.Message), ex == null);
        }

        static void Refuse(string name, string path, string body, string code, params string[] held)
        {
            BridgeException ex = Thrown(Ctx(WritePermGate.Enforce, path, body, null, held));
            Expect("refuse " + name, ex != null && ex.Status == 403 && ex.Code == "no_permission" && ex.Message.Contains(code));
        }

        static BridgeException Thrown(WorkContext ctx)
        {
            try
            {
                WritePermGate.Require(ctx);
                return null;
            }
            catch (BridgeException ex)
            {
                return ex;
            }
        }

        static WorkContext Ctx(string mode, string path, string body, ComposePlan plan, params string[] held)
        {
            WorkContext ctx = new WorkContext();
            ctx.Config = new BridgeConfig();
            ctx.Config.WritePermission = mode;
            ctx.Item = new WorkItem();
            ctx.Item.Config = ctx.Config;
            ctx.Item.Path = path;
            ctx.Item.Body = plan == null ? Map(body) : null;
            ctx.Item.Compose = plan;
            ctx.Perm = new PermContext();
            foreach (string code in held)
            {
                ctx.Perm.Funcs.Add(code);
            }
            return ctx;
        }

        static Dictionary<string, object> Map(string json)
        {
            return Json.Parse(Encoding.UTF8.GetBytes(json));
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("write perm gate " + name);
            }
        }
    }
}
