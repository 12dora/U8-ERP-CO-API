using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace U8Co
{
    internal sealed class NetTarget
    {
        public object Obj;
        public Type Type;
        public bool Static;
    }

    // net.*：晚绑定调用 U8 自己的 .NET 组件（反射，不引用这些程序集）。实例成员用 target（$var），
    // 静态成员用 assembly（net.load 得到的 $var）+ type。net.new、net.call、net.set 是写步骤（ProbeMain.WriteOps）。
    // U8 抛的异常由 ProbeOut.Fail 解开 TargetInvocationException，输出内层的 message 和类型名。
    internal static class ProbeNet
    {
        public static void Exec(ProbeRun run, Dictionary<string, object> step)
        {
            string op = StepIo.Op(step);
            if (op == "net.context")
            {
                ProbeNetCtx.Context(run, step);
                return;
            }
            if (op == "net.load")
            {
                Load(run, step);
                return;
            }
            if (op == "net.new")
            {
                New(run, step);
                return;
            }
            if (op == "net.call")
            {
                Call(run, step);
                return;
            }
            if (op == "net.get" || op == "net.set")
            {
                Member(run, step, op == "net.set");
                return;
            }
            if (op == "net.methods")
            {
                ProbeNetList.Methods(run, step, Target(run, step));
                return;
            }
            throw new BridgeException(400, "bad_request", "不认识操作 " + op);
        }

        public static Type TypeIn(Assembly asm, string name)
        {
            Type type;
            try
            {
                type = asm.GetType(name, false);
            }
            catch (Exception ex)
            {
                throw ProbeNetCtx.Unavailable("类型 " + name + " 加载失败：" + ProbeNetHost.FirstLine(ex.Message));
            }
            if (type == null)
            {
                throw new BridgeException(404, "not_found", "找不到类型 " + name);
            }
            return type;
        }

        static void Load(ProbeRun run, Dictionary<string, object> step)
        {
            if (!StepIo.Has(step, "var"))
            {
                throw Bad("需要变量");
            }
            Assembly asm = ProbeNetHost.Load(StepIo.Req(step, "dir"), StepIo.Req(step, "assembly"));
            Line line = ProbeOut.Begin(run, step, true);
            ProbeOut.Keep(run, step, asm, line);
            line.Str("value", asm.FullName);
            line.Str("file_version", ProbeNetHost.FileVersion(asm));
            ProbeOut.Emit(line);
        }

        static void New(ProbeRun run, Dictionary<string, object> step)
        {
            if (!StepIo.Has(step, "var"))
            {
                throw Bad("需要变量");
            }
            Type type = NeedType(run, step);
            ProbeGuard.Target(null, type);
            string[] names;
            object[] raw = ProbeNetArgs.Read(run, StepIo.List(step, "args"), false, out names);
            ProbeGuard.Args(type, raw);
            bool opaqueArgs = ProbeGuard.AnyOpaque(raw);
            object obj;
            string signature;
            ConstructorInfo[] ctors = type.GetConstructors();
            if (raw.Length == 0 && type.IsValueType)
            {
                obj = Activator.CreateInstance(type);
                signature = type.Name + "()";
            }
            else
            {
                if (ctors.Length == 0)
                {
                    throw Bad("类型 " + type.FullName + " 没有公共构造函数");
                }
                Picked picked = ProbeNetArgs.Pick(ctors, raw, null, type.FullName);
                obj = ((ConstructorInfo)picked.Method).Invoke(picked.Args);
                signature = ProbeNetList.Signature(picked.Method);
            }
            if (opaqueArgs)
            {
                // 拿带密句柄构造出来的对象可能装着它（CR-F P1-3）。
                ProbeGuard.Mark(obj);
            }
            Line line = ProbeOut.Begin(run, step, true);
            ProbeOut.Keep(run, step, obj, line);
            line.Str("type", type.FullName);
            line.Str("signature", signature);
            ProbeOut.Emit(line);
        }

        static void Call(ProbeRun run, Dictionary<string, object> step)
        {
            NetTarget target = Target(run, step);
            string method = StepIo.Req(step, "method");
            ProbeGuard.Target(target.Obj, target.Type);
            ProbeGuard.Method(method);
            string[] names;
            object[] raw = ProbeNetArgs.Read(run, StepIo.List(step, "args"), true, out names);
            int[] refs = ProbeNetArgs.Refs(StepIo.List(step, "byref"), raw.Length);
            Picked picked = ProbeNetArgs.Pick(Methods(target, method), raw, refs, target.Type.Name + "." + method);
            ProbeGuard.Args(picked.Method.DeclaringType, picked.Args);
            bool opaqueArgs = ProbeGuard.AnyOpaque(picked.Args);
            object ret = picked.Method.Invoke(target.Obj, picked.Args);
            if (opaqueArgs)
            {
                ProbeGuard.MarkAll(ret, picked.Args, refs);
            }
            WriteBack(run, names, picked.Args, refs);
            NetOut render = Render(run, step);
            Line line = ProbeOut.Begin(run, step, true);
            line.Str("signature", ProbeNetList.Signature(picked.Method));
            ProbeOut.Keep(run, step, ret, line);
            line.Raw("value", render.Value(ret));
            if (refs != null)
            {
                line.Raw("refs", RefValues(render, picked.Args, refs));
                Written(line, names, refs);
            }
            ProbeOut.Emit(line);
        }

        static void Member(ProbeRun run, Dictionary<string, object> step, bool write)
        {
            NetTarget target = Target(run, step);
            string name = StepIo.Req(step, "prop");
            ProbeGuard.Target(target.Obj, target.Type);
            ProbeGuard.Member(name);
            MemberInfo member = Find(target, name);
            if (write)
            {
                if (!StepIo.Present(step, "value"))
                {
                    throw Bad("缺少 value");
                }
                object value0 = ProbeNetArgs.Arg(run, step["value"]);
                ProbeGuard.Args(target.Type, new object[] { value0 });
                ProbeNetMember.Write(target, member, value0);
                if (ProbeGuard.AnyOpaque(new object[] { value0 }))
                {
                    // 被写进带密句柄的对象从此也带密。
                    ProbeGuard.Mark(target.Obj);
                }
                ProbeOut.Emit(ProbeOut.Begin(run, step, true));
                return;
            }
            object value = ProbeNetMember.Read(target, member);
            Line line = ProbeOut.Begin(run, step, true);
            ProbeOut.Keep(run, step, value, line);
            line.Raw("value", Render(run, step).Value(value));
            ProbeOut.Emit(line);
        }

        // target 与 assembly + type 二选一。
        public static NetTarget Target(ProbeRun run, Dictionary<string, object> step)
        {
            bool byObject = StepIo.Has(step, "target");
            if (byObject == (StepIo.Has(step, "type") || StepIo.Has(step, "assembly")))
            {
                throw Bad("target 与 assembly + type 只能给一种");
            }
            NetTarget target = new NetTarget();
            if (!byObject)
            {
                target.Type = NeedType(run, step);
                target.Static = true;
                return target;
            }
            object obj = run.NeedRef(StepIo.Req(step, "target"));
            if (obj == null)
            {
                throw Bad("目标是 null");
            }
            if (Marshal.IsComObject(obj))
            {
                throw Bad("目标是 COM 对象，请用 call / get / set");
            }
            target.Obj = obj;
            target.Type = obj.GetType();
            return target;
        }

        static Type NeedType(ProbeRun run, Dictionary<string, object> step)
        {
            Assembly asm = run.NeedRef(StepIo.Req(step, "assembly")) as Assembly;
            if (asm == null)
            {
                throw Bad("assembly 必须是 net.load 得到的变量");
            }
            return TypeIn(asm, StepIo.Req(step, "type"));
        }

        public static BindingFlags Flags(NetTarget target)
        {
            if (target.Static)
            {
                return BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy;
            }
            return BindingFlags.Public | BindingFlags.Instance;
        }

        static MethodBase[] Methods(NetTarget target, string name)
        {
            List<MethodBase> list = new List<MethodBase>();
            foreach (MethodInfo m in target.Type.GetMethods(Flags(target)))
            {
                if (m.Name == name && !m.ContainsGenericParameters)
                {
                    list.Add(m);
                }
            }
            if (list.Count == 0)
            {
                throw new BridgeException(404, "not_found", "找不到方法 " + target.Type.FullName + "." + name);
            }
            return list.ToArray();
        }

        static MemberInfo Find(NetTarget target, string name)
        {
            PropertyInfo prop;
            try
            {
                prop = target.Type.GetProperty(name, Flags(target));
            }
            catch (AmbiguousMatchException)
            {
                throw Bad("属性 " + name + " 有多个同名定义");
            }
            if (prop != null && prop.GetIndexParameters().Length == 0)
            {
                return prop;
            }
            FieldInfo field = target.Type.GetField(name, Flags(target));
            if (field != null)
            {
                return field;
            }
            throw new BridgeException(404, "not_found", "找不到属性或字段 " + target.Type.FullName + "." + name);
        }

        static void WriteBack(ProbeRun run, string[] names, object[] args, int[] refs)
        {
            if (refs == null)
            {
                return;
            }
            for (int i = 0; i < refs.Length; i++)
            {
                string name = names[refs[i]];
                if (name != null)
                {
                    run.Put(name, args[refs[i]]);
                }
            }
        }

        static string RefValues(NetOut render, object[] args, int[] refs)
        {
            StringBuilder buf = new StringBuilder();
            buf.Append('[');
            for (int i = 0; i < refs.Length; i++)
            {
                if (i > 0)
                {
                    buf.Append(',');
                }
                buf.Append(render.Value(args[refs[i]]));
            }
            buf.Append(']');
            return buf.ToString();
        }

        static void Written(Line line, string[] names, int[] refs)
        {
            StringBuilder buf = new StringBuilder();
            int count = 0;
            buf.Append('[');
            for (int i = 0; i < refs.Length; i++)
            {
                string name = names[refs[i]];
                if (name == null)
                {
                    continue;
                }
                buf.Append(count > 0 ? "," : "").Append(Line.Quote(name));
                count++;
            }
            buf.Append(']');
            if (count > 0)
            {
                line.Raw("written", buf.ToString());
            }
        }

        static NetOut Render(ProbeRun run, Dictionary<string, object> step)
        {
            int max = 20;
            if (StepIo.Has(step, "max"))
            {
                max = Nums.AsInt(step["max"]);
                if (max < 1 || max > 200)
                {
                    throw Bad("max 超出范围（1–200）");
                }
            }
            return new NetOut(max);
        }

        static BridgeException Bad(string message)
        {
            return new BridgeException(400, "bad_request", message);
        }
    }

    internal static class ProbeNetMember
    {
        public static object Read(NetTarget target, MemberInfo member)
        {
            PropertyInfo prop = member as PropertyInfo;
            if (prop != null)
            {
                if (prop.GetGetMethod() == null)
                {
                    throw Bad("属性 " + prop.Name + " 不可读");
                }
                return prop.GetValue(target.Obj, null);
            }
            return ((FieldInfo)member).GetValue(target.Obj);
        }

        public static void Write(NetTarget target, MemberInfo member, object value)
        {
            PropertyInfo prop = member as PropertyInfo;
            FieldInfo field = member as FieldInfo;
            Type type = prop != null ? prop.PropertyType : field.FieldType;
            if (prop != null && prop.GetSetMethod() == null)
            {
                throw Bad("属性 " + prop.Name + " 不可写");
            }
            if (field != null && (field.IsInitOnly || field.IsLiteral))
            {
                throw Bad("字段 " + field.Name + " 只读");
            }
            object converted;
            if (!ProbeNetArgs.TryFit(value, type, out converted))
            {
                throw Bad("值的类型不符：需要 " + ProbeNetList.Display(type));
            }
            if (prop != null)
            {
                prop.SetValue(target.Obj, converted, null);
                return;
            }
            field.SetValue(target.Obj, converted);
        }

        static BridgeException Bad(string message)
        {
            return new BridgeException(400, "bad_request", message);
        }
    }
}
