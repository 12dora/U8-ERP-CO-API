using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.ServiceProcess;

namespace U8CoManager
{
    /// <summary>经服务控制管理器查看和启停两个服务。</summary>
    public sealed class ServiceControl : IServiceControl
    {
        // API 服务停止前要等在途的写入完成。
        static readonly TimeSpan Wait = TimeSpan.FromMinutes(5);
        const int HealthMilliseconds = 5000;

        readonly Installation _place;
        readonly BridgeCommands _bridge;
        readonly ApiCommands _api;

        public ServiceControl(Installation place, BridgeCommands bridge, ApiCommands api)
        {
            _place = place;
            _bridge = bridge;
            _api = api;
        }

        string Name(ServiceKind kind)
        {
            return kind == ServiceKind.Bridge ? _place.BridgeService : _place.ApiService;
        }

        public ServiceStatus Status(ServiceKind kind)
        {
            ServiceStatus status = new ServiceStatus { State = State(kind), Version = Version(kind) };
            if (status.State == RunState.Running)
            {
                status.Healthy = kind == ServiceKind.Bridge ? BridgeHealthy() : _api.Healthy();
            }
            return status;
        }

        RunState State(ServiceKind kind)
        {
            using (ServiceController service = new ServiceController(Name(kind)))
            {
                try
                {
                    switch (service.Status)
                    {
                        case ServiceControllerStatus.Running:
                            return RunState.Running;
                        case ServiceControllerStatus.Stopped:
                            return RunState.Stopped;
                        default:
                            return RunState.Changing;
                    }
                }
                catch (InvalidOperationException)
                {
                    return RunState.Missing;
                }
            }
        }

        string Version(ServiceKind kind)
        {
            if (kind == ServiceKind.Api)
            {
                return _api.Version();
            }
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(_place.BridgeExe);
            return info.FileMajorPart + info.FileMinorPart + info.FileBuildPart == 0
                ? null : info.FileMajorPart + "." + info.FileMinorPart + "." + info.FileBuildPart;
        }

        // 健康检查路由不要求签名；服务答复了（503 除外）就算正常。
        bool BridgeHealthy()
        {
            UriBuilder address = new UriBuilder(_bridge.Address() + "/v1/health");
            address.Host = "127.0.0.1";
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(address.Uri);
            request.Proxy = null;
            request.Timeout = HealthMilliseconds;
            try
            {
                using (request.GetResponse())
                {
                    return true;
                }
            }
            catch (WebException ex)
            {
                HttpWebResponse response = ex.Response as HttpWebResponse;
                return response != null && (int)response.StatusCode < 500;
            }
        }

        public void Start(ServiceKind kind)
        {
            Change(kind, delegate(ServiceController service)
            {
                service.Start();
                service.WaitForStatus(ServiceControllerStatus.Running, Wait);
            });
        }

        public void Stop(ServiceKind kind)
        {
            Change(kind, StopNow);
        }

        public void Restart(ServiceKind kind)
        {
            Change(kind, delegate(ServiceController service)
            {
                StopNow(service);
                service.Start();
                service.WaitForStatus(ServiceControllerStatus.Running, Wait);
            });
        }

        static void StopNow(ServiceController service)
        {
            service.Stop();
            service.WaitForStatus(ServiceControllerStatus.Stopped, Wait);
        }

        void Change(ServiceKind kind, Action<ServiceController> work)
        {
            string name = Texts.Service(kind);
            using (ServiceController service = new ServiceController(Name(kind)))
            {
                try
                {
                    work(service);
                }
                catch (System.ServiceProcess.TimeoutException)
                {
                    throw new ToolException(name + " 没有在 " + Texts.Elapsed((int)Wait.TotalSeconds) + "内完成启停，请稍后刷新查看状态。");
                }
                catch (InvalidOperationException ex)
                {
                    Win32Exception reason = ex.InnerException as Win32Exception;
                    throw new ToolException(name + " 启停失败：" + (reason ?? (Exception)ex).Message);
                }
            }
        }
    }
}
