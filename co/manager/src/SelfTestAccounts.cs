using System;
using System.Collections.Generic;

namespace U8CoManager
{
    /// <summary>账套名称：解析、刷新、容错、改动说明和各页显示。</summary>
    public static partial class SelfTest
    {
        static void ReadsAccountNames()
        {
            AccountNames names = AccountNames.Read(JsonMap.Parse(
                "{\"ok\":true,\"accounts\":[{\"acc\":\"801\",\"name\":\"示例制造\"},{\"acc\":\" 802 \",\"name\":\" 示例商贸 \"},{\"acc\":\"803\",\"name\":\"\"},{\"acc\":\" \",\"name\":\"忽略\"}]}"));
            Same("示例制造|示例商贸||", (names.Name("801") ?? "") + "|" + (names.Name("802") ?? "") + "|" + (names.Name("803") ?? "") + "|" + (names.Name(null) ?? ""));
            Same("801 示例制造|802 示例商贸|803|999|", names.Label(" 801 ") + "|" + names.Label("802") + "|" + names.Label("803") + "|" + names.Label("999") + "|" + names.Label(null));
            string[] bad = new string[]
            {
                "", "{坏", "{\"ok\":true,\"accounts\":[]}", "{\"ok\":false,\"accounts\":[{\"acc\":\"801\",\"name\":\"示例制造\"}]}",
                "{\"ok\":true}", "{\"ok\":true,\"accounts\":\"坏\"}", "{\"ok\":true,\"accounts\":[1,null,{}]}"
            };
            foreach (string text in bad)
            {
                AccountNames empty = AccountNames.Read(JsonMap.Parse(text));
                Same("|801", (empty.Name("801") ?? "") + "|" + empty.Label("801"));
            }
            Same("|801", (AccountNames.Read(null).Name("801") ?? "") + "|" + AccountNames.Read(null).Label("801"));
            RefreshesAccountNames();
        }

        static void RefreshesAccountNames()
        {
            int step = 0;
            AccountNames names = new AccountNames(delegate
            {
                step++;
                if (step == 1)
                {
                    return new Dictionary<string, string> { { "801", "示例制造" } };
                }
                if (step == 2)
                {
                    return new Dictionary<string, string> { { "801", "示例商贸" } };
                }
                throw new ToolException("旧版本不支持");
            });
            Same("801", names.Label("801"));
            names.Refresh();
            Same("801 示例制造", names.Label("801"));
            names.Refresh();
            Same("801 示例商贸", names.Label("801"));
            names.Refresh();
            Same("|801", (names.Name("801") ?? "") + "|" + names.Label("801"));
        }

        static void DescribesAccessChangesWithNames()
        {
            AccountNames names = AccountNames.Read(JsonMap.Parse(
                "{\"ok\":true,\"accounts\":[{\"acc\":\"801\",\"name\":\"示例制造有限公司\"},{\"acc\":\"802\",\"name\":\"示例商贸有限公司\"}]}"));
            AccessSettings before = Access("801,802", "802", "127.0.0.1", "192.0.2.10");
            AccessSettings after = Access("802,803", "803", "127.0.0.1", "192.0.2.10");
            Same("账套 802 示例商贸有限公司 由只读改为可读写;开放账套 803（只读）;不再开放账套 801 示例制造有限公司",
                string.Join(";", AccessDiff.Describe(before, after, names)));
            Same("802", string.Join(",", AccessDiff.MadeWritable(before, after)));
        }

        static void ShowsAccountNamesOnPages()
        {
            ShellViewModel shell = new ShellViewModel(new Sample(), new SampleJobs(), new SampleDesktop());
            AccessViewModel access = shell.Show<AccessViewModel>();
            Same("示例制造有限公司|True", access.Accounts[0].Name + "|" + access.Accounts[0].HasName);
            access.PutAccount(new AccountAccess { Account = "803", ReadOnly = true });
            Same("示例科技有限公司", access.Accounts[2].Name);
            access.Save.Execute(null);
            Same("开放账套 803 示例科技有限公司（只读）", ((ConfirmDialog)shell.Dialog).Items[0]);

            AccessViewModel plain = new ShellViewModel(new Sample { NoAccountNames = true }, new SampleJobs(), new SampleDesktop()).Show<AccessViewModel>();
            Same("|False", (plain.Accounts[0].Name ?? "") + "|" + plain.Accounts[0].HasName);

            shell = new ShellViewModel(new Sample(), new SampleJobs(), new SampleDesktop());
            PolicyViewModel policy = shell.Show<PolicyViewModel>();
            Same("801 示例制造有限公司", policy.Rows[0].Account + " " + policy.Rows[0].AccountName);
            policy.Rows[0].Edit.Execute(null);
            Same("账套 801 示例制造有限公司 的写入规则", shell.Dialog.Title);

            shell = new ShellViewModel(new Sample(), new SampleJobs(), new SampleDesktop());
            EventsViewModel events = shell.Show<EventsViewModel>();
            Same("801 示例制造有限公司", events.Accounts[0].Account + " " + events.Accounts[0].AccountName);
            events.Accounts[0].Password.Execute(null);
            Same("账套 801 示例制造有限公司 的操作员和密码", shell.Dialog.Title);
            events.Accounts[1].Remove.Execute(null);
            Same("移除账套 802 示例商贸有限公司", shell.Dialog.Title);

            foreach (Scene scene in Scenes.All())
            {
                if (scene.Build().Page == null)
                {
                    throw new InvalidOperationException("场景没有打开页面：" + scene.Name);
                }
            }
        }
    }
}
