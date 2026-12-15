using System;
using System.Collections.Generic;

namespace U8Co
{
    // 一条（模块、业务对象）→ AccInformation 选项的映射：来自内嵌数据文件 res/perm-module-options.json。
    // Master 非空时（如 QM 的 bAuthControl）要求主开关与本对象选项同时打开；
    // Inverted 为真时（SA 的 bMaker）cValue='True' 表示不控制，显式 'False'/'0' 才控制；
    // Verified 为假时（未在 U8 客户端核对）不参与门控，沿用账套开关口径。
    internal sealed class PermOptionSpec
    {
        public readonly string Module;
        public readonly string Obj;
        public readonly string Option;
        public readonly string Master;
        public readonly bool Inverted;
        public readonly bool Verified;

        public PermOptionSpec(string module, string obj, string option, string master, bool inverted, bool verified)
        {
            Module = module;
            Obj = obj;
            Option = option;
            Master = master;
            Inverted = inverted;
            Verified = verified;
        }
    }

    // 记录级数据权限的模块选项与当前账套快照：对象在某模块下是否受控，除账套总开关外另须该模块的对应选项打开；
    // 模块下没有该对象的选项时一律不受控（如库存 ST、存货核算 IA 不控制业务员，采购 PU 不控仓库，成本 CA 无记录级选项）；
    // 标为 verified=false 的选项暂不参与门控（保持账套开关口径），经测试账套核对后只需改数据文件。
    internal sealed class PermModuleOptions
    {
        public const string ST = "ST";
        public const string SA = "SA";
        public const string PU = "PU";
        public const string AR = "AR";
        public const string AP = "AP";
        public const string IA = "IA";
        public const string QM = "QM";
        public const string MO = "MO";
        public const string BO = "BO";
        public const string FA = "FA";
        public const string GL = "GL";
        public const string CA = "CA";

        static readonly string[] BuiltinModules = new string[]
        {
            ST, SA, PU, AR, AP, IA, QM, MO, BO, FA, GL, CA
        };

        const int MaxOptionRows = 1000;

        readonly PermModuleOptionsTable _table;
        readonly Dictionary<string, bool> _values = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        public PermModuleOptions()
        {
        }

        internal PermModuleOptions(PermModuleOptionsTable table)
        {
            _table = table;
        }

        internal PermModuleOptionsTable Table
        {
            get { return _table ?? PermModuleOptionsTable.Current; }
        }

        internal static PermOptionSpec[] Specs
        {
            get { return PermModuleOptionsTable.Current.AllSpecs; }
        }

        internal static PermOptionSpec[] ActiveSpecs
        {
            get { return PermModuleOptionsTable.Current.ActiveSpecs; }
        }

        internal static string LoadSql
        {
            get { return PermModuleOptionsTable.Current.LoadSql; }
        }

        // 启动与 --check-config 调用：加载并校验内嵌选项表，并确认内置模块常量、对象清单与登记表都在表内，任一项非法拒绝启动。
        public static void Init()
        {
            PermModuleOptionsTable table = PermModuleOptionsTable.EnsureLoaded();
            ValidateTableCoverage(table);
            ValidateRegistry(table);
        }

        internal static void ValidateTableCoverage(PermModuleOptionsTable table)
        {
            for (int i = 0; i < BuiltinModules.Length; i++)
            {
                if (!table.IsKnownModule(BuiltinModules[i]))
                {
                    throw new InvalidOperationException("模块权限选项表缺少内置模块：" + BuiltinModules[i]);
                }
            }
            foreach (string obj in PermModuleOptionsTable.AllowedObjects())
            {
                if (!table.Objects.Contains(obj))
                {
                    throw new InvalidOperationException("模块权限选项表 objects 缺少对象：" + obj);
                }
            }
        }

        internal static void ValidateRegistry(PermModuleOptionsTable table)
        {
            foreach (string key in PermRegistry.Keys())
            {
                PermRule rule = PermRegistry.ForKey(key);
                bool archive = key.StartsWith("archive:", StringComparison.Ordinal)
                    || key.StartsWith("write:archive:", StringComparison.Ordinal);
                if (archive)
                {
                    if (rule.Module != null)
                    {
                        throw new InvalidOperationException("档案规则不应绑定模块：" + key);
                    }
                    continue;
                }
                if (rule.Module != null && !table.IsKnownModule(rule.Module))
                {
                    throw new InvalidOperationException("权限规则使用了未知模块：" + key + " -> " + rule.Module);
                }
                if (rule.Objs.Length > 0 && !table.IsKnownModule(rule.Module))
                {
                    throw new InvalidOperationException("带记录级对象的权限规则缺少模块：" + key);
                }
            }
        }

        public static bool IsKnownModule(string module)
        {
            return PermModuleOptionsTable.Current.IsKnownModule(module);
        }

        public static PermOptionSpec Find(string module, string obj)
        {
            return PermModuleOptionsTable.Current.Find(module, obj);
        }

