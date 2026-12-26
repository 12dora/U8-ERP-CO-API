// 新增销售订单的示例，行为与 ../u8co_example.py 相同（order.json 的写法、环境变量、状态文件、退出码见该文件开头）。
// dotnet run -- order.json            预演，不写入
// dotnet run -- order.json --commit   用户确认预演之后写入一次，再读回核对
using U8CoExample;

if (args.Length is < 1 or > 2 || (args.Length == 2 && args[1] != "--commit"))
{
    Console.Error.WriteLine("用法：dotnet run -- order.json [--commit]");
    return 2;
}

try
{
    return await OrderFlow.RunAsync(args[0], args.Length == 2);
}
catch (U8CoException error)
{
    Console.Error.WriteLine("接口拒绝了请求，处理好原因后原样再运行：" + error.Message);
}
catch (U8CoUnclearException error)
{
    Console.Error.WriteLine("没有拿到可信的应答，稍后原样再运行：" + error.Message);
}
catch (U8CoStopException error)
{
    Console.Error.WriteLine("停止：" + error.Message);
}

return 1;
