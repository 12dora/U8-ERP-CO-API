using System.Text.Json;
using System.Text.Json.Nodes;

namespace U8CoExample;

/// <summary>预演、写一次、应答丢失后查第一次的结果；重新运行时只查，不再发送。判断不了就停下并保留状态文件。</summary>
public static class OrderFlow
{
    public const string Type = "sale_order";
    public const string Create = "vouchers/create";
    private static readonly string[] Policy = { "write_frozen", "write_window", "write_quota", "write_policy_unavailable" };

    public static async Task<int> RunAsync(string orderFile, bool commit)
    {
        var body = OrderInput.Read(orderFile);
        var context = OrderInput.Context(body);
        using var client = OrderInput.Connect(context);
        using var state = new OrderState(orderFile + ".state.json");
        if (!commit)
        {
            return await PreviewAsync(client, context, body, state);
        }

        CheckState(state, context, body);
        var result = await SubmitAsync(client, state);
        client.Start();
        return await OrderCheck.VerifyAsync(client, body, result);
    }

    /// <summary>预演并记下给用户看过的内容。先记下「预演中」：预演的应答不清楚时也可能已经写入。</summary>
    private static async Task<int> PreviewAsync(U8CoClient client, JsonObject context, JsonObject body, OrderState state)
    {
        if (state.Stage is "sending" or "saved")
        {
            throw new U8CoStopException($"{state.Path} 存在：这个订单已经发送过，加 --commit 查看结果");
        }

        StopIfClosed(state);
        var candidates = await SameDayOrdersAsync(client, body);
        state.Save(
            ("format", 1), ("stage", "previewing"), ("context", context), ("body", body), ("key", Guid.NewGuid().ToString()),
            ("candidates", JsonSerializer.SerializeToNode(candidates)), ("first_sent", null), ("error", null), ("lookup", null), ("result", null));
        var dry = (JsonObject)body.DeepClone();
        dry["dry_run"] = true;
        JsonObject reply;
        try
        {
            reply = await client.PostAsync(Create, dry);
        }
        catch (U8CoException error)
        {
            state.Save(("stage", "new"), ("error", error.Record));
            throw;
        }
        catch (U8CoUnclearException error)
        {
            state.Save(("error", error.Record));
            throw InDoubt(state, "预演没有拿到可信的应答");
        }

        Console.WriteLine(reply.ToJsonString(Texts.Readable));
        if (!U8CoClient.Is(reply["dry_run"], JsonValueKind.True))
        {
            throw InDoubt(state, "应答不是预演结果，可能已经写入");
        }

        var complete = Complete(reply, body["lines"]!.AsArray().Count);
        state.Save(("stage", complete ? "ready" : "new"));
        if (!complete)
        {
            Console.Error.WriteLine("预演不完整（单据或明细行数不符，或内容被省略），未写入，且不可写入");
            return 3;
        }

        Console.WriteLine("仅执行了预演，未写入。用户确认后请加 --commit。");
        if (candidates.Count > 0)
        {
            Console.WriteLine($"当天该客户已有订单 id={string.Join(",", candidates)}，请用户确认不是重复下单");
        }

        return candidates.Count > 0 ? 4 : 0;
    }

    private static bool Complete(JsonObject reply, int count)
    {
        var truncated = U8CoClient.Is((reply["detail"] as JsonObject)?["truncated"], JsonValueKind.True);
        return !truncated && Texts.Of(reply["type"]) == Type && reply["docs"] is JsonArray { Count: 1 } docs
            && docs[0] is JsonObject doc && Texts.Of(doc["type"]) == Type && doc["head"] is JsonObject { Count: > 0 }
            && Texts.Of(doc["lines_total"]) == count.ToString() && (doc["lines"] as JsonArray)?.Count == count;
    }

    /// <summary>已经写入的也要比较：换了账套，同一个 id 是别的单据。</summary>
    private static void CheckState(OrderState state, JsonObject context, JsonObject body)
    {
        if (state.Stage == "new")
        {
            throw new U8CoStopException("尚未完成完整预演：请先不带 --commit 运行，经用户确认结果后再写入");
        }

        var changed = Differences((JsonObject)state.Data["context"]!, context).Concat(Differences(state.Body, body)).ToList();
        if (changed.Count > 0)
        {
            var how = state.Stage == "ready" ? "重新预演" : "先按原样处理完；改过的订单另存为新文件名，从预演开始";
            throw new U8CoStopException($"与 {state.Path} 记录的不同，{how}。\n" + string.Join("\n", changed));
        }

        StopIfClosed(state);
    }

    private static void StopIfClosed(OrderState state)
    {
        if (state.Stage == "refused")
        {
            throw new U8CoStopException(
                $"未写入，接口已拒绝：{Texts.Of(state.Data["error"])}\n"
                + $"处理原因后，将修改后的订单另存为新文件名（未修改订单时删除 {state.Path}），再从预演开始");
        }

        if (state.Stage == "previewing")
        {
            throw InDoubt(state, "上次预演没有拿到可信的应答");
        }
    }

    private static IEnumerable<string> Differences(JsonObject then, JsonObject now) =>
        now.Where(item => !JsonNode.DeepEquals(then[item.Key], item.Value))
            .Select(item => $"{item.Key}：记录为 {Texts.Of(then[item.Key])}，当前为 {Texts.Of(item.Value)}");

    /// <summary>写入一次并记下结果。上次运行发送过的只查结果，不再发送。</summary>
    private static async Task<JsonObject> SubmitAsync(U8CoClient client, OrderState state)
    {
        if (state.Stage == "saved")
        {
            return (JsonObject)state.Data["result"]!;
        }

        var result = state.Stage == "sending" ? await FirstResultAsync(client, state) : await SendAsync(client, state);
        if (result == null)
        {
            throw InDoubt(state, "接口没有上次写入的记录，这不能说明没有写入");
        }

        state.Save(("stage", "saved"), ("result", result));
        return result;
    }

