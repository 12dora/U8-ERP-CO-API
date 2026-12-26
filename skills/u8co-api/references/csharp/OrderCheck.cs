using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace U8CoExample;

/// <summary>写入后的读回核对。读不回来不影响订单已经保存。</summary>
public static class OrderCheck
{
    private static readonly string[] HeadFields = { "ccuscode", "ddate", "cstcode", "cdepcode", "cpersoncode", "cexch_name" };
    private static readonly string[] LineFields = { "cinvcode", "iquantity", "itaxunitprice", "iunitprice" };
    private static readonly string[] Numbers = { "iquantity", "itaxunitprice", "iunitprice" };

    public static async Task<int> VerifyAsync(U8CoClient client, JsonObject body, JsonObject result)
    {
        Console.WriteLine($"订单已保存：id={result["id"]} 单号={result["code"]}");
        foreach (var warning in result["parity_warnings"] as JsonArray ?? new JsonArray())
        {
            Console.WriteLine("U8 写后提醒：" + Texts.Of(warning));
        }

        var names = new List<string>();
        var problems = new List<string>();
        try
        {
            var query = new JsonObject { ["type"] = OrderFlow.Type, ["id"] = result["id"]!.DeepClone() };
            Compare(body, await client.PostAsync("vouchers/load", query), names, problems);
        }
        catch (Exception error) when (error is U8CoException or U8CoUnclearException or InvalidCastException)
        {
            Console.Error.WriteLine("只差读回核对没有完成，不要重新下单：" + error.Message);
            return 3;
        }

        if (problems.Count > 0)
        {
            Console.Error.WriteLine("订单已保存，下面几项不一致或没能核对，在 U8 里核对，不要重新下单：\n" + string.Join("\n", problems));
            return 3;
        }

        Console.WriteLine("已核对一致：" + string.Join("、", names.Distinct()));
        return 0;
    }

    /// <summary>names 收已比对的字段，problems 收差异和没能核对的字段。</summary>
    private static void Compare(JsonObject body, JsonObject saved, List<string> names, List<string> problems)
    {
        var masked = (saved["masked_fields"] as JsonArray ?? new JsonArray()).Select(name => Texts.Of(name).ToLowerInvariant()).ToHashSet();
        void Part(string place, string[] known, JsonObject want, JsonObject got)
        {
            foreach (var name in known.Where(name => Texts.Of(want[name]).Length > 0))
            {
                names.Add(name);
                if (masked.Contains(name) || got[name] == null)
                {
                    problems.Add($"{place}.{name}：没有核对，{(masked.Contains(name) ? "操作员无权查看" : "读回的单据没有这个值")}");
                }
                else if (!Same(name, Texts.Of(want[name]), Texts.Of(got[name])))
                {
                    problems.Add($"{place}.{name}：订单 {Texts.Of(want[name])}，U8 {Texts.Of(got[name])}");
                }
            }
        }

        var head = saved["head"] as JsonObject ?? throw new U8CoUnclearException("读回的单据没有 head");
        var lines = saved["lines"] as JsonArray ?? throw new U8CoUnclearException("读回的单据没有 lines");
        var wanted = (JsonArray)body["lines"]!;
        Part("head", HeadFields, (JsonObject)body["head"]!, head);
        if (wanted.Count != lines.Count)
        {
            problems.Add($"明细行数：订单 {wanted.Count}，U8 {lines.Count}");
        }

        for (var at = 0; at < Math.Min(wanted.Count, lines.Count); at++)
        {
            Part($"lines.{at}", LineFields, (JsonObject)wanted[at]!, (JsonObject)lines[at]!);
        }
    }

    private static bool Same(string name, string want, string got)
    {
        if (Numbers.Contains(name))
        {
            return decimal.TryParse(want, NumberStyles.Float, CultureInfo.InvariantCulture, out var left)
                && decimal.TryParse(got, NumberStyles.Float, CultureInfo.InvariantCulture, out var right) && left == right;
        }

        string Clean(string text) => name == "ddate" && text.Length > 10 ? text[..10] : text.Trim();
        return string.Equals(Clean(want), Clean(got), StringComparison.OrdinalIgnoreCase);
    }
}
