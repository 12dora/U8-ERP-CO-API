using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace U8Co
{
    // 在单独的后台 STA 线程（低优先级）上跑一段探测，最多等 waitMs。超时返回 false，线程留在后台自己跑完，
    // 它写进自己那个对象的结果不再被采用。被放弃的线程里正在进行的 COM / ADO 调用要等组件或驱动自己返回才结束。
    internal static class CompatRun
    {
        public const int ProbeLimitMs = 120000;
        // 剩余时间不到这么多就不再开始新的一步（子线程、一条语句）。
        public const int MinStartMs = 2000;

        public static bool Bounded(string name, ThreadStart body, int waitMs, out Thread thread)
        {
            thread = new Thread(body);
            thread.IsBackground = true;
            thread.Name = name;
            thread.Priority = ThreadPriority.BelowNormal;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return thread.Join(Math.Max(0, waitMs));
        }
    }

    // 服务器侧探测一轮：各节清单。同一时刻只跑一轮（Gate）；上一轮超时、线程还没结束时，这一轮直接记失败（上一轮仍未结束）。
    // 子线程只把结果写进这一轮自己的 Probe；父线程等到它结束才采用。每一轮在 Gate 里取一个递增的编号；
    // SigCheck 的结果（健康检查 signatures、meta features.signatures 照旧从 SigCheck 取）由 CompatState 发布这一轮时更新
    // （PublishSig），比已发布的那轮旧的、或过了调用方截止时刻的轮次连同签名结果一起丢掉。
    internal static class CompatServer
    {
        static readonly object Gate = new object();
        static Thread _straggler;
        static long _seq;

        // 等不到 Gate（另一轮正在跑）返回 null。
        public static CompatRound Round(string[] vendors, int waitMs)
        {
            Stopwatch watch = Stopwatch.StartNew();
            if (!Monitor.TryEnter(Gate, Math.Max(0, waitMs)))
            {
                return null;
            }
            try
            {
                int left = waitMs - (int)watch.ElapsedMilliseconds;
                CompatRound round = RoundLocked(vendors, Math.Min(CompatRun.ProbeLimitMs, left));
                round.DurationMs = watch.ElapsedMilliseconds;
                return round;
            }
            finally
            {
                Monitor.Exit(Gate);
            }
        }

        static CompatRound RoundLocked(string[] vendors, int limitMs)
        {
            CompatRound round = new CompatRound();
            round.Id = ++_seq;
            if (_straggler != null && _straggler.IsAlive)
            {
                return Failed(round, vendors, "上一轮仍未结束");
            }
            if (limitMs < CompatRun.MinStartMs)
            {
                return TimedOut(round, vendors);
            }
            Probe probe = new Probe(vendors);
            Thread thread;
            if (!CompatRun.Bounded("u8co-compat-probe", probe.Run, limitMs, out thread))
            {
                _straggler = thread;
                return TimedOut(round, vendors);
            }
            if (probe.Error != null)
            {
                return Failed(round, vendors, probe.Error);
            }
            round.SigEntries = probe.SigEntries;
            round.SigError = probe.SigError;
            round.Sections = probe.Sections;
            round.CheckedAt = CompatTime.Now();
            return round;
        }

        static CompatRound TimedOut(CompatRound round, string[] vendors)
        {
            round.TimedOut = true;
            return Failed(round, vendors, "探测超时");
        }

        // 整轮失败：这一轮应有的各节都记失败。
        static CompatRound Failed(CompatRound round, string[] vendors, string error)
        {
            round.Error = error;
            round.Sections = Names(vendors).ConvertAll<CompatScope>(
                delegate(string name) { return CompatScope.Failed(name, error); });
            return round;
        }

        // 发布这一轮时更新 SigCheck（CompatState 持 Mutate 时调用，只做内存操作）；返回要写的 signature_check 审计，没有为 null。
        // 整轮失败、超时：还没有结果时记 unknown，已有的保留。
        internal static Dictionary<string, object> PublishSig(CompatRound round)
        {
            if (round.Error != null)
            {
                return SigCheck.FailIfPending();
            }
            return round.SigError != null ? SigCheck.Fail(round.SigError) : SigCheck.Record(round.SigEntries);
        }

        // 这一轮应有的节，按 CompatSections.Names 的顺序；compatPatchVendors 为空数组时没有 patches 节。
        internal static List<string> Names(string[] vendors)
        {
            List<string> names = new List<string>(CompatSections.Names);
            if (vendors == null || vendors.Length == 0)
            {
                names.Remove(CompatSections.Patches);
            }
            return names;
        }

        // 签名核对的结果（entries）或它的异常（sigError）由调用方先跑出来。
        internal static List<CompatScope> Build(string[] vendors, List<SigEntry> entries, Exception sigError)
        {
            List<CompatScope> list = new List<CompatScope>();
            list.Add(sigError != null
                ? CompatScope.Failed(CompatSections.Signatures, "探测出错 " + sigError.GetType().Name)
                : CompatSections.FromSignatures(entries));
            list.Add(CompatSections.Guard(CompatSections.Components, CompatSections.ComponentItems));
            list.Add(CompatSections.Guard(CompatSections.Assemblies, CompatAssemblies.AssemblyItems));
            list.Add(CompatSections.Guard(CompatSections.Eai, CompatAssemblies.EaiItems));
            if (vendors != null && vendors.Length > 0)
            {
                list.Add(CompatSections.Guard(CompatSections.Patches, CompatPatches.Read));
            }
            return list;
        }

        sealed class Probe
        {
            readonly string[] _vendors;
            public volatile List<CompatScope> Sections;
            public volatile List<SigEntry> SigEntries;
            public volatile Exception SigError;
            public volatile string Error;

            public Probe(string[] vendors)
            {
                _vendors = vendors;
            }

            public void Run()
            {
                try
                {
                    List<SigEntry> entries = null;
                    Exception sigError = null;
                    try
                    {
                        entries = SigCheck.RunAll();
                    }
                    catch (Exception ex)
                    {
                        sigError = ex;
                    }
                    Sections = Build(_vendors, entries, sigError);
                    SigEntries = entries;
                    SigError = sigError;
                }
                catch (Exception ex)
                {
                    Error = "探测出错 " + ex.GetType().Name;
                }
            }
        }
    }
}
