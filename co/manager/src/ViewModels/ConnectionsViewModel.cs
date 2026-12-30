using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace U8CoManager
{
    /// <summary>概览页的连接情况。页面显示期间定时重新读取，只更新这一段。</summary>
    public sealed class ConnectionsViewModel : Observable
    {
        const int RefreshSeconds = 30;

        sealed class Snapshot
        {
            public List<ConnectionRow> Rows = new List<ConnectionRow>();
            public string Text;
        }

        readonly ShellViewModel _shell;
        Snapshot _data = Only("正在读取");
        int _asked;
        int _seconds;
        bool _reading;

        public ConnectionsViewModel(ShellViewModel shell)
        {
            _shell = shell;
        }

        public string Title
        {
            get { return _shell.Backend != null && _shell.Backend.Installation.HasBridge ? "API 服务的连接" : "连接状态"; }
        }

        public List<ConnectionRow> Rows
        {
            get { return _data.Rows; }
        }

        /// <summary>没有行时显示的一句话。</summary>
        public string Text
        {
            get { return _data.Text; }
        }

        public bool HasText
        {
            get { return _data.Text != null; }
        }

        public void Reset()
        {
            _asked++;
            _reading = false;
            Show(Only("正在读取"));
        }

        /// <summary>页面显示期间每秒调用一次。上一次还没读完，或正在改动系统时不读。</summary>
        public void Tick()
        {
            _seconds++;
            if (_seconds >= RefreshSeconds && !_reading && !_shell.Busy)
            {
                PageViewModel.Forget(Refresh());
            }
        }

        /// <summary>重新读取；只采用最后一次的结果。</summary>
        public async Task Refresh()
        {
            Backend backend = _shell.Backend;
            int asked = ++_asked;
            _seconds = 0;
            _reading = true;
            Snapshot data;
            try
            {
                data = await _shell.Jobs.Run(delegate { return Read(backend); });
            }
            catch (Exception ex)
            {
                data = Only("未能读取连接状态，稍后将自动重试。原因：" + PageViewModel.Message(ex));
            }
            if (asked == _asked)
            {
                _reading = false;
                Show(data);
            }
        }

        void Show(Snapshot data)
        {
            _data = data;
            Changed("Title", "Rows", "Text", "HasText");
        }

        static Snapshot Only(string text)
        {
            return new Snapshot { Text = text };
        }

        static Snapshot Read(Backend backend)
        {
            Snapshot data = new Snapshot();
            if (!backend.Installation.HasBridge)
            {
                ConnectionRow row = Connections.Row(backend.Api.BridgeLink());
                if (row == null)
                {
                    return Only("API 服务无应答。请确认服务正在运行；若仍无应答，请在「诊断」页检查。");
                }
                data.Rows.Add(row);
                return data;
            }
            if (backend.Services.Status(ServiceKind.Bridge).State != RunState.Running)
            {
                return Only("U8 连接服务未运行，启动后将显示各计算机连接状态。");
            }
            data.Rows = Connections.Rows(backend.Bridge.Peers(), backend.Installation.HasApi);
            return data.Rows.Count > 0 ? data : Only("暂无计算机连接。请在「账套与访问」中连接 Linux 主机，或添加允许访问的计算机并导出连接文件。");
        }
    }
}
