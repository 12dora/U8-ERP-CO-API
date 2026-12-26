using System.Collections.Generic;

namespace U8CoManager
{
    public static class OidcScenes
    {
        public static void Add(List<Scene> list)
        {
            Scenes.Add<OidcViewModel>(list, "oidc-normal", new Sample(), null);
            Scenes.Add<OidcViewModel>(list, "oidc-empty", new Sample { Empty = true }, null);
            Scenes.Add<OidcViewModel>(list, "oidc-bridge-only", new Sample { Api = false, Events = false }, null);
            Scenes.Add<OidcViewModel>(list, "oidc-error", new Sample { Fail = "信任文件正在被其他程序使用，请稍后重试。" }, null);
            Scenes.AddLoading<OidcViewModel>(list, "oidc-loading");
            Scenes.Add<OidcViewModel>(list, "oidc-tested", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Row(shell, 0).Test.Execute(null); });
            Scenes.Add<OidcViewModel>(list, "oidc-unreachable", new Sample { Refuse = true }, delegate(ShellViewModel shell, SampleJobs jobs) { Row(shell, 1).Test.Execute(null); });
            Scenes.Add<OidcViewModel>(list, "dialog-oidc-delete", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Row(shell, 0).Delete.Execute(null); });
            Dialogs(list);
            Tokens(list);
        }

        static void Dialogs(List<Scene> list)
        {
            Scenes.Add<OidcViewModel>(list, "dialog-oidc-add", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Open(shell); });
            Scenes.Add<OidcViewModel>(list, "dialog-oidc-found", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                OidcDialog dialog = Open(shell);
                dialog.Preset = dialog.Presets[1];
                dialog.Entry.Name = "app-a";
                dialog.Entry.Issuer = "https://idp.example.com/realms/main";
                dialog.Discover.Execute(null);
            });
            Scenes.Add<OidcViewModel>(list, "dialog-oidc-unreachable", new Sample { Refuse = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                OidcDialog dialog = Open(shell);
                dialog.Entry.Issuer = "https://idp.example.com";
                dialog.Discover.Execute(null);
            });
            Scenes.Add<OidcViewModel>(list, "dialog-oidc-edit", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Row(shell, 0).Edit.Execute(null); });
            Scenes.Add<OidcViewModel>(list, "dialog-oidc-advanced", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Row(shell, 0).Edit.Execute(null);
                ((OidcDialog)shell.Dialog).More = true;
            });
        }

        static void Tokens(List<Scene> list)
        {
            Scenes.Add<OidcViewModel>(list, "dialog-token-test", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Token(shell); });
            Scenes.Add<OidcViewModel>(list, "dialog-token-accepted", new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Paste(Token(shell)); });
            Scenes.Add<OidcViewModel>(list, "dialog-token-refused", new Sample { Refuse = true }, delegate(ShellViewModel shell, SampleJobs jobs) { Paste(Token(shell)); });
        }

        static void Paste(TestTokenDialog dialog)
        {
            dialog.Token = "header." + new string('x', 160) + ".signature";
            dialog.AcceptCommand.Execute(null);
        }

        static OidcRow Row(ShellViewModel shell, int index)
        {
            return ((OidcViewModel)shell.Page).Rows[index];
        }

        static OidcDialog Open(ShellViewModel shell)
        {
            ((OidcViewModel)shell.Page).Add.Execute(null);
            return (OidcDialog)shell.Dialog;
        }

        static TestTokenDialog Token(ShellViewModel shell)
        {
            ((OidcViewModel)shell.Page).TestToken.Execute(null);
            return (TestTokenDialog)shell.Dialog;
        }
    }
}
