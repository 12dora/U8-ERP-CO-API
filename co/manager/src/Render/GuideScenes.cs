using System;
using System.Collections.Generic;

namespace U8CoManager
{
    /// <summary>「开始使用」的三步和各种情形。</summary>
    public static class GuideScenes
    {
        public static void Add(List<Scene> list)
        {
            Login(list, "guide-login", new Sample(), null);
            Login(list, "guide-login-api-only", new Sample { Bridge = false, Events = false }, null);
            Login(list, "guide-login-failed", new Sample { GuideLoginFails = true }, delegate(GuideDialog dialog) { Next(dialog); });
            Login(list, "guide-read", new Sample(), delegate(GuideDialog dialog) { Next(dialog); });
            Login(list, "guide-read-bridge-only", new Sample { Api = false, Events = false }, delegate(GuideDialog dialog) { Next(dialog); });
            Login(list, "guide-read-done", new Sample(), delegate(GuideDialog dialog) { Read(dialog); });
            Scenes.Add<OverviewViewModel>(list, "guide-read-running", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                GuideDialog dialog = Open(shell);
                Next(dialog);
                dialog.Key = "x";
                jobs.Hold = true;
                Next(dialog);
            });
            foreach (string error in new string[] { "unauthorized", "account_not_allowed", "unavailable" })
            {
                Login(list, "guide-read-" + error, new Sample { GuideError = error }, delegate(GuideDialog dialog) { Read(dialog); });
            }
            Example(list, "guide-example", delegate(GuideDialog dialog) { });
            Example(list, "guide-example-curl", delegate(GuideDialog dialog) { dialog.Curl = true; });
            Example(list, "guide-example-csharp", delegate(GuideDialog dialog) { dialog.CSharp = true; });
            Example(list, "guide-example-copied", delegate(GuideDialog dialog) { Next(dialog); });
        }

        static void Login(List<Scene> list, string name, Sample sample, Action<GuideDialog> then)
        {
            Scenes.Add<OverviewViewModel>(list, name, sample, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                GuideDialog dialog = Open(shell);
                if (then != null)
                {
                    then(dialog);
                }
            });
        }

        public static GuideDialog Open(ShellViewModel shell)
        {
            ((OverviewViewModel)shell.Page).Guide.Execute(null);
            GuideDialog dialog = (GuideDialog)shell.Dialog;
            dialog.Login.Account = "801";
            dialog.Login.Year = "2026";
            dialog.Login.Date = "2026-01-15";
            dialog.Login.Operator = "op001";
            dialog.Login.Password = "x";
            return dialog;
        }

        static void Example(List<Scene> list, string name, Action<GuideDialog> then)
        {
            Login(list, name, new Sample(), delegate(GuideDialog dialog)
            {
                Read(dialog);
                Next(dialog);
                then(dialog);
            });
        }

        static void Read(GuideDialog dialog)
        {
            Next(dialog);
            dialog.Key = "u8co_0123456789abcdef_" + new string('x', 43);
            Next(dialog);
        }

        static void Next(GuideDialog dialog)
        {
            dialog.AcceptCommand.Execute(null);
        }
    }

    public sealed partial class Sample : IApiCaller
    {
        public bool GuideLoginFails;

        /// <summary>API 服务返回的错误代码；null 表示读到单据。</summary>
        public string GuideError;

        /// <summary>自检用：调用进行中要做的事。</summary>
        public System.Action<System.Threading.CancellationToken> GuidePosting;

        public ApiReply Post(string url, string key, string body, System.Threading.CancellationToken cancel)
        {
            if (GuidePosting != null)
            {
                GuidePosting(cancel);
            }
            switch (GuideError)
            {
                case null:
                    return new ApiReply { Status = 200, Body = url.Contains("/search") ? SampleGuide.Search : SampleGuide.Load };
                case "unauthorized":
                    return new ApiReply { Status = 401, Body = SampleGuide.Error(GuideError, "缺少或无效的访问令牌") };
                case "account_not_allowed":
                    return new ApiReply { Status = 403, Body = SampleGuide.Error(GuideError, "账套不在允许范围内") };
                default:
                    return new ApiReply { Status = 503, Body = SampleGuide.Error(GuideError, "U8 服务暂不可用") };
            }
        }
    }

    /// <summary>示例应答，画图和自检共用。</summary>
    public static class SampleGuide
    {
        public const string Search = "{\"ok\":true,\"type\":\"sale_order\",\"order\":\"desc\",\"order_applied\":true,"
            + "\"items\":[{\"id\":1000123,\"partner_name\":\"示例客户\"}],\"next\":\"2026-01-15 00:00:00.000|1000123\"}";

        public const string Load = "{\"ok\":true,\"type\":\"sale_order\",\"id\":1000123,\"code\":\"0000000123\","
            + "\"head\":{\"ccuscode\":\"C900001\",\"ddate\":\"2026-01-15 00:00:00\"},\"lines\":[{\"cinvcode\":\"I0001\",\"iquantity\":\"10\"},{\"cinvcode\":\"I0002\",\"iquantity\":\"5\"}],\"state\":{}}";

        public static string Error(string code, string message)
        {
            return "{\"error\":{\"code\":\"" + code + "\",\"message\":\"" + message + "\",\"retryable\":false,\"hint\":\"稍后重试\"}}";
        }
    }
}
