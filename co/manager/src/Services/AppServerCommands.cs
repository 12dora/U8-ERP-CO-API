using System.Collections.Generic;

namespace U8CoManager
{
    /// <summary>U8 应用服务器配置：u8co-bridge.exe --app-server。</summary>
    public sealed class AppServerCommands : IAppServerCommands
    {
        const string NoResult = "U8 连接服务程序未返回结果。";
        readonly Installation _place;

        public AppServerCommands(Installation place)
        {
            _place = place;
        }

        JsonMap Call(IEnumerable<string> args, string input)
        {
            return CommandRunner.Json(_place.BridgeExe, args, input, CommandRunner.LongSeconds, NoResult);
        }

        public AppServerConnection Show()
        {
            return AppServerJson.Connection(Call(Arguments.AppServer(_place, "show"), null));
        }

        public AppServerReport Test(AppServerTest request)
        {
            return AppServerJson.Report(Call(Arguments.AppServer(_place, "test"), AppServerJson.Input(request)));
        }

        public AppServerSave Save(AppServerTest request, string revision)
        {
            return AppServerJson.Save(Call(Arguments.SetAppServer(_place, revision), AppServerJson.Input(request)));
        }
    }
}
