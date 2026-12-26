using System;
using System.Collections.Generic;
using System.IO;

namespace U8Co
{
    // 命令行（两种都必须用 --root 指定运行目录）：
    // --check-compat [--strict] 在前台跑一轮服务器侧探测（不登录、不探测账套库），只对照 <运行目录>\compat 下基线的服务器侧各节
    // 连同 state.json 里的自动记录（两份文件的账套库部分都不看），打印与 compat/status 相同形状的 JSON（纯 ASCII），不写任何文件；
    // --strict 时 summary 不是 ok 退出码 2。
    // 读文件时先去掉账套库部分再校验，账套库部分的问题不影响它。
    // --compat-accept [--note <备注>]：在本进程跑一轮服务器侧探测，账套库取 state.json 里各库最近一次成功的快照，写 baseline.json
    // （内容见 CompatAccept），打印各范围的条数和没读到的条目，读不了的 state.json 改名留存，审计 compat_accepted；服务器侧探测失败时拒绝（退出码 1）。运行中的服务一分钟内读到新基线。
    // 有 config.json 时按它的 u8Home、compatPatchVendors、auditLog；--u8-home 优先。
    internal static class CompatCli
    {
        public const int MaxNote = 200;

        public static bool Owns(string mode)
        {
            return mode == "--check-compat" || mode == "--compat-accept";
        }

        public static int Run(BridgeArgs opts)
        {
            if (IntPtr.Size != 4)
            {
                Console.Error.WriteLine("必须使用 32 位进程");
                return 1;
            }
            bool accept = opts.Mode == "--compat-accept";
            string note = opts.Note ?? "";
            string problem = RootProblem(opts) ?? (accept ? NoteProblem(note) : null);
            string[] vendors = null;
            if (problem == null)
            {
                problem = Prepare(opts.U8Home != null, accept, out vendors);
            }
            if (problem != null)
            {
                Console.Error.WriteLine(problem);
                return 1;
            }
            Probe(accept, vendors);
            return accept ? Accept(note) : Check(opts.Strict);
        }

        // 在本进程跑一轮服务器侧探测（不登录、不探测账套库）。--diagnose 也用。
        internal static void Probe(bool accept, string[] vendors)
        {
            CompatState.Load(false, !accept, vendors);
            CompatRound round = CompatServer.Round(vendors, CompatRun.ProbeLimitMs + 5000);
            if (round == null)
            {
                round = new CompatRound();
                round.Error = "探测超时";
            }
            CompatState.RecordServer(round, DateTime.MaxValue);
        }

        // 没给 --root 时不按缺省运行目录做，免得改错部署的基线。
        internal static string RootProblem(BridgeArgs opts)
        {
            return opts.Root == null ? opts.Mode + " 必须用 --root 指定运行目录" : null;
        }

        // 备注至多 200 字，不含控制字符。没问题返回 null。
        internal static string NoteProblem(string note)
        {
            if (note.Length > MaxNote)
            {
                return "--note 至多 " + MaxNote + " 个字符";
            }
            for (int i = 0; i < note.Length; i++)
            {
                if (char.IsControl(note[i]))
                {
                    return "--note 不能含控制字符";
                }
            }
            return null;
        }

        static string Prepare(bool keepHome, bool audit, out string[] vendors)
        {
            vendors = (string[])CompatRules.DefaultVendors.Clone();
            try
            {
                if (!File.Exists(Paths.ConfigFile))
                {
                    if (audit)
                    {
                        AuditEvent.SetDir(Paths.DefaultAuditLog);
                    }
                    return null;
                }
                BridgeConfig cfg = BridgeConfig.Load();
                if (!keepHome)
                {
                    Paths.SetU8Home(cfg.U8Home);
                }
                vendors = cfg.CompatPatchVendors;
                if (audit)
                {
                    AuditEvent.SetDir(cfg.AuditLog);
                }
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        static int Check(bool strict)
        {
            Dictionary<string, object> body = CompatState.StatusBody(false);
            Console.WriteLine(SigReport.AsciiJson(body));
            return strict && (string)body["summary"] != "ok" ? 2 : 0;
        }

        static int Accept(string note)
        {
            string problem = CompatState.ServerProblem();
            if (problem != null)
            {
                Console.Error.WriteLine("服务器侧探测失败，不接受基线：" + problem);
                return 1;
            }
            CompatAccept accept = CompatState.Accept(note);
            problem = CompatStore.Write(accept.Baseline, true);
            if (problem != null)
            {
                Console.Error.WriteLine(problem);
                return 1;
            }
            Dictionary<string, object> evt = CompatAudit.Accepted(accept);
            AuditEvent.Write("compat_accepted", evt);
            evt["ok"] = true;
            evt["accepted_at"] = accept.Baseline.AcceptedAt;
            Console.WriteLine(SigReport.AsciiJson(evt));
            problem = CompatState.StateError == null ? null : CompatStore.SetAside();
            if (problem != null)
            {
                Console.Error.WriteLine("注意：" + problem + "，自检在它能读之前不自动记录");
            }
            if (SigCheck.HealthSummary() != "ok")
            {
                Console.Error.WriteLine("注意：COM 签名自检仍报 " + SigCheck.HealthSummary() + "，接受基线后 signatures 仍为 drift");
            }
            return 0;
        }
    }
}
