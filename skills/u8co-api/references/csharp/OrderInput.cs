using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace U8CoExample;

/// <summary>订单文件和环境变量。</summary>
public static class OrderInput
{
    /// <summary>订单文件只含 head 和 lines；小数按原文转成字符串发送，不经浮点。</summary>
    public static JsonObject Read(string path)
    {
        var order = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject();
        var extra = order.Select(item => item.Key).Except(new[] { "head", "lines" }).ToList();
        if (extra.Count > 0)
        {
            throw new U8CoStopException("订单文件只能有 head 和 lines，多出：" + string.Join("、", extra));
        }

        if (order["head"] is not JsonObject head || order["lines"] is not JsonArray { Count: > 0 } lines)
        {
            throw new U8CoStopException("订单文件要有 head 和 lines");
        }

        var parts = lines.Select(line => (JsonObject)line!).Prepend(head).ToList();
        var upper = parts.SelectMany(part => part.Select(item => item.Key)).Where(name => name != name.ToLowerInvariant()).ToList();
        if (upper.Count > 0)
        {
            throw new U8CoStopException("字段名用小写：" + string.Join("、", upper));
        }

        if (Texts.Of(head["ccuscode"]).Length == 0)
        {
            throw new U8CoStopException("head 里要有 ccuscode");
        }

        if (!DateTime.TryParseExact(Texts.Of(head["ddate"]), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            throw new U8CoStopException("head.ddate 要写成 yyyy-MM-dd");
        }

        parts.ForEach(DecimalsToText);
        return new JsonObject { ["type"] = OrderFlow.Type, ["head"] = head.DeepClone(), ["lines"] = lines.DeepClone() };
    }

    /// <summary>要和状态文件逐项比较的环境，不含密钥和口令。</summary>
    public static JsonObject Context(JsonObject body)
    {
        // 登录日期与单据同月，否则 409 cross_month。
        var date = Optional("U8CO_DATE") ?? Texts.Of(body["head"]!["ddate"]);
        return new JsonObject
        {
            ["url"] = Setting("U8CO_URL").TrimEnd('/'),
            ["acc"] = Setting("U8CO_ACC"),
            ["operator"] = Setting("U8CO_OPERATOR"),
            ["date"] = date,
            ["year"] = Optional("U8CO_YEAR") ?? date[..4],
            ["route"] = OrderFlow.Create,
        };
    }

    public static U8CoClient Connect(JsonObject context)
    {
        var auth = new JsonObject { ["password"] = Setting("U8CO_PASSWORD") };
        foreach (var name in new[] { "acc", "operator", "date", "year" })
        {
            auth[name] = context[name]!.DeepClone();
        }

        return new U8CoClient(Texts.Of(context["url"]), Setting("U8CO_TOKEN"), auth);
    }

    private static void DecimalsToText(JsonObject part)
    {
        foreach (var (name, value) in part.ToList())
        {
            if (U8CoClient.Is(value, JsonValueKind.Number) && value!.ToJsonString().IndexOfAny(new[] { '.', 'e', 'E' }) >= 0)
            {
                part[name] = decimal.Parse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture)
                    .ToString(CultureInfo.InvariantCulture);
            }
        }
    }

    private static string? Optional(string name)
    {
        var path = Environment.GetEnvironmentVariable(name + "_FILE");
        var value = string.IsNullOrEmpty(path) ? Environment.GetEnvironmentVariable(name) : File.ReadAllText(path).Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static string Setting(string name) => Optional(name) ?? throw new U8CoStopException("缺少环境变量 " + name);
}

/// <summary>JSON 值与文字之间的转换。</summary>
public static class Texts
{
    // 中文不转成 \uXXXX，便于查看。
    public static readonly JsonSerializerOptions Readable = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    /// <summary>字符串取原文，其余取 JSON 文字，空值是空串。</summary>
    public static string Of(JsonNode? node) =>
        U8CoClient.Is(node, JsonValueKind.String) ? node!.GetValue<string>() : node?.ToJsonString(Readable) ?? "";
}
