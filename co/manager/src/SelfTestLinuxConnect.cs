using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace U8CoManager
{
    /// <summary>「连接 Linux 主机」对话逻辑与参数解析的自检。</summary>
    public static partial class SelfTest
    {
        sealed class DeferredJobs : IJobs
        {
            public Action Next;
            public bool HoldBefore { get; set; }
            public bool HoldAfter { get; set; }

            /// <summary>Run 被调用的次数，用于核对某项工作尚未开始。</summary>
            public int Runs { get; private set; }

            public Task<T> Run<T>(Func<T> work)
            {
                Runs++;
                if (HoldBefore)
                {
                    HoldBefore = false;
                    return HoldWork(work);
                }
                bool hold = HoldAfter;
                HoldAfter = false;
                TaskCompletionSource<T> done = new TaskCompletionSource<T>();
                try
                {
                    T value = work();
                    if (!hold)
                    {
                        done.SetResult(value);
                    }
                    else
                    {
                        Next = delegate { done.TrySetResult(value); };
                    }
                }
                catch (Exception ex)
                {
                    done.SetException(ex);
                }
                return done.Task;
            }

            Task<T> HoldWork<T>(Func<T> work)
            {
                TaskCompletionSource<T> done = new TaskCompletionSource<T>();
                Next = delegate
                {
                    bool hold = HoldAfter;
                    HoldAfter = false;
                    try
                    {
                        T value = work();
                        if (!hold)
                        {
                            done.TrySetResult(value);
                        }
                        else
                        {
                            Next = delegate { done.TrySetResult(value); };
                        }
                    }
                    catch (Exception ex)
                    {
                        done.TrySetException(ex);
                    }
                };
                return done.Task;
            }
        }

        static void BuildsPairArguments()
        {
            Installation bridgeOnly = new Installation { BridgeService = "u8co", BridgeRoot = "B" };
            Line("-ClientAddress 192.0.2.20 -BridgeRoot B -BridgeServiceName u8co -Root none -Json",
                PairJson.Parameters(bridgeOnly, "192.0.2.20", false));
            Line("-ClientAddress 192.0.2.20 -TestOnly -BridgeRoot B -BridgeServiceName u8co -Root none -Json",
                PairJson.Parameters(bridgeOnly, "192.0.2.20", true));
            Installation both = new Installation { BridgeService = "u8co", BridgeRoot = "B", ApiService = "u8co-api", ApiRoot = "A" };
            Line("-ClientAddress 192.0.2.20 -BridgeRoot B -BridgeServiceName u8co -Root A -ServiceName u8co-api -Json",
                PairJson.Parameters(both, "192.0.2.20", false));
            Same("192.0.2.20", PairJson.ClientAddress(" 192.0.2.20 "));
        }

        static void ReadsPairEvents()
        {
            PairEvent ok = PairJson.ReadEvent(JsonMap.Parse("{\"event\":\"check\",\"level\":\"ok\",\"text\":\"服务运行中\"}"));
            PairEvent warn = PairJson.ReadEvent(JsonMap.Parse("{\"event\":\"check\",\"level\":\"warn\",\"text\":\"ping 无应答\"}"));
            PairEvent fail = PairJson.ReadEvent(JsonMap.Parse("{\"event\":\"check\",\"level\":\"fail\",\"text\":\"端口不可用\"}"));
            Same("Check|Good|服务运行中|Warn|Bad",
                ok.Kind + "|" + ok.Check.Level + "|" + ok.Check.Text + "|" + warn.Check.Level + "|" + fail.Check.Level);
            PairEvent waiting = PairJson.ReadEvent(JsonMap.Parse(
                "{\"event\":\"waiting\",\"code\":\"" + Sample.AuthCode + "\",\"address\":\"192.0.2.10:18089\",\"client\":\"192.0.2.20\",\"expires_in\":600}"));
            Same("Waiting|" + Sample.AuthCode + "|192.0.2.10:18089|192.0.2.20|600",
                waiting.Kind + "|" + waiting.Code + "|" + waiting.Address + "|" + waiting.Client + "|" + waiting.ExpiresIn);
            Same("True|True", (PairJson.ReadEvent(JsonMap.Parse("{\"ok\":true}")) == null) + "|" + (PairJson.ReadEvent(null) == null));
        }

        static void FindsClientConnection()
        {
            PeerReport report = new Sample { Remote = "mixed" }.Peers();
            ConnectionRow good = Connections.ForClient(report, "192.0.2.10");
            ConnectionRow skew = Connections.ForClient(report, "192.0.2.13");
            ConnectionRow ipv6 = Connections.ForClient(report, "2001:DB8:1234:5678:9ABC:DEF0:1234:5678");
            ConnectionRow missing = Connections.ForClient(report, "192.0.2.99");
            Same("Good|正常|Bad|时间偏差 312 秒|Bad|True",
                good.Level + "|" + good.StateText + "|" + skew.Level + "|" + skew.StateText + "|" + ipv6.Level + "|" + (missing == null));
        }

        static void TransitionsLinuxConnectStates()
        {
            DeferredJobs jobs = new DeferredJobs();
            DateTime t0 = PeerNow;
            PeerReport current = new PeerReport { Now = t0, Peers = new PeerInfo[0] };
            Sample sample = new Sample { Api = false, Events = false, PeersAction = delegate { return current; } };
            ShellViewModel shell = new ShellViewModel(sample, jobs, new SampleDesktop());
            LinuxConnectDialog dialog = new LinuxConnectDialog(shell, shell.Backend, " 192.0.2.10 ", null);
            shell.Open(dialog);
            Same("Idle|192.0.2.10|True|True|生成授权码",
                dialog.State + "|" + dialog.Address + "|" + dialog.AcceptCommand.CanExecute(null) + "|" + dialog.Test.CanExecute(null) + "|" + dialog.AcceptLabel);
            jobs.HoldAfter = true;
            dialog.AcceptCommand.Execute(null);
            Same("Waiting|等待 Linux 主机连接|剩余 10 分 0 秒|" + Sample.AuthCode + "|复制|True|False|4|重新生成授权码",
                dialog.State + "|" + dialog.StateText + "|" + dialog.RemainingText + "|" + dialog.AuthCode + "|" + dialog.CopyText + "|"
                + dialog.AcceptCommand.CanExecute(null) + "|" + dialog.Test.CanExecute(null) + "|" + dialog.Checks.Count + "|" + dialog.AcceptLabel);
            shell.Tick();
            Same("剩余 9 分 59 秒", dialog.RemainingText);
            dialog.Copy.Execute(null);
            Same("已复制", dialog.CopyText);
            jobs.Next();
            Same("Verifying|已授权，正在测试连接|False|False|True",
                dialog.State + "|" + dialog.StateText + "|" + dialog.HasCode + "|" + dialog.Test.CanExecute(null) + "|" + dialog.AcceptCommand.CanExecute(null));
            current = LinuxPeerReport(t0.AddSeconds(10), t0.AddSeconds(8), t0.AddSeconds(8), null, null);
            TickTimes(shell, 3);
            Same("Connected|连接正常|Good|True|True",
                dialog.State + "|" + dialog.StateText + "|" + dialog.StateLevel + "|" + dialog.AcceptCommand.CanExecute(null) + "|" + dialog.Test.CanExecute(null));
        }

        static void CancelsLinuxConnectOnCloseAndEdit()
        {
            DeferredJobs jobs = new DeferredJobs();
            CancellationToken observed = CancellationToken.None;
            Sample sample = new Sample { Api = false, Events = false };
            sample.PairAction = delegate(string client, bool testOnly, Action<PairEvent> onEvent, CancellationToken cancel)
            {
                observed = cancel;
                onEvent(PairWaiting("A", client));
            };
            ShellViewModel shell = new ShellViewModel(sample, jobs, new SampleDesktop());
            LinuxConnectDialog dialog = new LinuxConnectDialog(shell, shell.Backend, "192.0.2.10", null);
            shell.Open(dialog);
            jobs.HoldAfter = true;
            dialog.AcceptCommand.Execute(null);
            Same("Waiting|False", dialog.State + "|" + observed.IsCancellationRequested);
            dialog.Address = "192.0.2.11";
            Same("Idle|True|False|生成授权码", dialog.State + "|" + observed.IsCancellationRequested + "|" + dialog.HasCode + "|" + dialog.AcceptLabel);
            jobs.HoldAfter = true;
            dialog.AcceptCommand.Execute(null);
            Same("Preparing|True", dialog.State + "|" + observed.IsCancellationRequested);
            jobs.Next();
            Same("Waiting|False", dialog.State + "|" + observed.IsCancellationRequested);
            shell.CloseDialog();
            Same("True", observed.IsCancellationRequested.ToString());
            jobs.Next();
            Same("Waiting", dialog.State.ToString());
        }

        static void HandlesLinuxConnectFailuresAndTest()
        {
            Sample sample = new Sample { Api = false, Events = false, Remote = "mixed" };
            ShellViewModel shell = new ShellViewModel(sample, new SampleJobs(), new SampleDesktop());
            LinuxConnectDialog dialog = new LinuxConnectDialog(shell, shell.Backend, "", null);
            shell.Open(dialog);
            dialog.AcceptCommand.Execute(null);
            Same("Idle|请填写一个 IP 地址。", dialog.State + "|" + dialog.Error);
            dialog.Address = "192.0.2.13";
            dialog.Test.Execute(null);
            Same("Failed|时间偏差 312 秒|Bad|False", dialog.State + "|" + dialog.StateText + "|" + dialog.StateLevel + "|" + dialog.HasCode);
            dialog.Address = "192.0.2.10";
            dialog.Test.Execute(null);
            Same("Connected|连接正常|Good", dialog.State + "|" + dialog.StateText + "|" + dialog.StateLevel);
            dialog.Address = "192.0.2.99";
            dialog.Test.Execute(null);
            Same("Failed|未连接过|Warn", dialog.State + "|" + dialog.StateText + "|" + dialog.StateLevel);
            sample.PairAction = delegate(string client, bool testOnly, Action<PairEvent> onEvent, CancellationToken cancel)
            {
                throw new ToolException("授权码已过期。", "expired");
            };
            dialog.AcceptCommand.Execute(null);
            Same("Failed|授权码已过期|请单击「重新生成授权码」。|Warn|False",
                dialog.State + "|" + dialog.StateText + "|" + dialog.StateDetail + "|" + dialog.StateLevel + "|" + dialog.HasCode);
        }

        static void RequiresFreshProbeAfterPairing()
        {
            DateTime t0 = PeerNow;
            Same("True|Good|True|Bad",
                (Connections.ForClient(LinuxPeerReport(t0.AddSeconds(2), t0, t0, null, null), "192.0.2.10", t0) == null) + "|"
                + Connections.ForClient(LinuxPeerReport(t0.AddSeconds(2), t0.AddSeconds(1), t0.AddSeconds(1), null, null), "192.0.2.10", t0).Level + "|"
                + (Connections.ForClient(LinuxPeerReport(t0.AddSeconds(2), t0.AddSeconds(1), null, null, null), "192.0.2.10", t0) == null) + "|"
                + Connections.ForClient(LinuxPeerReport(t0.AddSeconds(6), t0.AddSeconds(1), t0.AddSeconds(5), "signature", t0.AddSeconds(5)), "192.0.2.10", t0).Level);

            PeerReport current = LinuxPeerReport(t0, t0.AddSeconds(-10), t0.AddSeconds(-10), null, null);
            Sample sample = new Sample { Api = false, Events = false, PeersAction = delegate { return current; } };
            ShellViewModel shell = new ShellViewModel(sample, new SampleJobs(), new SampleDesktop());
            LinuxConnectDialog dialog = new LinuxConnectDialog(shell, shell.Backend, "192.0.2.10", null);
            shell.Open(dialog);
            dialog.AcceptCommand.Execute(null);
            Same("Verifying", dialog.State.ToString());
            current = LinuxPeerReport(t0.AddSeconds(3), t0.AddSeconds(2), null, null, null);
            TickTimes(shell, 3);
            Same("Verifying", dialog.State.ToString());
            current = LinuxPeerReport(t0.AddSeconds(6), t0.AddSeconds(2), t0.AddSeconds(5), "signature", t0.AddSeconds(5));
            TickTimes(shell, 176);
            Same("Verifying", dialog.State.ToString());
            shell.Tick();
            Same("Failed|Bad|连接密钥不一致", dialog.State + "|" + dialog.StateLevel + "|" + dialog.StateText);

            current = LinuxPeerReport(t0, null, null, null, null);
            dialog.AcceptCommand.Execute(null);
            current = LinuxPeerReport(t0.AddSeconds(15), t0.AddSeconds(12), t0.AddSeconds(12), null, null);
            TickTimes(shell, 3);
            Same("Connected|Good|连接正常", dialog.State + "|" + dialog.StateLevel + "|" + dialog.StateText);
        }

        static void DisablesTestWhilePairingOrVerifying()
        {
            DeferredJobs jobs = new DeferredJobs();
            int calls = 0;
            CancellationToken observed = CancellationToken.None;
            DateTime t0 = PeerNow;
            Sample sample = new Sample { Api = false, Events = false, PeersAction = delegate { return new PeerReport { Now = t0, Peers = new PeerInfo[0] }; } };
            sample.PairAction = delegate(string client, bool testOnly, Action<PairEvent> onEvent, CancellationToken cancel)
            {
                calls++;
                observed = cancel;
                if (!testOnly)
                {
                    onEvent(PairWaiting("A", client));
                }
            };
            ShellViewModel shell = new ShellViewModel(sample, jobs, new SampleDesktop());
            LinuxConnectDialog dialog = new LinuxConnectDialog(shell, shell.Backend, "192.0.2.10", null);
            shell.Open(dialog);
            Same("True", dialog.Test.CanExecute(null).ToString());
            jobs.HoldBefore = true;
            dialog.AcceptCommand.Execute(null);
            Same("Preparing|False|False|False|False", dialog.State + "|" + dialog.Test.CanExecute(null) + "|" + dialog.AcceptCommand.CanExecute(null)
                + "|" + dialog.CancelCommand.CanExecute(null) + "|" + dialog.CanEditAddress);
            dialog.Test.Execute(null);
            Same("Preparing|0", dialog.State + "|" + calls);
            jobs.HoldAfter = true;
            jobs.Next();
            Same("Waiting|False|1", dialog.State + "|" + dialog.Test.CanExecute(null) + "|" + calls);
            dialog.Test.Execute(null);
            Same("Waiting|False|True|1|True", dialog.State + "|" + observed.IsCancellationRequested + "|" + dialog.HasCode + "|" + calls
                + "|" + dialog.CancelCommand.CanExecute(null));
            jobs.Next();
            Same("Verifying|False", dialog.State + "|" + dialog.Test.CanExecute(null));
            dialog.Test.Execute(null);
            Same("Verifying|1", dialog.State + "|" + calls);

            LinuxConnectDialog testing = new LinuxConnectDialog(shell, shell.Backend, "192.0.2.10", null);
            shell.Open(testing);
            jobs.HoldBefore = true;
            testing.Test.Execute(null);
            Same("Testing|False|False|True", testing.State + "|" + testing.Test.CanExecute(null) + "|" + testing.AcceptCommand.CanExecute(null)
                + "|" + testing.CancelCommand.CanExecute(null));
            testing.Test.Execute(null);
            jobs.Next();
            Same("2", calls.ToString());
        }

        static void KeepsAllowedHostInAccessPage()
        {
            AccessSettings savedBefore = null;
            AccessSettings savedAfter = null;
            Sample sample = new Sample
            {
                Api = false, Events = false, Remote = "none",
                AccessSaveAction = delegate(AccessSettings before, AccessSettings after)
                {
                    savedBefore = before;
                    savedAfter = after;
                }
            };
            ShellViewModel shell = new ShellViewModel(sample, new SampleJobs(), new SampleDesktop());
            AccessViewModel access = shell.Show<AccessViewModel>();
            access.Accounts[1].Mode = 1;
            access.BridgeClients.Put("192.0.2.30");
            Same("True", access.Dirty.ToString());
            access.OpenLinuxConnect("192.0.2.20");
            shell.Dialog.AcceptCommand.Execute(null);
            Same("127.0.0.1,192.0.2.30,192.0.2.20|True", ClientText(access.BridgeClients) + "|" + access.Dirty);
            access.Save.Execute(null);
            string diff = string.Join(";", ((ConfirmDialog)shell.Dialog).Items);
            Same("False|True", diff.Contains("192.0.2.20") + "|" + diff.Contains("192.0.2.30"));
            shell.Dialog.AcceptCommand.Execute(null);
            Same("127.0.0.1,192.0.2.20|127.0.0.1,192.0.2.30,192.0.2.20",
                string.Join(",", savedBefore.BridgeClients.ToArray()) + "|" + string.Join(",", savedAfter.BridgeClients.ToArray()));
            KeepsAllowedHostFromGuideAndDuringLoad();
        }

        static void KeepsAllowedHostFromGuideAndDuringLoad()
        {
            Sample clean = new Sample { Api = false, Events = false, Remote = "none" };
            ShellViewModel shell = new ShellViewModel(clean, new SampleJobs(), new SampleDesktop());
            AccessViewModel access = shell.Show<AccessViewModel>();
            access.OpenLinuxConnect("192.0.2.21");
            shell.Dialog.AcceptCommand.Execute(null);
            Same("127.0.0.1,192.0.2.21|False", ClientText(access.BridgeClients) + "|" + access.Dirty);
            shell.Open(new GuideDialog(shell));
            ((GuideDialog)shell.Dialog).ConnectLinux.Execute(null);
            LinuxConnectDialog fromGuide = (LinuxConnectDialog)shell.Dialog;
            fromGuide.Address = "192.0.2.22";
            fromGuide.AcceptCommand.Execute(null);
            Same("127.0.0.1,192.0.2.21,192.0.2.22|False", ClientText(access.BridgeClients) + "|" + access.Dirty);

            DeferredJobs jobs = new DeferredJobs { HoldBefore = true };
            ShellViewModel loading = new ShellViewModel(new Sample { Api = false, Events = false, Remote = "none" }, jobs, new SampleDesktop());
            AccessViewModel pending = loading.Show<AccessViewModel>();
            Action finishLoad = jobs.Next;
            pending.OpenLinuxConnect("192.0.2.23");
            loading.Dialog.AcceptCommand.Execute(null);
            finishLoad();
            Same("127.0.0.1,192.0.2.23|False", ClientText(pending.BridgeClients) + "|" + pending.Dirty);
        }

        static void WarnsBeforeGeneratingAuthCode()
        {
            ShellViewModel shell = new ShellViewModel(new Sample { Api = false, Events = false }, new SampleJobs(), new SampleDesktop());
            AccessViewModel access = shell.Show<AccessViewModel>();
            access.OpenLinuxConnect(null);
            LinuxConnectDialog dialog = (LinuxConnectDialog)shell.Dialog;
            Same("True|True", dialog.Intro.Contains("允许该主机访问") + "|" + dialog.Intro.Contains("重新启动 U8 连接服务"));
            List<Scene> scenes = new List<Scene>();
            LinuxConnectScenes.Add(scenes);
            Scene idle = scenes.Find(delegate(Scene s) { return s.Name == "dialog-linux-idle"; });
            LinuxConnectDialog rendered = (LinuxConnectDialog)idle.Build().Dialog;
            Same(dialog.Intro, rendered.Intro);
        }

        static void ReissuesLinuxCodeAnyTime()
        {
            DeferredJobs jobs = new DeferredJobs();
            List<Action<PairEvent>> emitters = new List<Action<PairEvent>>();
            List<CancellationToken> tokens = new List<CancellationToken>();
            bool expire = false;
            DateTime t0 = PeerNow;
            Sample sample = new Sample { Api = false, Events = false, PeersAction = delegate { return new PeerReport { Now = t0, Peers = new PeerInfo[0] }; } };
            sample.PairAction = delegate(string client, bool testOnly, Action<PairEvent> onEvent, CancellationToken cancel)
            {
                emitters.Add(onEvent);
                tokens.Add(cancel);
                if (expire)
                {
                    throw new ToolException("授权码已过期。", "expired");
                }
                onEvent(PairWaiting("CODE-" + emitters.Count, client));
            };
            ShellViewModel shell = new ShellViewModel(sample, jobs, new SampleDesktop());
            LinuxConnectDialog dialog = new LinuxConnectDialog(shell, shell.Backend, "192.0.2.10", null);
            shell.Open(dialog);
            jobs.HoldAfter = true;
            dialog.AcceptCommand.Execute(null);
            Same("Waiting|CODE-1|True", dialog.State + "|" + dialog.AuthCode + "|" + dialog.AcceptCommand.CanExecute(null));
            int runs = jobs.Runs;
            dialog.AcceptCommand.Execute(null);
            Same("Preparing|True|False|0", dialog.State + "|" + tokens[0].IsCancellationRequested + "|" + dialog.HasCode + "|" + (jobs.Runs - runs));
            jobs.HoldAfter = true;
            jobs.Next();
            Same("Waiting|CODE-2|1|重新生成授权码", dialog.State + "|" + dialog.AuthCode + "|" + (jobs.Runs - runs) + "|" + dialog.AcceptLabel);
            emitters[0](PairWaiting("OLD", "192.0.2.10"));
            Same("CODE-2", dialog.AuthCode);
            jobs.Next();
            Same("Verifying|True|True", dialog.State + "|" + dialog.AcceptCommand.CanExecute(null) + "|" + dialog.StateDetail.Contains("请重新生成"));
            jobs.HoldAfter = true;
            dialog.AcceptCommand.Execute(null);
            Same("Waiting|CODE-3", dialog.State + "|" + dialog.AuthCode);
            expire = true;
            dialog.AcceptCommand.Execute(null);
            jobs.Next();
            Same("Failed|授权码已过期|True|重新生成授权码", dialog.State + "|" + dialog.StateText + "|" + dialog.AcceptCommand.CanExecute(null) + "|" + dialog.AcceptLabel);
            expire = false;
            jobs.HoldAfter = true;
            dialog.AcceptCommand.Execute(null);
            Same("Waiting|CODE-5|5", dialog.State + "|" + dialog.AuthCode + "|" + emitters.Count);
            dialog.Address = "192.0.2.11";
            Same("Idle|生成授权码", dialog.State + "|" + dialog.AcceptLabel);
        }

        static PairEvent PairWaiting(string code, string client)
        {
            return new PairEvent { Kind = PairEventKind.Waiting, Code = code, Address = "192.0.2.10:18089", Client = client, ExpiresIn = 600 };
        }

        static PeerReport LinuxPeerReport(DateTime now, DateTime? accepted, DateTime? probe, string problem, DateTime? problemTime)
        {
            DateTime? contact = problemTime != null && (accepted == null || problemTime > accepted) ? problemTime : accepted;
            PeerInfo peer = new PeerInfo
            {
                Address = "192.0.2.10", Allowed = true, Client = "u8co-api/" + Sample.Release,
                Contact = contact, Accepted = accepted, Probe = probe, Problem = problem, ProblemTime = problemTime
            };
            return new PeerReport { Now = now, Peers = new PeerInfo[] { peer } };
        }

        static string ClientText(ClientList list)
        {
            List<string> items = new List<string>();
            list.CopyTo(items);
            return string.Join(",", items.ToArray());
        }

        static void TickTimes(ShellViewModel shell, int count)
        {
            for (int i = 0; i < count; i++)
            {
                shell.Tick();
            }
        }
    }
}
