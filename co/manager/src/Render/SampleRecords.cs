using System.Collections.Generic;

namespace U8CoManager
{
    /// <summary>调用记录、变更检查和备份的虚构数据。</summary>
    public sealed partial class Sample
    {
        public bool StatsOff;
        public bool NoBaseline;
        public bool Changed;
        public bool SameBackup;
        public bool WiderBackup;

        /// <summary>更换连接密钥时没有换事件推送服务。</summary>
        public bool SkipsEvents;

        IList<CallerUsage> IUsageCommands.Callers(int days)
        {
            Check();
            if (StatsOff)
            {
                throw new ToolException("调用统计未启用", UsageJson.NotConfigured);
            }
            List<CallerUsage> list = new List<CallerUsage>();
            if (Empty)
            {
                return list;
            }
            list.Add(Caller("app-a", "密钥", "12,480", "1,206", "17"));
            list[0].Operations.Add(new UsedOperation("读取单据", "8,911 次"));
            list[0].Operations.Add(new UsedOperation("查询单据列表", "2,140 次"));
            list[0].Operations.Add(new UsedOperation("新增单据", "702 次"));
            list[0].Operations.Add(new UsedOperation("审核单据", "504 次"));
            list[0].Operations.Add(new UsedOperation("查询现存量", "223 次"));
            list.Add(Caller("warehouse-board-and-shipping-notice-shared-application-test", "密钥", "3,022", "0", "0"));
            list[1].Operations.Add(new UsedOperation("查询现存量", "3,022 次"));
            list.Add(Caller("app-b", "统一登录", "418", "36", "2"));
            list.Add(Caller(null, "未通过认证", "5", "0", "5"));
            return list;
        }

        static CallerUsage Caller(string name, string kind, string calls, string writes, string failures)
        {
            return new CallerUsage
            {
                Name = name, Kind = kind, Calls = calls, Writes = writes, Failures = failures, HasFailures = failures != "0", LastCall = "2026-01-15 10 时"
            };
        }

        IList<FailedCall> IUsageCommands.Failures(string caller, int days, int count)
        {
            return new FailedCall[]
            {
                new FailedCall { Time = "2026-01-15 10:11:12", Reason = "单据当前状态不允许这项操作", Operation = "审核单据", Account = "801" },
                new FailedCall { Time = "2026-01-15 09:40:05", Reason = "写入已暂停", Operation = "新增单据", Account = "801" },
                new FailedCall { Time = "2026-01-14 16:22:48", Reason = "没有所需权限：密钥没有开放这个账套，请在调用方密钥中检查账套范围", Operation = "查询单据列表", Account = "803" }
            };
        }

        public void Enable()
        {
            Check();
            StatsOff = false;
        }

        public IList<CheckItem> CheckChanges()
        {
            Check();
            if (NoBaseline)
            {
                return MaintenanceJson.Changes(JsonMap.Parse("{\"summary\":\"no_baseline\"}"));
            }
            return MaintenanceJson.Changes(JsonMap.Parse(!Changed ? "{\"summary\":\"ok\",\"baseline\":{\"accepted_at\":\"2025-12-01T00:00:00Z\"}}"
                : "{\"summary\":\"drift\",\"changes\":[{\"scope\":\"components\",\"key\":\"Demo.Component\",\"change\":\"changed\","
                    + "\"before\":{\"file_version\":\"18.0.1\"},\"after\":{\"file_version\":\"18.0.2\"}},"
                    + "{\"scope\":\"eai\",\"key\":\"voucher.xml\",\"change\":\"changed\",\"before\":{\"sha256\":\"a\"},\"after\":{\"sha256\":\"b\"}},"
                    + "{\"scope\":\"patches\",\"key\":\"32|demo\",\"change\":\"added\",\"before\":null,\"after\":{\"name\":\"U8 示例补丁\",\"version\":\"1.0\"}}]}"));
        }

        public void AcceptChanges(string note)
        {
            Check();
            Changed = false;
            NoBaseline = false;
        }

        public ScriptResult RotateSecret()
        {
            Check();
            return new ScriptResult(JsonMap.Parse(SkipsEvents ? "{\"changed\":[\"bridge\",\"api\"],\"warnings\":[\"事件推送服务用的是另一个共享密钥，没有更换\"]}"
                : "{\"changed\":[\"bridge\",\"api\"],\"warnings\":[]}"));
        }

        public void Backup(string file, string password)
        {
            Check();
        }

        public BackupInfo Inspect(RestoreRequest request)
        {
            Check();
            return MaintenanceJson.Backup(JsonMap.Parse("{\"backup\":{\"created_at\":\"2026-01-10T02:00:00Z\",\"computer\":\"APPHOST\",\"parts\":["
                + "{\"name\":\"bridge\",\"version\":\"" + Release + "\",\"files\":[\"a\",\"b\",\"c\"]},{\"name\":\"api\",\"version\":\"" + Release + "\",\"files\":[\"a\",\"b\",\"c\",\"d\",\"e\"]}]},"
                + "\"differences\":[" + (SameBackup ? "" : "{\"name\":\"u8Server\",\"backup\":\"APPHOST\",\"present\":\"APPHOST2\"},{\"name\":\"U8CO_API_PORT\",\"backup\":\"18090\",\"present\":\"18091\"}") + "],\"widening\":["
                + (WiderBackup ? "\"账套 803 加入可访问名单（只读）\",\"调用方密钥 app-b（0123456789abcdef）换回备份里的值，换发前的旧密钥重新可用\",\"API 服务的防火墙放行地址增加：192.0.2.20\"" : "") + "]}"));
        }

        public ScriptResult Restore(RestoreRequest request)
        {
            Check();
            return new ScriptResult(JsonMap.Parse("{\"restored\":[\"bridge\",\"api\"],\"warnings\":[]}"));
        }
    }
}
