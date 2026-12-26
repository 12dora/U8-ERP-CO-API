using System;

namespace U8CoManager
{
    /// <summary>
    /// 调用示例，纯函数。密钥和密码不写进示例，运行时输入。
    /// 不跟随重定向，避免把密码发到别的地址。
    /// 示例只含 ASCII 字符，存成文件时不受编码影响；PowerShell 和 bash 的示例是一个整体，粘贴到命令行时后面的行不会被当成输入。
    /// </summary>
    public static class GuideExamples
    {
        // 用 HttpClient：Invoke-RestMethod 在 5.1 中按 ISO-8859-1 读取没有注明编码的应答，中文会成为乱码，失败时也不显示应答内容。
        static readonly string[] PowerShellLines = new string[]
        {
            "& {",
            "    $ErrorActionPreference = 'Stop'",
            "    Add-Type -AssemblyName System.Net.Http",
            "    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12",
            "    $url = <url>",
            "    $key = [Net.NetworkCredential]::new('', (Read-Host 'API key' -AsSecureString)).Password",
            "    $password = [Net.NetworkCredential]::new('', (Read-Host 'U8 password' -AsSecureString)).Password",
            "    $body = <open> + (ConvertTo-Json $password) + '}'",
            "    $handler = [Net.Http.HttpClientHandler]::new()",
            "    $handler.AllowAutoRedirect = $false",
            "    $client = [Net.Http.HttpClient]::new($handler)",
            "    $client.DefaultRequestHeaders.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $key)",
            "    $content = [Net.Http.StringContent]::new($body, [Text.Encoding]::UTF8, 'application/json')",
            "    $response = $client.PostAsync($url, $content).GetAwaiter().GetResult()",
            "    \"HTTP $([int]$response.StatusCode)\"",
            "    $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()",
            "}"
        };

        // 密钥和请求体经标准输入交给 curl（-K -），不出现在进程的命令行里；在配置中按双引号字符串再转义一次。
        static readonly string[] CurlLines = new string[]
        {
            "(",
            "  url=<url>",
            "  IFS= read -rsp 'API key: ' key; echo",
            "  IFS= read -rsp 'U8 password: ' password; echo",
            "  password=${password//\\\\/\\\\\\\\}",
            "  password=${password//\\\"/\\\\\\\"}",
            "  body=<open>\"\\\"$password\\\"}\"",
            "  body=${body//\\\\/\\\\\\\\}",
            "  body=${body//\\\"/\\\\\\\"}",
            "  printf 'header = \"Authorization: Bearer %s\"\\ndata = \"%s\"\\n' \"$key\" \"$body\" |",
            "    curl -sS -w '\\nHTTP %{http_code}\\n' -H 'Content-Type: application/json' -K - \"$url\"",
            ")"
        };

        static readonly string[] CSharpLines = new string[]
        {
            "using System;",
            "using System.Net.Http;",
            "using System.Net.Http.Headers;",
            "using System.Text;",
            "",
            "class Program",
            "{",
            "    static void Main()",
            "    {",
            "        string url = <url>;",
            "        Console.Write(\"API key: \");",
            "        string key = Console.ReadLine();",
            "        Console.Write(\"U8 password: \");",
            "        string password = Console.ReadLine().Replace(\"\\\\\", \"\\\\\\\\\").Replace(\"\\\"\", \"\\\\\\\"\");",
            "        string body = <open> + \"\\\"\" + password + \"\\\"}\";",
            "        using (HttpClient client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }))",
            "        {",
            "            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(\"Bearer\", key);",
            "            StringContent content = new StringContent(body, Encoding.UTF8, \"application/json\");",
            "            HttpResponseMessage response = client.PostAsync(url, content).GetAwaiter().GetResult();",
            "            Console.WriteLine(\"HTTP \" + (int)response.StatusCode);",
            "            Console.WriteLine(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());",
            "        }",
            "    }",
            "}"
        };

        public static string PowerShell(GuideCall call)
        {
            return Fill(PowerShellLines, "\r\n", call, delegate(string x) { return "'" + x.Replace("'", "''") + "'"; });
        }

        public static string Curl(GuideCall call)
        {
            // bash 把回车符当成命令的一部分，只用换行符。
            return Fill(CurlLines, "\n", call, delegate(string x) { return "'" + x.Replace("'", "'\\''") + "'"; });
        }

        public static string CSharp(GuideCall call)
        {
            return Fill(CSharpLines, "\r\n", call, delegate(string x) { return "@\"" + x.Replace("\"", "\"\"") + "\""; });
        }

        // 逐行替换：填入的内容里即使有占位符的字样也不会再被替换。末尾不带换行，粘贴后由用户按回车执行。
        static string Fill(string[] lines, string newline, GuideCall call, Func<string, string> literal)
        {
            return string.Join(newline, Array.ConvertAll(lines, delegate(string line)
            {
                return line.Contains("<url>") ? line.Replace("<url>", literal(call.Url)) : line.Replace("<open>", literal(call.Open));
            }));
        }
    }
}
