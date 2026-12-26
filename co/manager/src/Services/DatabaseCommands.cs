using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace U8CoManager
{
    /// <summary>数据库连接：u8co-bridge.exe --database。</summary>
    public sealed class DatabaseCommands : IDatabaseCommands
    {
        const string NoResult = "U8 连接服务程序没有返回结果。";
        readonly Installation _place;

        public DatabaseCommands(Installation place)
        {
            _place = place;
        }

        JsonMap Call(IEnumerable<string> args, string input)
        {
            // 测试逐个数据库连接，用长时限。
            return CommandRunner.Json(_place.BridgeExe, args, input, CommandRunner.LongSeconds, NoResult);
        }

        public DatabaseConnection Show()
        {
            return DatabaseJson.Connection(Call(Arguments.Database(_place, "show"), null));
        }

        public DatabaseReport Test(DatabaseLogin login)
        {
            return DatabaseJson.Report(Call(Arguments.Database(_place, "test"), DatabaseJson.Input(login)));
        }

        public DatabaseSave Save(DatabaseLogin login, string revision, bool force)
        {
            return DatabaseJson.Save(Call(Arguments.ChangeDatabase(_place, "set", revision, force), DatabaseJson.Input(login)));
        }

        public void Clear(string revision)
        {
            DatabaseJson.Good(Call(Arguments.ChangeDatabase(_place, "clear", revision, false), null));
        }

        public GrantScript Script(string user)
        {
            return DatabaseJson.Script(Call(Arguments.GrantScript(_place, user), null));
        }

        // 带 BOM 的 UTF-8：SQL Server 的工具据此识别脚本里的中文。
        public void SaveScript(string file, string script)
        {
            try
            {
                File.WriteAllText(file, script, new UTF8Encoding(true));
            }
            catch (IOException)
            {
                throw new ToolException("无法写入 " + file + "。");
            }
            catch (UnauthorizedAccessException)
            {
                throw new ToolException("没有权限写入 " + file + "。");
            }
        }
    }
}
