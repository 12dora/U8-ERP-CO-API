using System.Text.Json.Nodes;

namespace U8CoExample;

/// <summary>服务明确答复、肯定没有执行的错误：按 Code、Retryable、Field 判断，不按 message 的文字。</summary>
public sealed class U8CoException : Exception
{
    public U8CoException(int status, JsonObject error, int retryAfter)
        : base($"{status} {error["code"]} {error["message"]} field={error["field"]} {error["hint"]}")
    {
        Code = error["code"]!.GetValue<string>();
        Retryable = error["retryable"]!.GetValue<bool>();
        RetryAfter = retryAfter;
        Record = new JsonObject { ["status"] = status };
        foreach (var name in new[] { "code", "field", "message", "detail" })
        {
            Record[name] = error[name]?.DeepClone();
        }
    }

    public string Code { get; }

    public bool Retryable { get; }

    /// <summary>建议等待的秒数。</summary>
    public int RetryAfter { get; }

    /// <summary>记进状态文件的内容。</summary>
    public JsonObject Record { get; }
}

/// <summary>没有拿到可信的应答：写请求可能已经生效。</summary>
public sealed class U8CoUnclearException : Exception
{
    public U8CoUnclearException(string message, Exception? inner = null)
        : base(message, inner)
    {
        Record = (inner as U8CoException)?.Record ?? new JsonObject { ["message"] = message };
    }

    /// <summary>记进状态文件的内容。</summary>
    public JsonObject Record { get; }
}

/// <summary>程序不再往下做，文字说明原因和要人做的事。</summary>
public sealed class U8CoStopException : Exception
{
    public U8CoStopException(string message)
        : base(message)
    {
    }
}
