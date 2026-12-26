using System.Security.Cryptography;
using System.Text;

namespace U8CoExample;

/// <summary>事件推送（Standard Webhooks v1）验签。接收程序启动时创建：密钥不合格就抛 ArgumentException，不要启动。</summary>
public sealed class WebhookVerifier
{
    private const long ToleranceSeconds = 300;
    private const string Prefix = "whsec_";
    private readonly byte[] key;

    public WebhookVerifier(string secret)
    {
        var text = secret.Trim();
        var buffer = new byte[text.Length];
        var valid = text.StartsWith(Prefix, StringComparison.Ordinal) && !text.Any(char.IsWhiteSpace);
        if (!valid || !Convert.TryFromBase64String(text[Prefix.Length..], buffer, out var size) || size is < 24 or > 64)
        {
            throw new ArgumentException("推送密钥必须是 whsec_ 加 24 到 64 个字节的 base64");
        }

        key = buffer[..size];
    }

    /// <summary>headers 按小写名取值，body 必须是收到的原始字节。</summary>
    public bool Verify(IReadOnlyDictionary<string, string> headers, byte[] body, DateTimeOffset now)
    {
        var id = headers.GetValueOrDefault("webhook-id", "");
        var timestamp = headers.GetValueOrDefault("webhook-timestamp", "");
        if (!long.TryParse(timestamp, out var sent) || Math.Abs(now.ToUnixTimeSeconds() - sent) > ToleranceSeconds)
        {
            return false;
        }

        var content = Encoding.UTF8.GetBytes($"{id}.{timestamp}.").Concat(body).ToArray();
        var expected = Encoding.ASCII.GetBytes("v1," + Convert.ToBase64String(HMACSHA256.HashData(key, content)));
        var signatures = headers.GetValueOrDefault("webhook-signature", "").Split(' ');
        return signatures.Any(item => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(item), expected));
    }
}
