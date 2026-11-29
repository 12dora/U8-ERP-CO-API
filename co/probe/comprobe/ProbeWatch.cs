using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace U8Co
{
    // 单步超时（防模态窗口、挂起）：call 和 net.* 步骤可带 timeout_s（1–900 秒，缺省 300；http.post 是 1–300，缺省 60）。步骤开始前由主线程上好，
    // 返回后撤掉；到点仍未返回，看门狗线程输出一行错误 JSON 并以退出码 3 结束进程（登录对象来不及登出，许可点随进程释放）。
    // 写到一半被中止的数据由调试会话的还原清掉。
    internal static class ProbeWatch
    {
        public const int ExitCode = 3;
        const int DefaultSeconds = 300;
        const int MaxSeconds = 900;
        static readonly string[] Timed = new string[]
        {
            "call", "net.context", "net.load", "net.new", "net.call", "net.get", "net.set", "net.methods"
        };
        static readonly object Gate = new object();
        static Thread _thread;
        static bool _armed;
        static bool _fired;
        static int _started;
        static int _seconds;
        static int _index;
        static string _op;

        // 不计时的步骤返回 0（sql 的 timeout_s 是命令超时，另由 ProbeSql 处理）。脚本解析时先调一遍做校验。
        // http.post 自己的超时缺省 60、最多 300 秒（ProbeHttp），看门狗在它之后几秒才动手。
        public static int Seconds(Dictionary<string, object> step)
        {
            if (StepIo.Op(step) == "http.post")
            {
                return ProbeHttp.WatchSeconds(step);
            }
            if (Array.IndexOf(Timed, StepIo.Op(step)) < 0)
            {
                return 0;
            }
            if (!StepIo.Has(step, "timeout_s"))
            {
                return DefaultSeconds;
            }
            int value = Nums.AsInt(step["timeout_s"]);
            if (value < 1 || value > MaxSeconds)
            {
                throw new BridgeException(400, "bad_request", "timeout_s 超出范围（1–900）");
            }
            return value;
        }

        public static void Arm(int index, string op, int seconds)
        {
            if (seconds <= 0)
            {
                return;
            }
            lock (Gate)
            {
                if (_thread == null)
                {
                    _thread = new Thread(Loop);
                    _thread.IsBackground = true;
                    _thread.Name = "comprobe-watch";
                    _thread.Start();
                }
                _index = index;
                _op = op;
                _seconds = seconds;
                _started = Environment.TickCount;
                _armed = true;
                Monitor.PulseAll(Gate);
            }
        }

        // 步骤返回（finally）时撤弦。
        public static void Disarm()
        {
            Claim();
        }

        // 主线程输出结果行之前、步骤返回时调用，与看门狗判超时在 Gate 下互斥，只有一方赢：
        // 主线程先认领，本步就不再算超时；看门狗先判了超时，主线程在这里永远停住（不输出、不开始下一步、不返回退出码），
        // 由看门狗写唯一的最后一行并以退出码 3 结束进程。
        public static void Claim()
        {
            bool fired;
            lock (Gate)
            {
                fired = _fired;
                if (!fired && _armed)
                {
                    _armed = false;
                    Monitor.PulseAll(Gate);
                }
            }
            if (fired)
            {
                Thread.Sleep(Timeout.Infinite);
            }
        }

        static void Loop()
        {
            while (true)
            {
                string line = Wait();
                if (line != null)
                {
                    Fire(line);
                    return;
                }
            }
        }

        // 没上弦就等；上了弦等到点；到点仍上着弦返回要输出的那一行。
        static string Wait()
        {
            lock (Gate)
            {
                if (!_armed)
                {
                    Monitor.Wait(Gate);
                    return null;
                }
                long elapsed = (long)unchecked((uint)(Environment.TickCount - _started));
                long left = (long)_seconds * 1000 - elapsed;
                if (left > 0)
                {
                    Monitor.Wait(Gate, (int)Math.Min(left, int.MaxValue));
                    return null;
                }
                _armed = false;
                _fired = true;
                return Expired();
            }
        }

        static string Expired()
        {
            Line line = new Line();
            line.Bool("ok", false);
            line.Num("i", _index);
            line.Str("op", _op);
            line.Num("status", 504);
            line.Str("code", "step_timeout");
            line.Str("message", "超过 " + _seconds.ToString(CultureInfo.InvariantCulture)
                + " 秒没有返回（可能弹出了模态窗口或卡住），已终止 comprobe");
            return line.End();
        }

        // Environment.Exit 可能被卡住的终结器拖住：20 秒后仍没退出就直接结束进程。
        static void Fire(string line)
        {
            try
            {
                Console.Out.WriteLine(line);
                Console.Out.Flush();
            }
            catch (Exception)
            {
            }
            Thread killer = new Thread(Kill);
            killer.IsBackground = true;
            killer.Start();
            Environment.Exit(ExitCode);
        }

        static void Kill()
        {
            Thread.Sleep(20000);
            try
            {
                Process.GetCurrentProcess().Kill();
            }
            catch (Exception)
            {
            }
        }
    }
}
