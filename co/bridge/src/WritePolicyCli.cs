using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace U8Co
{
    // --write-policy show|check|set|draft：查看、校验和修改写入策略。不停服务；运行中的服务按 reloadSeconds 重读。
    internal static class WritePolicyCli
    {
        public const string Mode = "--write-policy";
        public const string DefaultFile = "write-policy.json";
        public static readonly string[] Verbs = new string[] { "show", "check", "set", "draft" };

        public static AdminResult Run(BridgeArgs opts)
        {
            AdminRoot.Require(opts);
            Dictionary<string, object> map = AdminRoot.ReadConfig();
            BridgeConfig cfg = SetAccess.Current(map);
            PolicyPresent present = WritePolicyDoc.Read(cfg.WritePolicyFile);
            switch (opts.Value(Mode))
            {
                case "show":
                    return Show(present, cfg);
                case "check":
                    return Check(present, Input());
                case "set":
                    return Set(opts, cfg);
                default:
                    return Draft(opts, present);
            }
        }

        static string Input()
        {
            return AdminRoot.ReadInput(WritePolicyDoc.SizeLimit);
        }

        static AdminResult Show(PolicyPresent present, BridgeConfig cfg)
        {
            QuotaBook quotas = QuotaBook.Load(Path.Combine(cfg.AuditLog, WriteQuota.FileName));
            Dictionary<string, object> body = WritePolicyView.Body(present, cfg, quotas, DateTime.Now);
            body["revision"] = WritePolicyDoc.Revision(present, Idle());
            StringBuilder text = new StringBuilder("状态 " + present.State + "，文件 " + (present.Path ?? "（未启用）"));
            if (present.Error != null)
            {
                text.Append("\r\n").Append(present.Error);
            }
            foreach (object item in (List<object>)body["accounts"])
            {
                Dictionary<string, object> row = (Dictionary<string, object>)item;
                text.Append("\r\n账套 ").Append(row["acc"]).Append((bool)row["read_only"] ? "（只读）" : "")
                    .Append("：放行 ").Append(((List<object>)row["allow"]).Count).Append(" 类，今天已写 ").Append(row["used_today"]);
            }
            return AdminResult.Done(body, text.ToString());
        }

        static string Idle()
        {
            return Path.Combine(Paths.Root, DefaultFile);
        }

        static List<object> Bodies(List<PolicyDifference> differences, StringBuilder text)
        {
            List<object> found = new List<object>();
            foreach (PolicyDifference item in differences)
            {
                found.Add(item.Body());
                text.Append("\r\n").Append(item.Widens ? "[放宽] " : "       ").Append(item.Id).Append("  ").Append(item.Text);
            }
            return found;
        }

        static AdminResult Check(PolicyPresent present, string input)
        {
            List<PolicyDifference> differences = WritePolicyDoc.Differences(present, input);
            bool changed = input != present.Document;
            StringBuilder text = new StringBuilder(changed ? "文件内容有变化" : "没有变化");
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["state"] = present.State;
            body["changed"] = changed;
            body["differences"] = Bodies(differences, text);
            return AdminResult.Done(body, text.ToString());
        }

        static AdminResult Set(BridgeArgs opts, BridgeConfig cfg)
        {
            // 先读全输入再加锁、重读现有文件：等输入期间别的命令可能改过它。
            string input = Input();
            using (AdminFile.Lock(cfg.WritePolicyFile ?? Idle()))
            {
                return Apply(opts, input);
            }
        }

        static AdminResult Apply(BridgeArgs opts, string input)
        {
            Dictionary<string, object> map = AdminRoot.ReadConfig();
            BridgeConfig cfg = SetAccess.Current(map);
            PolicyPresent present = WritePolicyDoc.Read(cfg.WritePolicyFile);
            if (!WritePolicyDoc.Expected(opts.Value("--expect"), WritePolicyDoc.Revision(present, Idle())))
            {
                return AdminResult.Fail(AdminCli.Failed, "conflict", "写入策略已被别人修改，请重新核对后再保存");
            }
            List<PolicyDifference> differences = WritePolicyDoc.Differences(present, input);
            List<string> unconfirmed = WritePolicyDoc.Unconfirmed(differences, opts.Value("--confirm"));
            if (unconfirmed.Count > 0)
            {
                return Refuse(differences, unconfirmed);
            }
            bool changed = input != present.Document;
            bool activate = present.Path == null;
            string path = present.Path ?? Idle();
            if (changed)
            {
                Write(path, input, activate, map);
                Audit(cfg, differences, activate);
            }
            StringBuilder text = new StringBuilder(!changed ? "没有变化，未写文件"
                : (activate ? "已启用写入策略，重启服务后生效" : "已写入，服务按 reloadSeconds 生效"));
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["changed"] = changed;
            body["differences"] = Bodies(differences, text);
            body["file"] = path;
            body["activated"] = changed && activate;
            body["restart_required"] = changed && activate;
            return AdminResult.Done(body, text.ToString());
        }

        static AdminResult Refuse(List<PolicyDifference> differences, List<string> unconfirmed)
        {
            string message = "有放宽项没有确认：" + string.Join("、", unconfirmed.ToArray());
            StringBuilder text = new StringBuilder(message);
            AdminResult result = AdminResult.Fail(AdminCli.Negative, "confirm_widening", message);
            result.Body["differences"] = Bodies(differences, text);
            result.Body["unconfirmed"] = unconfirmed;
            result.Text = text.ToString();
            return result;
        }

        // 首次启用时先确认改后的 config.json 能过校验，再写策略文件和 config.json。
        static void Write(string path, string input, bool activate, Dictionary<string, object> map)
        {
            bool bom = false;
            string config = null;
            if (activate)
            {
                config = SetAccess.Edited(map, "writePolicyFile", "\"" + DefaultFile + "\"", out bom);
            }
            // .prev 只留有效的内容：现有文件缺失或无效时保留原来的上一版。
            bool good = WritePolicyDoc.Read(path).State == PolicyPresent.On;
            AdminFile.Replace(path, input, false, good ? path + AdminFile.Previous : null);
            if (config != null)
            {
                AdminFile.Replace(Paths.ConfigFile, config, bom, null);
            }
        }

        static void Audit(BridgeConfig cfg, List<PolicyDifference> differences, bool activate)
        {
            List<string> changes = new List<string>();
            List<string> widened = new List<string>();
            foreach (PolicyDifference item in differences)
            {
                changes.Add(item.Id);
                if (item.Widens)
                {
                    widened.Add(item.Id);
                }
            }
            Dictionary<string, object> fields = new Dictionary<string, object>();
            fields["changes"] = changes;
            fields["widened"] = widened;
            fields["activated"] = activate;
            AuditEvent.SetDir(cfg.AuditLog);
            AuditEvent.Write("write_policy_changed", fields);
        }

        static AdminResult Draft(BridgeArgs opts, PolicyPresent present)
        {
            string document = WritePolicyDoc.Draft(present, opts.Value("--freeze"), opts.Value("--reason"));
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["document"] = document;
            return AdminResult.Done(body, document ?? "没有启用策略，不需要解除");
        }
    }
}
