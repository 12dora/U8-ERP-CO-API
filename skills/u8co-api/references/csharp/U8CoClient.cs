using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace U8CoExample;

/// <summary>U8 CO API 的最小客户端：带认证字段发请求，把应答分成成功、明确拒绝、不清楚三种。</summary>
public sealed class U8CoClient : IDisposable
{
    private const int TotalSeconds = 240; // 预演、写入、核对各自的总时限，含重发和等待
    private readonly HttpClient http;
    private readonly JsonObject auth;
    private readonly Stopwatch watch = new();

    public U8CoClient(string url, string token, JsonObject auth)
    {
        // 不跟随跳转（会把密钥和口令发到别的地址）；接口部署在内网，不经系统代理。
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
        http = new HttpClient(handler)
        {
            BaseAddress = new Uri(url + "/v1/co/"),
            Timeout = Timeout.InfiniteTimeSpan, // 每个请求单独限时，见 PostAsync
        };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        this.auth = auth;
        Start();
    }

    public static int RequestSeconds => 120; // 要大于服务端的 90 秒，否则先断开的是自己

    public double Left => TotalSeconds - watch.Elapsed.TotalSeconds;

    /// <summary>开始新的一段：之后的请求共用一个总时限。</summary>
    public void Start() => watch.Restart();

    public async Task<JsonObject> PostAsync(string route, JsonObject fields, string? key = null)
    {
        var payload = (JsonObject)fields.DeepClone();
        foreach (var field in auth)
        {
            payload[field.Key] = field.Value?.DeepClone();
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, route);
        request.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        if (key != null)
        {
            request.Headers.Add("Idempotency-Key", key);
        }

        if (Left <= 0)
        {
            throw new U8CoUnclearException("超过总时限，请求没有发送");
        }

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(Left, 0.001, RequestSeconds)));
        try
        {
            using var response = await http.SendAsync(request, limit.Token);
            var answer = Parse(await response.Content.ReadAsStringAsync(limit.Token));
            if (!response.IsSuccessStatusCode)
            {
                throw Failure(response, answer?["error"] as JsonObject);
            }

            return Is(answer?["ok"], JsonValueKind.True)
                ? answer!
                : throw new U8CoUnclearException("应答不是本接口的成功应答");
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
            throw new U8CoUnclearException("没有收到完整的应答：" + error.Message, error);
        }
    }

    public void Dispose() => http.Dispose();

    public static bool Is(JsonNode? node, JsonValueKind kind) => node?.GetValueKind() == kind;

    private static JsonObject? Parse(string text)
    {
        try
        {
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Exception Failure(HttpResponseMessage response, JsonObject? error)
    {
        var status = (int)response.StatusCode;
        var retryable = Is(error?["retryable"], JsonValueKind.True);
        if (!Is(error?["code"], JsonValueKind.String) || !(retryable || Is(error?["retryable"], JsonValueKind.False)))
        {
            // 代理、网关的页面：请求可能已经转发。
            return new U8CoUnclearException($"HTTP {status}，不是本接口的错误体");
        }

        var failure = new U8CoException(status, error!, Math.Max(1, (int)(response.Headers.RetryAfter?.Delta?.TotalSeconds ?? 5)));

        // idempotency_mismatch 说明这个键已有记录，要查那次的结果。
        var refused = status is >= 400 and < 500 && failure.Code != "idempotency_mismatch";
        return refused || retryable || failure.Code == "not_simulated"
            ? failure
            : new U8CoUnclearException(failure.Message, failure);
    }
}
