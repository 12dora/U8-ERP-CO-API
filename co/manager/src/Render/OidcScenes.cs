using System.Collections.Generic;

namespace U8CoManager
{
    public static class OidcScenes
    {
        public static void Add(List<Scene> list)
        {
            Scenes.Add(list, "oidc-normal", Scenes.Oidc, new Sample(), null);
            Scenes.Add(list, "oidc-empty", Scenes.Oidc, new Sample { Empty = true }, null);
            Scenes.Add(list, "oidc-bridge-only", Scenes.Oidc, new Sample { Api = false }, null);
            Scenes.Add(list, "oidc-error", Scenes.Oidc, new Sample { Fail = "信任文件正在被其他程序使用，请稍后重试。" }, null);
            Scenes.AddLoading(list, "oidc-loading", Scenes.Oidc);
            Scenes.Add(list, "oidc-tested", Scenes.Oidc, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Row(shell, 0).Test.Execute(null); });
            Scenes.Add(list, "oidc-unreachable", Scenes.Oidc, new Sample { Refuse = true }, delegate(ShellViewModel shell, SampleJobs jobs) { Row(shell, 1).Test.Execute(null); });
            Scenes.Add(list, "dialog-oidc-delete", Scenes.Oidc, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Row(shell, 0).Delete.Execute(null); });
            Dialogs(list);
            Tokens(list);
        }

        static void Dialogs(List<Scene> list)
        {
            Scenes.Add(list, "dialog-oidc-add", Scenes.Oidc, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Open(shell); });
            Scenes.Add(list, "dialog-oidc-found", Scenes.Oidc, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                OidcDialog dialog = Open(shell);
                dialog.Preset = dialog.Presets[1];
                dialog.Entry.Name = "app-a";
                dialog.Entry.Issuer = "https://idp.example.com/realms/main";
                dialog.Discover.Execute(null);
            });
            Scenes.Add(list, "dialog-oidc-unreachable", Scenes.Oidc, new Sample { Refuse = true }, delegate(ShellViewModel shell, SampleJobs jobs)
            {
                OidcDialog dialog = Open(shell);
                dialog.Entry.Issuer = "https://idp.example.com";
                dialog.Discover.Execute(null);
            });
            Scenes.Add(list, "dialog-oidc-edit", Scenes.Oidc, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Row(shell, 0).Edit.Execute(null); });
            Scenes.Add(list, "dialog-oidc-advanced", Scenes.Oidc, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs)
            {
                Row(shell, 0).Edit.Execute(null);
                ((OidcDialog)shell.Dialog).More = true;
            });
        }

        static void Tokens(List<Scene> list)
        {
            Scenes.Add(list, "dialog-token-test", Scenes.Oidc, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Token(shell); });
            Scenes.Add(list, "dialog-token-accepted", Scenes.Oidc, new Sample(), delegate(ShellViewModel shell, SampleJobs jobs) { Paste(Token(shell)); });
            Scenes.Add(list, "dialog-token-refused", Scenes.Oidc, new Sample { Refuse = true }, delegate(ShellViewModel shell, SampleJobs jobs) { Paste(Token(shell)); });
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
