using System;
using System.Collections.Generic;

namespace U8Co
{
    // periods/close 的总账步骤经 U8 应用服务时（PeriodRun.GlViaService）的编排。U8 自己提交，进不了桥的事务，所以：
    // 请求事务里对全部步骤做桥的检查、只写其他模块（总账步骤只在内存里记成已改）→ 提交 → 逐个总账期间调用服务
    // （结账：月末结账检查 → 结账；取消结账：直接取消）。结账顺序里总账最后；取消结账只能单个模块，总账取消结账没有别的步骤。
    // 总账步骤失败时前面已提交的不回滚，错误里列出（Partial）。预演不经服务（PeriodClose.Run 预演时 GlViaService 为假）：
    // 同 12f4f11，整个计划在请求事务里执行、只改标志，提交钩子回滚（rollback），不调月末结账检查、不写 U8 的检查报告。
    internal static class PeriodGlRun
    {
        // 开始一次检查、一次结账 / 取消结账至少要剩的请求时间（秒，含回读预留 10 秒）。
        internal const int CheckSeconds = 25;
        internal const int SettleSeconds = 15;

        internal static bool ByService(PeriodRun run, int[] step)
        {
            return run.GlViaService && step[0] == PeriodModules.Gl;
        }

        // 按执行顺序取一类步骤：service 为真是经 U8 应用服务的，否则是在请求事务里写的。纯函数，--selftest 用。
        internal static List<int[]> Pick(PeriodRun run, bool service)
        {
            return run.Steps.FindAll(delegate(int[] step) { return ByService(run, step) == service; });
        }

        // 请求事务做完后提交还是回滚（written：事务里写的步数；total：全部步数）。没有服务步骤时照常提交（预演由提交钩子回滚）；
        // 有服务步骤（不会是预演）时事务里什么也没写就回滚放锁。纯函数，--selftest 用。
        internal static bool Commits(int written, int total)
        {
            return written > 0 || total == 0;
        }

        // 纯函数，--selftest 用。deadlineTicks 为 0 表示没有时限。
        internal static bool Enough(long deadlineTicks, long nowTicks, int seconds)
        {
            return deadlineTicks <= 0 || deadlineTicks - nowTicks >= seconds * TimeSpan.TicksPerSecond;
        }

        // 写其他模块之前：总账步骤要用的登录对象和请求时间，不满足时整批不做。
        internal static void Ready(WorkContext ctx, PeriodRun run)
        {
            List<int[]> steps = Pick(run, true);
            if (steps.Count == 0)
            {
                return;
            }
            if (ctx.Session == null)
            {
                throw new BridgeException(500, "internal", "总账月末结账需要登录对象");
            }
            GlFxHttp.CheckToken(ctx.Session.Token);
            NeedTime(ctx, steps[0], run.Ask.Close ? CheckSeconds : SettleSeconds);
        }

        // 请求事务结束之后调用。没有服务步骤时（含预演）什么也不做。
        internal static void Execute(WorkContext ctx, PeriodRun run)
        {
            List<int[]> steps = Pick(run, true);
            if (steps.Count == 0)
            {
                return;
            }
            List<int[]> done = Pick(run, false);
            foreach (int[] step in steps)
            {
                try
                {
                    One(ctx, run.Ask.Close, step);
                }
                catch (BridgeException ex)
                {
                    throw Partial(run, done, ex);
                }
                catch (Exception ex)
                {
                    if (done.Count == 0)
                    {
                        throw;
                    }
                    throw Partial(run, done, new BridgeException(500, "internal",
                        At(step) + "出错：" + GlPostTx.FirstLine(ex.Message)));
                }
                done.Add(step);
                // 这一期已经 U8 应用服务提交：之后的失败不能让幂等台账的 claimed 被放掉。
                IdemMark.Touched();
            }
        }

        static void One(WorkContext ctx, bool close, int[] step)
        {
            // 每个 HTTP 调用有自己的超时；前面跑过长脚本、或有多个总账期间时，看门狗按这一步重新起算。
            Watchdog.Restore();
            if (close)
            {
                NeedTime(ctx, step, CheckSeconds);
                PeriodGlCheck check = PeriodGlSvc.Check(ctx, step[1], step[2]);
                if (!check.Passed)
                {
                    throw new BridgeException(409, "state_mismatch", check.Message(step[1], step[2]));
                }
            }
            NeedTime(ctx, step, SettleSeconds);
            PeriodGlSvc.Settle(ctx, step[1], step[2], close);
        }

        static void NeedTime(WorkContext ctx, int[] step, int seconds)
        {
            if (!Enough(ctx.Item.DeadlineUtcTicks, DateTime.UtcNow.Ticks, seconds))
            {
                throw new BridgeException(409, "state_mismatch", At(step) + PeriodIa.TimeShort);
            }
        }

        // 已有步骤提交之后的失败：状态码、错误码与已有 detail 不变，消息列出已做完的，detail 补充 done、pending（{module, fiscal_year, period}）。
        // 纯函数，--selftest 用。
        internal static BridgeException Partial(PeriodRun run, List<int[]> done, BridgeException ex)
        {
            if (done.Count == 0 || IsPartial(ex))
            {
                return ex;
            }
            string verb = run.Ask.Close ? "结账" : "取消结账";
            string message = ex.Message + "。本次请求已" + verb + "并提交、不会回滚：" + Summary(done)
                + "（见 detail.done，未完成的见 detail.pending）";
            Dictionary<string, object> detail = ex.Detail != null
                ? new Dictionary<string, object>(ex.Detail)
                : new Dictionary<string, object>();
            detail["done"] = Items(done);
            detail["pending"] = Items(run.Steps.FindAll(delegate(int[] step) { return !done.Contains(step); }));
            return ex.WithMessage(message).WithDetail(detail);
        }

        static bool IsPartial(BridgeException ex)
        {
            return ex.Detail != null && ex.Detail.ContainsKey("done") && ex.Detail.ContainsKey("pending");
        }

        // 按模块合并：「采购管理 2026 年 8 期至 2026 年 9 期、总账 2026 年 8 期」。纯函数，--selftest 用。
        internal static string Summary(List<int[]> steps)
        {
            List<string> parts = new List<string>();
            for (int m = 0; m < PeriodModules.Count; m++)
            {
                List<int[]> own = steps.FindAll(delegate(int[] step) { return step[0] == m; });
                if (own.Count == 0)
                {
                    continue;
                }
                string text = PeriodModules.Title(m) + " " + Month(own[0]);
                parts.Add(own.Count == 1 ? text : text + "至 " + Month(own[own.Count - 1]));
            }
            return string.Join("、", parts.ToArray());
        }

        static string Month(int[] step)
        {
            return PeriodGate.N(step[1]) + " 年 " + PeriodGate.N(step[2]) + " 期";
        }

        static string At(int[] step)
        {
            return PeriodGate.At(step[0], step[1], step[2]);
        }

        static List<object> Items(List<int[]> steps)
        {
            List<object> list = new List<object>(steps.Count);
            foreach (int[] step in steps)
            {
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["module"] = PeriodModules.Code(step[0]);
                item["fiscal_year"] = step[1];
                item["period"] = step[2];
                list.Add(item);
            }
            return list;
        }
    }
}
