using System.Collections.Generic;
using System.Text;

namespace U8CoManager
{
    /// <summary>U8 变更检查、更换连接密钥、配置的备份与恢复。</summary>
    public sealed class MaintenanceCommands : IMaintenance
    {
        const string NoResult = "U8 变更检查没有返回结果。";
        const string RestoreScript = "api\\windows\\restore-config.ps1";
        readonly Installation _place;

        public MaintenanceCommands(Installation place)
        {
            _place = place;
        }

        // 失败时说明写在标准错误里，用系统代码页。
        JsonMap Compat(params string[] more)
        {
            List<string> args = new List<string>(more) { "--root", _place.BridgeRoot };
            CommandResult result = CommandRunner.Run(_place.BridgeExe, args, null, CommandRunner.LongSeconds, Encoding.Default);
            JsonMap map = JsonMap.LastLine(result.Output);
            if (map == null || result.ExitCode != 0)
            {
                string reason = result.Error.Trim();
                throw new ToolException(reason.Length == 0 ? NoResult : reason);
            }
            return map;
        }

        public IList<CheckItem> CheckChanges()
        {
            return MaintenanceJson.Changes(Compat("--check-compat"));
        }

        public void AcceptChanges(string note)
        {
            if (string.IsNullOrEmpty(note))
            {
                Compat("--compat-accept");
                return;
            }
            Compat("--compat-accept", "--note", note);
        }

        public void RotateSecret()
        {
            Scripts.Run("api\\windows\\rotate-secret.ps1", Arguments.RotateSecret(_place), null);
        }

        // 保存对话框已确认覆盖同名文件。
        public void Backup(string file, string password)
        {
            Scripts.Run("api\\windows\\backup-config.ps1", Arguments.WithPassword(_place, "-Out", file, "-Force"), password + "\n");
        }

        public BackupInfo Inspect(RestoreRequest request)
        {
            return MaintenanceJson.Backup(Scripts.Run(RestoreScript, Arguments.Restore(_place, request, true), request.Password + "\n"));
        }

        public void Restore(RestoreRequest request)
        {
            Scripts.Run(RestoreScript, Arguments.Restore(_place, request, false), request.Password + "\n");
        }
    }
}
