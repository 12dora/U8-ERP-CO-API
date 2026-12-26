using System.Collections.Generic;

namespace U8CoManager
{
    /// <summary>u8co-api oidc：身份提供方的管理和测试。</summary>
    public sealed class OidcCommands : IOidcCommands
    {
        readonly ApiCommands _api;

        public OidcCommands(ApiCommands api)
        {
            _api = api;
        }

        JsonMap Call(string input, params string[] args)
        {
            List<string> command = new List<string> { "oidc" };
            command.AddRange(args);
            command.Add("--json");
            return _api.Call(command, input);
        }

        static JsonMap Good(JsonMap map)
        {
            return ApiCommands.Good(map);
        }

        public IList<OidcEntry> List()
        {
            return Good(Call(null, "list")).Maps("entries").ConvertAll<OidcEntry>(OidcJson.Entry);
        }

        public IList<OidcPreset> Presets()
        {
            return Good(Call(null, "presets")).Maps("presets").ConvertAll<OidcPreset>(OidcJson.Preset);
        }

        public string Add(OidcEntry entry)
        {
            return Good(Call(OidcJson.New(entry), "add")).Text("warning");
        }

        public string Update(OidcEntry before, OidcEntry after)
        {
            return Good(Call(OidcJson.Changes(before, after), "update", before.Name)).Text("warning");
        }

        public string SetDisabled(string name, bool disabled)
        {
            return Good(Call(null, disabled ? "disable" : "enable", name)).Text("warning");
        }

        public string Delete(string name)
        {
            return Good(Call(null, "delete", name)).Text("warning");
        }

        public OidcResult Discover(string issuer)
        {
            return OidcJson.Discovery(Call(null, "discover", "--issuer=" + issuer));
        }

        public OidcResult TestToken(string token)
        {
            return OidcJson.Token(Call(token + "\n", "test-token"));
        }
    }
}
