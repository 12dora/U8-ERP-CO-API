using System;
using System.IO;
using System.Text;
using System.Threading;

namespace U8Co.ApiHost
{
    // 启动 API 进程、收它的输出、等它结束、按宽限时间停它。服务方式和 --console 共用。
    internal sealed class ApiRunner : IDisposable
    {
        // 比 API 自己的停机宽限多留的时间：收尾、关闭监听。
        const int ExtraSeconds = 10;

        readonly HostConfig _config;
        readonly DailyLog _log;
        readonly ManualResetEvent _exited = new ManualResetEvent(false);
        ChildProcess _child;
        Thread _reader;
        volatile bool _stopping;

        public ApiRunner(HostConfig config, DailyLog log)
        {
            _config = config;
            _log = log;
        }

        // 没有要求停止而进程自己结束时触发一次。
        public event Action<int> Died;

        public WaitHandle Exited
        {
            get { return _exited; }
        }

        public int StopSeconds
        {
            get { return _config.GraceSeconds + ExtraSeconds; }
        }

        public void Start()
        {
            string[] args = HostConfig.PythonArgs("u8co_api", new string[0]);
            // 工作目录用程序目录：服务账户读不了运行目录本身，用它会启动失败（错误 267）。
            _child = ChildProcess.Start(_config.PythonExe, args, _config.AppDir, _config.ChildEnvironment(Environment.GetEnvironmentVariables()));
            _log.Host("API 进程已启动，进程号 " + _child.Id);
            _reader = Background(Pump, "output");
            Background(Watch, "watch");
        }

        static Thread Background(ThreadStart body, string name)
        {
            Thread thread = new Thread(body);
            thread.IsBackground = true;
            thread.Name = name;
            thread.Start();
            return thread;
        }

        void Pump()
        {
            try
            {
                StreamReader reader = new StreamReader(_child.Output, new UTF8Encoding(false), false);
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    _log.Write(line);
                }
            }
            catch (IOException)
            {
                // 进程结束时管道断开。
            }
            catch (ObjectDisposedException)
            {
            }
        }

        void Watch()
        {
            _child.Wait(Native.Infinite);
            int code = _child.ExitCode();
            _reader.Join(2000);
            bool asked = _stopping;
            _log.Host((asked ? "API 进程已停止，退出码 " : "API 进程自行结束，退出码 ") + code);
            _exited.Set();
            Action<int> died = Died;
            if (!asked && died != null)
            {
                died(code);
            }
        }

        // 发 Ctrl+Break，等到宽限时间；仍未结束就关闭作业强制结束。返回是否正常停下。
        public bool Stop(int seconds)
        {
            _stopping = true;
            if (_child == null || _exited.WaitOne(0))
            {
                return true;
            }
            bool sent = _child.SendBreak();
            _log.Host(sent ? "已请求停止，最多等 " + seconds + " 秒" : "停止请求没有发出，直接结束进程");
            if (sent && _exited.WaitOne(seconds * 1000))
            {
                return true;
            }
            _child.CloseJob();
            _exited.WaitOne(5000);
            _log.Host("API 进程未在期限内停止，已强制结束");
            return false;
        }

        public void Dispose()
        {
            if (_child != null)
            {
                _child.CloseJob();
                _exited.WaitOne(5000);
                _child.Dispose();
            }
            _exited.Dispose();
        }
    }
}
