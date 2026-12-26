using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace U8CoExample;

/// <summary>状态文件：打开即独占，直到 Dispose。写在原文件上，写到一半中断时读不出来，按「停下」处理。</summary>
public sealed class OrderState : IDisposable
{
    private readonly FileStream file;

    public OrderState(string path)
    {
        Path = path;
        try
        {
            file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            throw new U8CoStopException($"{path} 正被另一个程序使用：同一个订单已在处理（is already running）");
        }

        try
        {
            Data = Read();
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        {
            file.Dispose();
            throw new U8CoStopException($"{path} 读不出来或版本不同：先在 U8 里核对这个订单是否已写入");
        }
    }

    public string Path { get; }

    /// <summary>空对象表示还没有预演。</summary>
    public JsonObject Data { get; }

    /// <summary>new、previewing、ready、sending、refused、saved。</summary>
    public string Stage => Texts.Of(Data["stage"] ?? "new");

    public JsonObject Body => (JsonObject)Data["body"]!;

    public string Key => Data["key"]!.GetValue<string>();

    public void Save(params (string Name, JsonNode? Value)[] changes)
    {
        foreach (var (name, value) in changes)
        {
            Data[name] = value?.DeepClone();
        }

        file.Position = 0;
        file.Write(Encoding.UTF8.GetBytes(Data.ToJsonString(Texts.Readable)));
        file.SetLength(file.Position);
        file.Flush(true);
    }

    public void Dispose() => file.Dispose();

    private JsonObject Read()
    {
        if (file.Length == 0)
        {
            return new JsonObject();
        }

        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        var data = JsonNode.Parse(bytes) as JsonObject;
        return data?["format"]?.GetValue<int>() == 1 ? data : throw new FormatException();
    }
}
