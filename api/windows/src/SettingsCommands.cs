using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co.ApiHost
{
    // --get-settings / --set-settings / --check-config：脚本和管理工具读写、核对 api.env 只经这里。
    internal static class SettingsCommands
    {
        public static int Get(HostOptions options)
        {
            EnvFile file = EnvFile.Load(HostConfig.EnvPath(Path.GetFullPath(options.Root)));
            Console.Out.WriteLine(AsciiJson(file.Values));
            return ExitCodes.Ok;
        }

        public static int Set(HostOptions options, TextReader input)
        {
            string path = HostConfig.EnvPath(Path.GetFullPath(options.Root));
            EnvFile file = EnvFile.Load(path);
            Apply(file, input.ReadToEnd());
            Program.RequireStartable(new HostConfig(Path.GetFullPath(options.Root), AppDomain.CurrentDomain.BaseDirectory, file), options.ServiceName);
            file.Save(path);
            Console.Out.WriteLine(AsciiJson(file.Values));
            return ExitCodes.Ok;
        }

        // 加 --json 时结果是一行纯 ASCII 的 JSON，字段与桥的 --check-config --json 相同；退出码不变。
        public static int Check(HostOptions options)
        {
            try
            {
                HostConfig config = HostConfig.Load(options.Root);
                if (options.SkipTls)
                {
                    config.Settings.RemoveTls();
                }
                Program.RequireStartable(config, options.ServiceName);
            }
            catch (SettingsException ex)
            {
                if (!options.Json)
                {
                    throw;
                }
                Console.Out.WriteLine(CheckJson(ex.Message));
                return ExitCodes.Config;
            }
            Console.Out.WriteLine(options.Json ? CheckJson(null) : "配置检查通过");
            return ExitCodes.Ok;
        }

        public static string CheckJson(string problem)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["ok"] = problem == null;
            if (problem == null)
            {
                body["warnings"] = new string[0];
            }
            else
            {
                body["code"] = "config_invalid";
                body["message"] = problem;
            }
            return Ascii(new JavaScriptSerializer().Serialize(body));
        }

        public static void Apply(EnvFile file, string json)
        {
            Dictionary<string, object> changes;
            try
            {
                changes = new JavaScriptSerializer().DeserializeObject(json.TrimStart('\uFEFF')) as Dictionary<string, object>;
            }
            catch (ArgumentException)
            {
                changes = null;
            }
            if (changes == null)
            {
                throw new SettingsException("标准输入必须是一个 JSON 对象");
            }
            foreach (KeyValuePair<string, object> change in changes)
            {
                if (change.Value != null && !(change.Value is string))
                {
                    throw new SettingsException(change.Key + " 的值必须是字符串或 null");
                }
                file.Set(change.Key, (string)change.Value);
            }
        }

        // 只含 ASCII：调用方按什么代码页读都一样。
        public static string AsciiJson(IDictionary<string, string> values)
        {
            return Ascii(new JavaScriptSerializer().Serialize(new SortedDictionary<string, string>(values, StringComparer.Ordinal)));
        }

        static string Ascii(string json)
        {
            StringBuilder text = new StringBuilder(json.Length);
            foreach (char c in json)
            {
                if (c < 128)
                {
                    text.Append(c);
                }
                else
                {
                    text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                }
            }
            return text.ToString();
        }
    }
}