        // 一次查询读出全部已核对并参与门控的模块选项。
        public static PermModuleOptions Load(object conn)
        {
            PermModuleOptionsTable table = PermModuleOptionsTable.Current;
            if (table.ActiveSpecs.Length == 0)
            {
                return new PermModuleOptions();
            }
            return FromRows(Rows.Query(conn, table.LoadSql, null, MaxOptionRows));
        }

        // 纯计算：从 AccInformation 行（列 m=cSysID、n=cName、v=cValue）算出每个已核对（模块、对象）的有效开关。
        internal static PermModuleOptions FromRows(List<Dictionary<string, object>> rows)
        {
            return FromRows(rows, PermModuleOptionsTable.Current);
        }

        internal static PermModuleOptions FromRows(List<Dictionary<string, object>> rows, PermModuleOptionsTable table)
        {
            Dictionary<string, string> raw = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (rows != null)
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    RecordRaw(raw, rows[i]);
                }
            }
            PermOptionSpec[] active = table.ActiveSpecs;
            PermModuleOptions opts = new PermModuleOptions(table);
            for (int i = 0; i < active.Length; i++)
            {
                PermOptionSpec spec = active[i];
                opts.Set(spec.Module, spec.Obj, Evaluate(spec, raw));
            }
            return opts;
        }

        static void RecordRaw(Dictionary<string, string> raw, Dictionary<string, object> row)
        {
            string mod = Values.Text(Col(row, "m")).Trim().ToUpperInvariant();
            string name = Values.Text(Col(row, "n")).Trim();
            if (mod.Length == 0 || name.Length == 0)
            {
                return;
            }
            raw[PermModuleOptionsTable.Key(mod, name)] = Values.Text(Col(row, "v")).Trim();
        }

        static bool Evaluate(PermOptionSpec spec, Dictionary<string, string> raw)
        {
            if (spec.Option == null)
            {
                return false;
            }
            if (spec.Master != null && !RawTrue(raw, spec.Module, spec.Master))
            {
                return false;
            }
            if (spec.Inverted)
            {
                return RawExplicitFalse(raw, spec.Module, spec.Option);
            }
            return RawTrue(raw, spec.Module, spec.Option);
        }

        static bool RawTrue(Dictionary<string, string> raw, string module, string name)
        {
            string value;
            return raw.TryGetValue(PermModuleOptionsTable.Key(module, name), out value) && Values.Flag(value);
        }

        // 取反选项（如 SA bMaker）：缺省 True = 不控制，只有显式 False / 0 才视为启用控制。
        static bool RawExplicitFalse(Dictionary<string, string> raw, string module, string name)
        {
            string value;
            if (!raw.TryGetValue(PermModuleOptionsTable.Key(module, name), out value) || value.Length == 0)
            {
                return false;
            }
            return value == "0" || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
        }

        // 该模块下该对象的已核对选项是否启用；无此选项或未核对时返回 false。
        public bool IsOn(string module, string obj)
        {
            PermOptionSpec spec = Table.Find(module, obj);
            if (spec == null || !spec.Verified)
            {
                return false;
            }
            bool on;
            return _values.TryGetValue(PermModuleOptionsTable.Key(module, obj), out on) && on;
        }

        public void Set(string module, string obj, bool on)
        {
            PermOptionSpec spec = Table.Find(module, obj);
            if (spec != null && spec.Verified)
            {
                _values[PermModuleOptionsTable.Key(module, obj)] = on;
            }
        }

        // 固定顺序的 0/1 串，用于 PermCache 键：任一已核对选项变化都会改键并使旧缓存失效。
        public string Signature()
        {
            PermOptionSpec[] active = Table.ActiveSpecs;
            char[] bits = new char[active.Length];
            for (int i = 0; i < active.Length; i++)
            {
                bits[i] = IsOn(active[i].Module, active[i].Obj) ? '1' : '0';
            }
            return new string(bits);
        }

        // 供 perm/snapshot、perm/evaluate 和指纹输出：{module: {obj: bool}}，只含已核对选项，模块与对象均按序数排序。
        public Dictionary<string, object> ToJson()
        {
            PermModuleOptionsTable table = Table;
            Dictionary<string, object> root = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int i = 0; i < table.ActiveModules.Length; i++)
            {
                root[table.ActiveModules[i]] = ModuleEntry(table.ActiveSpecs, table.ActiveModules[i]);
            }
            return root;
        }

        Dictionary<string, object> ModuleEntry(PermOptionSpec[] active, string module)
        {
            List<string> objs = new List<string>();
            for (int i = 0; i < active.Length; i++)
            {
                if (active[i].Module == module)
                {
                    objs.Add(active[i].Obj);
                }
            }
            objs.Sort(StringComparer.Ordinal);
            Dictionary<string, object> entry = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int i = 0; i < objs.Count; i++)
            {
                entry[objs[i]] = IsOn(module, objs[i]);
            }
            return entry;
        }

        static object Col(Dictionary<string, object> row, string name)
        {
            foreach (KeyValuePair<string, object> pair in row)
            {
                if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    return pair.Value;
                }
            }
            return null;
        }
    }
}
