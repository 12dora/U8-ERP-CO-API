using System;
using System.Collections.Generic;

namespace U8Co
{
    // --check-config：按服务启动的方式读一遍配置，说明各项的实际取值。
    // 加 --json 时只输出一行纯 ASCII 的 JSON（ok、warnings；失败时 ok、code、message），供管理工具读取。
    internal static class ConfigCheckCli
    {
        public const string Mode = "--check-config";

        public static int Run(bool json)
        {
            BridgeConfig cfg;
            List<string> lines;
            string[] warnings;
            try
            {
                cfg = Load();
                lines = Describe(cfg);
                warnings = ConfigRules.Warnings(cfg);
            }
            catch (Exception ex)
            {
                string message = AppHost.Scrub(ex.Message);
                if (json)
                {
                    Console.WriteLine(SigReport.AsciiJson(Failed(message)));
                }
                else
                {
                    Console.Error.WriteLine(message);
                }
                return 1;
            }
            if (json)
            {
                Console.WriteLine(SigReport.AsciiJson(Passed(warnings)));
                return 0;
            }
            foreach (string line in lines)
            {
                Console.WriteLine(line);
            }
            foreach (string warning in warnings)
            {
                Console.WriteLine("警告: " + warning);
            }
            return 0;
        }

        static BridgeConfig Load()
        {
            if (IntPtr.Size != 4)
            {
                throw new InvalidOperationException("必须使用 32 位进程");
            }
            HostRequirements.RequireDotNet();
            BridgeConfig cfg = BridgeConfig.Load();
            PermModuleOptions.Init();
            AccountCopyData.LoadEmbedded();
            return cfg;
        }

        static List<string> Describe(BridgeConfig cfg)
        {
            List<string> lines = new List<string>();
            lines.Add("配置有效。运行目录 " + Paths.Root + "，U8 安装目录 " + cfg.U8Home);
            lines.Add("mobilePush（移动审批推送）: " + (cfg.MobilePush ? "true" : "false"));
            lines.Add(TestAccountGate.Describe(cfg));
            lines.Add("allowMixedReturnInvoices（允许蓝红混开发票与多来源红字发票）: "
                + (cfg.AllowMixedReturnInvoices ? "true" : "false"));
            lines.Add("testAccounts（月末结账开放的测试账套）: " + string.Join(",", cfg.TestAccounts));
            lines.Add(ReadOnlyGate.Describe(cfg));
            lines.Add("permEvaluateOperators（可查询其他操作员权限的调用操作员）: "
                + string.Join(",", cfg.PermEvaluateOperators));
            lines.Add(PermCheckOps.Describe(cfg));
            lines.Add(WritePermGate.Describe(cfg));
            lines.Add(ConfigRulesTax.Describe(cfg));
            lines.Add(SaleParityConfig.Describe(cfg));
            lines.Add(SaleParityProfileConfig.Describe(cfg));
            lines.Add(AccountOpsConfig.Describe(cfg));
            lines.Add(WritePolicy.Describe(cfg));
            lines.Add(AuditLogRetention.Describe(cfg));
            lines.Add(AuditLogCompression.Describe(cfg));
            lines.Add(ComposeConfig.Describe(cfg));
            lines.AddRange(CompatRules.Describe(cfg));
            lines.AddRange(LicenseRules.Describe(cfg));
            return lines;
        }

        internal static Dictionary<string, object> Passed(string[] warnings)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = true;
            body["warnings"] = warnings;
            return body;
        }

        internal static Dictionary<string, object> Failed(string message)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = false;
            body["code"] = "config_invalid";
            body["message"] = message;
            return body;
        }
    }
}