    private static async Task CheckCandidatesAsync(U8CoClient client, OrderState state)
    {
        var known = state.Data["candidates"]!.AsArray().Select(id => id!.GetValue<long>());
        var added = (await SameDayOrdersAsync(client, state.Body)).Except(known).ToList();
        if (added.Count > 0)
        {
            throw InDoubt(state, $"预演之后当天该客户多出订单 id={string.Join(",", added)}");
        }
    }

    /// <summary>写入。只在这一次运行之内用原键原文重发，每次发送前都确认没有多出订单。</summary>
    private static async Task<JsonObject> SendAsync(U8CoClient client, OrderState state)
    {
        var unclear = false;
        while (true)
        {
            await CheckCandidatesAsync(client, state);
            var sent = state.Data["first_sent"] ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
            state.Save(("stage", "sending"), ("first_sent", sent)); // 先落盘再发送
            try
            {
                return Created(await client.PostAsync(Create, state.Body, state.Key));
            }
            catch (U8CoUnclearException error)
            {
                state.Save(("error", error.Record));
                Console.Error.WriteLine("结果未知，查第一次的结果：" + error.Message);
                var result = await FirstResultAsync(client, state);
                if (result != null)
                {
                    return result;
                }

                unclear = unclear ? throw InDoubt(state, "两次发送都没有拿到结果") : true;
            }
            catch (U8CoException error)
            {
                // 前面有一次不清楚时，这次被拒绝不能说明那次没有写入。
                state.Save(("stage", unclear ? "sending" : error.Retryable ? "ready" : "refused"), ("error", error.Record));
                if (!error.Retryable)
                {
                    StopIfClosed(state);
                    throw InDoubt(state, "前一次发送的结果不清楚");
                }

                if (Policy.Contains(error.Code) || error.RetryAfter > client.Left - U8CoClient.RequestSeconds)
                {
                    var when = DateTime.Now.AddSeconds(error.RetryAfter);
                    throw new U8CoStopException($"这次没有执行：{error.Message}\n{when:yyyy-MM-dd HH:mm:ss} 之后原样再运行");
                }

                await Task.Delay(TimeSpan.FromSeconds(error.RetryAfter));
            }
        }
    }

    /// <summary>用原键查第一次的结果；null 是接口没有记录。</summary>
    private static async Task<JsonObject?> FirstResultAsync(U8CoClient client, OrderState state)
    {
        var last = "第一次请求一直在执行";
        for (var attempt = 0; attempt < 6; attempt++)
        {
            await Task.Delay(TimeSpan.FromSeconds(attempt == 0 ? 0 : 5));
            string progress;
            try
            {
                var query = new JsonObject { ["path"] = "/v1/co/" + Create, ["key"] = state.Key };
                var record = await client.PostAsync("idempotency/get", query);
                state.Save(("lookup", record));
                if (U8CoClient.Is(record["found"], JsonValueKind.False))
                {
                    return null;
                }

                progress = Texts.Of(record["state"]);
                if (progress == "ok")
                {
                    return Created(record["response"] as JsonObject);
                }
            }
            catch (Exception error) when (error is U8CoException or U8CoUnclearException)
            {
                last = error.Message;
                continue;
            }

            if (progress != "in_flight")
            {
                throw InDoubt(state, "接口也不知道第一次的结果");
            }
        }

        throw new U8CoStopException($"查不到第一次的结果，稍后原样再运行。状态保留在 {state.Path}：{last}");
    }

    /// <summary>当天该客户的全部订单，逐页读完。</summary>
    private static async Task<List<long>> SameDayOrdersAsync(U8CoClient client, JsonObject body)
    {
        var found = new List<long>();
        var query = new JsonObject
        {
            ["type"] = Type,
            ["partner"] = body["head"]!["ccuscode"]!.DeepClone(),
            ["date_from"] = body["head"]!["ddate"]!.DeepClone(),
            ["date_to"] = body["head"]!["ddate"]!.DeepClone(),
            ["limit"] = 200,
        };
        while (true)
        {
            var reply = await client.PostAsync("vouchers/search", query);
            found.AddRange(reply["items"]!.AsArray().Select(item => item!["id"]!.GetValue<long>()));
            if (Texts.Of(reply["next"]).Length == 0)
            {
                return found;
            }

            query["after"] = reply["next"]!.DeepClone();
        }
    }

    /// <summary>新增成功的应答要有单据类型和主键，否则不算成功。</summary>
    private static JsonObject Created(JsonObject? answer)
    {
        var good = U8CoClient.Is(answer?["ok"], JsonValueKind.True) && Texts.Of(answer?["type"]) == Type
            && U8CoClient.Is(answer?["id"], JsonValueKind.Number) && long.TryParse(Texts.Of(answer?["id"]), out var id) && id > 0;
        return good ? (JsonObject)answer!.DeepClone() : throw new U8CoUnclearException("不是新增成功的应答：" + Texts.Of(answer));
    }

    private static U8CoStopException InDoubt(OrderState state, string reason)
    {
        var known = new[] { "error", "lookup" }.Where(name => state.Data[name] != null).Select(name => $"{name}：{Texts.Of(state.Data[name])}");
        return new U8CoStopException(
            $"{reason}。接口的答复：{(known.Any() ? string.Join("\n", known) : "无")}\n"
            + "在 U8 里按客户、日期、存货核对（答复里有单号就先查单号）：已有这张就不用再写；"
            + $"由人确认没有之后，才可以删除 {state.Path}，再从预演开始");
    }
}
