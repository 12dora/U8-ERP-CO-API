using System;
using System.Threading.Tasks;
using System.Windows.Input;

namespace U8CoManager
{
    /// <summary>保存之前显示的证书内容。</summary>
    public sealed class CertificateInfo
    {
        public string Subject { get; set; }
        public string Validity { get; set; }
    }

    /// <summary>导入 HTTPS 证书：选文件、填密码，读出内容核对后再导入。</summary>
    public sealed class CertificateDialog : DialogViewModel
    {
        readonly IApiInfo _api;
        readonly Action<string, string> _done;
        CertificateInfo _info;
        string _file;
        string _password;

        public CertificateDialog(ShellViewModel shell, IApiInfo api, Action<string, string> done)
            : base(shell, "导入 HTTPS 证书", "读取证书")
        {
            _api = api;
            _done = done;
            Browse = new Command(delegate { File = Shell.Desktop.AskOpen("选择证书", "PFX 证书|*.pfx;*.p12") ?? File; });
        }

        public ICommand Browse { get; private set; }

        public string Password
        {
            get { return _password; }
            set
            {
                _password = value;
                Info = null;
            }
        }

        public string File
        {
            get { return _file; }
            set
            {
                Set(ref _file, value, "File");
                Info = null;
            }
        }

        public CertificateInfo Info
        {
            get { return _info; }
            // 换了文件或密码时置空，要重新读取。
            private set
            {
                Set(ref _info, value, "Info");
                SetAcceptText(value == null ? "读取证书" : "导入并重新启动");
            }
        }

        public override void Closed()
        {
            Password = null;
        }

        protected override async Task Accept()
        {
            string file = File;
            string password = Password;
            if (string.IsNullOrEmpty(file))
            {
                throw new ToolException("请选择证书文件。");
            }
            if (Info != null)
            {
                Shell.CloseDialog();
                _done(file, password);
                return;
            }
            Info = await Shell.Jobs.Run(delegate { return _api.ReadCertificate(file, password); });
        }
    }

    public sealed class ConnectionRequest
    {
        public string Client { get; set; }
        public string Password { get; set; }
        public string File { get; set; }
    }

    /// <summary>导出连接文件，供另一台计算机上的 API 服务导入。</summary>
    public sealed class ConnectionDialog : DialogViewModel
    {
        readonly Action<ConnectionRequest> _done;

        public ConnectionDialog(ShellViewModel shell, Action<ConnectionRequest> done)
            : base(shell, "导出连接文件", "导出")
        {
            _done = done;
            Request = new ConnectionRequest();
        }

        public ConnectionRequest Request { get; private set; }

        public override void Closed()
        {
            // 请求已交给导出命令，对话框不再保留密码。
            Request = new ConnectionRequest();
        }

        protected override Task Accept()
        {
            string[] parts = Texts.Split(Request.Client);
            if (parts.Length != 1)
            {
                throw new ToolException("请填写一个 IP 地址。");
            }
            string file = Shell.Desktop.AskSave("保存连接文件", "连接文件|*.u8co-connect", "u8co.u8co-connect");
            if (file != null)
            {
                ConnectionRequest request = Request;
                request.Client = parts[0];
                request.File = file;
                Shell.CloseDialog();
                _done(request);
            }
            return Task.FromResult(true);
        }
    }
}
