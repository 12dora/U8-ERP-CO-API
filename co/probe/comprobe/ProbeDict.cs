using System;
using System.Collections;
using System.Collections.Generic;
using System.Data.Common;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace U8Co
{
    // dict.*：给要字典参数的组件方法备好字典。kind 为 hashtable（缺省）时是 System.Collections.Hashtable：
    // mscorlib 里 [ComVisible(true)]，交给 COM 时按 CCW 封送，对方拿到 mscorlib 的 IDictionary 接口；交给 .NET 方法就是 IDictionary。
    // kind 为 scripting 时是 Scripting.Dictionary（VB6 组件常用）。dict.get / dict.rows 也认其他 IDictionary 变量（如 sql 的 var）。
    internal static class ProbeDict
    {
        const BindingFlags GetItem = BindingFlags.GetProperty;

        public static void Exec(ProbeRun run, Dictionary<string, object> step)
        {
            string op = StepIo.Op(step);
            if (op == "dict.new")
            {
                New(run, step);
                return;
            }
            object dict = run.NeedRef(StepIo.Req(step, "dict"));
            if (dict == null)
            {
                throw Bad("字典变量是 null");
            }
            if (ProbeGuard.IsOpaque(dict))
            {
                // 带密句柄（如连接串生成器）不能按字典读、写或展开（ProbeGuard 规则 1）。
                throw new BridgeException(403, "secret_refused", "带密句柄（" + ProbeGuard.Display(dict) + "）不能当字典用");
            }
            if (op == "dict.set")
            {
                Set(dict, Key(run, step), Value(run, step));
                ProbeOut.Emit(ProbeOut.Begin(run, step, true));
                return;
            }
            if (op == "dict.get")
            {
                Get(run, step, dict);
                return;
            }
            if (op == "dict.rows")
            {
                Rows(run, step, dict);
                return;
            }
            throw Bad("不认识操作 " + op);
        }

        static void New(ProbeRun run, Dictionary<string, object> step)
        {
            if (!StepIo.Has(step, "var"))
            {
                throw Bad("需要变量");
            }
            string kind = StepIo.Opt(step, "kind") ?? "hashtable";
            object dict;
            if (kind == "hashtable")
            {
                dict = new Hashtable();
            }
            else if (kind == "scripting")
            {
                dict = ComUtil.Create("Scripting.Dictionary");
                if (dict == null)
                {
                    throw new BridgeException(503, "com_unavailable", "Scripting.Dictionary 未注册");
                }
            }
            else
            {
                throw Bad("kind 只能是 hashtable 或 scripting");
            }
            Line line = ProbeOut.Begin(run, step, true);
            ProbeOut.Keep(run, step, dict, line);
            line.Str("kind", kind);
            ProbeOut.Emit(line);
        }

        static object Key(ProbeRun run, Dictionary<string, object> step)
        {
            if (!StepIo.Has(step, "key"))
            {
                throw Bad("缺少 key");
            }
            object key = ProbeNetArgs.Arg(run, step["key"]);
            if (key == null || key is TypedNull)
            {
                throw Bad("key 不能是 null");
            }
            return key;
        }

        static object Value(ProbeRun run, Dictionary<string, object> step)
        {
            if (!StepIo.Present(step, "value"))
            {
                throw Bad("缺少 value");
            }
            object value = ProbeNetArgs.Arg(run, step["value"]);
            return value is TypedNull ? null : value;
        }

        static void Set(object dict, object key, object value)
        {
            IDictionary map = dict as IDictionary;
            if (map != null)
            {
                map[key] = value;
                return;
            }
            NeedCom(dict);
            if (Values.Flag(ComUtil.Call(dict, "Exists", new object[] { key })))
            {
                ComUtil.Call(dict, "Remove", new object[] { key });
            }
            ComUtil.Call(dict, "Add", new object[] { key, value });
        }

        static void Get(ProbeRun run, Dictionary<string, object> step, object dict)
        {
            object key = Key(run, step);
            if (key is string)
            {
                ProbeGuard.Member((string)key);
            }
            object value;
            if (!TryItem(dict, key, out value))
            {
                throw new BridgeException(404, "not_found", "字典里没有键 " + KeyText(key));
            }
            Line line = ProbeOut.Begin(run, step, true);
            ProbeOut.Keep(run, step, value, line);
            line.Raw("value", new NetOut(20).Value(value));
            ProbeOut.Emit(line);
        }

        // 报错里的键：带密句柄不调 ToString，只给类型名。
        static string KeyText(object key)
        {
            if (ProbeGuard.IsOpaque(key))
            {
                return "<opaque:" + ProbeGuard.Display(key) + ">";
            }
            return Convert.ToString(key);
        }

        static bool TryItem(object dict, object key, out object value)
        {
            value = null;
            IDictionary map = dict as IDictionary;
            if (map != null)
            {
                if (!map.Contains(key))
                {
                    return false;
                }
                value = map[key];
                return true;
            }
            NeedCom(dict);
            if (!Values.Flag(ComUtil.Call(dict, "Exists", new object[] { key })))
            {
                return false;
            }
            value = dict.GetType().InvokeMember("Item", GetItem, null, dict, new object[] { key });
            return true;
        }

        static void Rows(ProbeRun run, Dictionary<string, object> step, object dict)
        {
            int max = StepIo.Has(step, "max") ? Nums.AsInt(step["max"]) : 50;
            if (max < 1 || max > 200)
            {
                throw Bad("max 无效");
            }
            NetOut render = new NetOut(max);
            object[] keys = Keys(dict);
            StringBuilder buf = new StringBuilder();
            buf.Append('[');
            for (int i = 0; i < keys.Length && i < max; i++)
            {
                object value;
                TryItem(dict, keys[i], out value);
                // 键名像连接串、口令的项只给 ***（值未必认得出是口令）。
                string shown = keys[i] is string && ProbeGuard.Secretish((string)keys[i]) ? "\"***\"" : render.Value(value);
                buf.Append(i > 0 ? "," : "").Append("{\"key\":").Append(render.Value(keys[i]));
                buf.Append(",\"value\":").Append(shown).Append('}');
            }
            buf.Append(']');
            Line line = ProbeOut.Begin(run, step, true);
            line.Num("count", keys.Length);
            line.Raw("items", buf.ToString());
            ProbeOut.Emit(line);
        }

        static object[] Keys(object dict)
        {
            IDictionary map = dict as IDictionary;
            if (map != null)
            {
                object[] keys = new object[map.Count];
                map.Keys.CopyTo(keys, 0);
                return keys;
            }
            NeedCom(dict);
            object raw = ComUtil.Call(dict, "Keys", new object[0]);
            Array list = raw as Array;
            if (list == null)
            {
                return new object[0];
            }
            object[] items = new object[list.Length];
            int at = 0;
            foreach (object item in list)
            {
                items[at++] = item;
            }
            return items;
        }

        static void NeedCom(object dict)
        {
            if (!Marshal.IsComObject(dict))
            {
                throw Bad("变量不是字典（IDictionary 或 Scripting.Dictionary）");
            }
        }

        static BridgeException Bad(string message)
        {
            return new BridgeException(400, "bad_request", message);
        }
    }

    // $sysconn：login 之后在 UFSystem 库上另开一条 ADO 连接（登录连接串换掉库名）。U8Login 不直接给 UFSystem 的连接，
    // 桥自己也只在账套连接上用 UFSystem.. 前缀跨库读；这里给探针单独一条，方便直接调要系统库连接的组件方法。
    // 打不开（账号无权等）不算登录失败：$sysconn 为 null。连接串不输出。
    internal static class ProbeSysConn
    {
        public static object Open(string accountConn)
        {
            string text;
            try
            {
                text = SystemText(accountConn);
            }
            catch (Exception)
            {
                return null;
            }
            ProbeSecret.HideConn(text);
            try
            {
                return ProbeAdo.Open(text);
            }
            catch (Exception)
            {
                return null;
            }
        }

        static string SystemText(string accountConn)
        {
            DbConnectionStringBuilder b = new DbConnectionStringBuilder();
            b.ConnectionString = accountConn ?? "";
            b.Remove("Database");
            b["Initial Catalog"] = "UFSystem";
            return b.ConnectionString;
        }
    }
}
