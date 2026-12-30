using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace U8CoManager
{
    /// <summary>「连接 Linux 主机」对话框各个状态的示例画面。</summary>
    public static class LinuxConnectScenes
    {
        sealed class HoldAfterJobs : IJobs
        {
            public bool HoldNext { get; set; }

            public Task<T> Run<T>(Func<T> work)
            {
                bool hold = HoldNext;
                HoldNext = false;
                TaskCompletionSource<T> done = new TaskCompletionSource<T>();
                try
                {
                    T value = work();
                    if (!hold)
                    {
                        done.SetResult(value);
                    }
                }
                catch (Exception ex)
                {
                    done.SetException(ex);
                }
                return done.Task;
            }
        }

        public static void Add(List<Scene> list)
        {
            AddDialog(list, "dialog-linux-idle", new Sample { Api = false, Events = false }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Open(shell, null);
            });
            AddDialog(list, "dialog-linux-preparing", new Sample { Api = false, Events = false }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                LinuxConnectDialog dialog = Open(shell, "192.0.2.20");
                jobs.Hold = true;
                dialog.AcceptCommand.Execute(null);
            });
            AddWaiting(list);
            AddDialog(list, "dialog-linux-verifying", new Sample { Api = false, Events = false, Remote = "mixed" }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Open(shell, "192.0.2.15").AcceptCommand.Execute(null);
            });
            AddConnected(list);
            AddDialog(list, "dialog-linux-testing", new Sample { Api = false, Events = false }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                LinuxConnectDialog dialog = Open(shell, "192.0.2.20");
                jobs.Hold = true;
                dialog.Test.Execute(null);
            });
            AddFailedScenes(list);
        }

        static void AddWaiting(List<Scene> list)
        {
            list.Add(new Scene
            {
                Name = "dialog-linux-waiting",
                Build = delegate
                {
                    HoldAfterJobs jobs = new HoldAfterJobs();
                    ShellViewModel shell = new ShellViewModel(new Sample { Api = false, Events = false }, jobs, new SampleDesktop());
                    shell.Page = Scenes.Page<AccessViewModel>(shell);
                    LinuxConnectDialog dialog = Open(shell, "192.0.2.20");
                    jobs.HoldNext = true;
                    dialog.AcceptCommand.Execute(null);
                    for (int i = 0; i < 12; i++)
                    {
                        shell.Tick();
                    }
                    return shell;
                }
            });
        }

        static void AddConnected(List<Scene> list)
        {
            list.Add(new Scene
            {
                Name = "dialog-linux-connected",
                Build = delegate
                {
                    DateTime start = new DateTime(2026, 1, 15, 2, 45, 0, DateTimeKind.Utc);
                    int calls = 0;
                    Sample sample = new Sample { Api = false, Events = false };
                    sample.PeersAction = delegate
                    {
                        calls++;
                        DateTime now = start.AddSeconds(calls == 1 ? 0 : 12);
                        DateTime? seen = calls == 1 ? (DateTime?)null : now;
                        PeerInfo peer = new PeerInfo
                        {
                            Address = "192.0.2.20", Allowed = true, Client = "u8co-api/" + Sample.Release,
                            Contact = seen, Accepted = seen, Probe = seen
                        };
                        return new PeerReport { Now = now, Peers = new PeerInfo[] { peer } };
                    };
                    ShellViewModel shell = new ShellViewModel(sample, new SampleJobs(), new SampleDesktop());
                    shell.Page = Scenes.Page<AccessViewModel>(shell);
                    Open(shell, "192.0.2.20").AcceptCommand.Execute(null);
                    for (int i = 0; i < 3; i++)
                    {
                        shell.Tick();
                    }
                    return shell;
                }
            });
        }

        static void AddFailedScenes(List<Scene> list)
        {
            Sample checkFail = new Sample { Api = false, Events = false };
            checkFail.PairAction = delegate(string client, bool testOnly, Action<PairEvent> onEvent, CancellationToken cancel)
            {
                onEvent(new PairEvent { Kind = PairEventKind.Check, Check = new CheckItem("", Level.Good, "U8 连接服务正在运行") });
                onEvent(new PairEvent { Kind = PairEventKind.Check, Check = new CheckItem("", Level.Bad, "U8 连接服务仅监听本机地址（http://127.0.0.1:18089/u8co/），其他计算机无法连接") });
                throw new ToolException("U8 连接服务仅监听本机地址，其他计算机无法连接。请按安装说明重新配置监听地址。");
            };
            AddDialog(list, "dialog-linux-failed-check", checkFail, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Open(shell, "192.0.2.20").AcceptCommand.Execute(null);
            });

            AddDialog(list, "dialog-linux-failed-peer", new Sample { Api = false, Events = false, Remote = "mixed" }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Open(shell, "192.0.2.13").Test.Execute(null);
            });

            Sample expired = new Sample { Api = false, Events = false };
            expired.PairAction = delegate(string client, bool testOnly, Action<PairEvent> onEvent, CancellationToken cancel)
            {
                onEvent(new PairEvent { Kind = PairEventKind.Check, Check = new CheckItem("", Level.Good, "U8 连接服务正在运行") });
                onEvent(new PairEvent { Kind = PairEventKind.Check, Check = new CheckItem("", Level.Good, "监听地址可供其他计算机访问") });
                onEvent(new PairEvent { Kind = PairEventKind.Waiting, Code = Sample.AuthCode, Client = client, ExpiresIn = 600 });
                throw new ToolException("授权码已过期。", "expired");
            };
            AddDialog(list, "dialog-linux-expired", expired, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Open(shell, "192.0.2.20").AcceptCommand.Execute(null);
            });
        }

        static void AddDialog(List<Scene> list, string name, Sample sample, Action<ShellViewModel, SampleJobs> then)
        {
            Scenes.Add<AccessViewModel>(list, name, sample, then);
        }

        static LinuxConnectDialog Open(ShellViewModel shell, string address)
        {
            ((AccessViewModel)shell.Page).OpenLinuxConnect(address);
            return (LinuxConnectDialog)shell.Dialog;
        }
    }

    public sealed partial class Sample
    {
        /// <summary>api/tests/connection_vectors.json 中 192.0.2.10:18089 的授权码。</summary>
        public const string AuthCode = "053A-KG00-0853-SHTB-MXEH-5J7X-Y8S0-5ZHC";

        public Action<string, bool, Action<PairEvent>, CancellationToken> PairAction;

        public void PairConnection(string clientAddress, bool testOnly, Action<PairEvent> onEvent, CancellationToken cancel)
        {
            if (PairAction != null)
            {
                PairAction(clientAddress, testOnly, onEvent, cancel);
                return;
            }
            Check();
            if (onEvent == null)
            {
                return;
            }
            onEvent(new PairEvent { Kind = PairEventKind.Check, Check = new CheckItem("", Level.Good, "U8 连接服务正在运行") });
            onEvent(new PairEvent { Kind = PairEventKind.Check, Check = new CheckItem("", Level.Good, "监听地址可供其他计算机访问") });
            onEvent(new PairEvent { Kind = PairEventKind.Check, Check = new CheckItem("", Level.Good, "本机到 " + clientAddress + " 的地址：192.0.2.10") });
            onEvent(new PairEvent { Kind = PairEventKind.Check, Check = new CheckItem("", Level.Warn, "未收到 " + clientAddress + " 的 ping 应答（部分主机禁用 ICMP，不影响连接）") });
            if (!testOnly)
            {
                onEvent(new PairEvent
                {
                    Kind = PairEventKind.Waiting,
                    Code = AuthCode,
                    Address = "192.0.2.10:18089",
                    Client = clientAddress,
                    ExpiresIn = 600
                });
            }
        }
    }
}
