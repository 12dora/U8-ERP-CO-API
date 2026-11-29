"""comprobe 的 net.* 步骤（反射调用 U8 自己的 .NET 组件）的脚本校验。与 comprobe/ProbeNet*.cs 对应。"""

from __future__ import annotations

import re

NET_WRITE = frozenset({"net.new", "net.call", "net.set"})
# 与 ProbeNetHost.LoadDirs 相同：net.load 只能从 U8 安装目录的这几个子目录加载。
NET_DIRS = ("LZW", "LServer", "Framework", "U8Framework", "Interop")
# call 和 net.* 的单步超时（秒），与 ProbeWatch 相同。
TIMEOUT_MAX = 900

_IDENT = re.compile(r"^[A-Za-z_][A-Za-z0-9_]{0,63}\Z")
_REF = re.compile(r"^\$[A-Za-z_][A-Za-z0-9_]{0,63}\Z")
_ASM = re.compile(r"^[A-Za-z0-9_][A-Za-z0-9_.-]{0,199}\Z")
_TYPE = re.compile(r"^[A-Za-z_][A-Za-z0-9_.+`]{0,199}\Z")
_DATE = re.compile(r"^\d{4}-\d{2}-\d{2}\Z")
_SECRET = "$__secret"
# 登录连接串占位符：只能当 call / net.call 的参数，探针换成 $conn 所用的连接串，不进变量表、不回显。
CONNSTR = "$__connstr"
_COLUMN = re.compile(r"^[^\x00-\x1f]{1,128}\Z")
_MEMBER = ("target", "assembly", "type")

NET_KEYS = {
    # var：把建好的 UserData 存成不透明句柄（可当 call / net.call 的参数，输出不展开成员）。
    "net.context": {"op", "fields", "var", "timeout_s"},
    "net.load": {"op", "dir", "assembly", "var", "timeout_s"},
    "net.new": {"op", "assembly", "type", "args", "var", "timeout_s"},
    "net.call": {"op", *_MEMBER, "method", "args", "byref", "var", "tolerate", "max", "timeout_s"},
    "net.get": {"op", *_MEMBER, "prop", "var", "max", "timeout_s"},
    "net.set": {"op", *_MEMBER, "prop", "value", "timeout_s"},
    "net.methods": {"op", *_MEMBER, "name", "timeout_s"},
    # dict.*：Hashtable（缺省）或 Scripting.Dictionary，给要字典参数的组件方法用。都不写库。
    "dict.new": {"op", "var", "kind"},
    "dict.set": {"op", "dict", "key", "value"},
    "dict.get": {"op", "dict", "key", "var"},
    "dict.rows": {"op", "dict", "max"},
}
NET_NEED = {
    "net.load": ("dir", "assembly", "var"),
    "net.new": ("assembly", "type", "var"),
    "net.call": ("method",),
    "net.get": ("prop",),
    "net.set": ("prop", "value"),
    "dict.new": ("var",),
    "dict.set": ("dict", "key", "value"),
    "dict.get": ("dict", "key"),
    "dict.rows": ("dict",),
}


def _is_int(value: object) -> bool:
    return isinstance(value, int) and not isinstance(value, bool)


def check_timeout(step: dict) -> None:
    if "timeout_s" not in step:
        return
    value = step["timeout_s"]
    if not _is_int(value) or not 1 <= value <= TIMEOUT_MAX:
        raise ValueError("timeout_s 应为 1 到 %d" % TIMEOUT_MAX)


def check_sql_vars(step: dict) -> None:
    if step.get("var") is not None:
        _match(step["var"], _IDENT, "名字无效")
    if "vars" not in step:
        return
    binds = step["vars"]
    if not isinstance(binds, dict) or not binds:
        raise ValueError("vars 必须是非空对象")
    for name, column in binds.items():
        _match(name, _IDENT, "名字无效")
        _match(column, _COLUMN, "列名无效")


def _check_dict(step: dict) -> None:
    if step["op"] == "dict.new":
        _match(step["var"], _IDENT, "名字无效")
        if step.get("kind", "hashtable") not in ("hashtable", "scripting"):
            raise ValueError("kind 只能是 hashtable 或 scripting")
        return
    _ref(step["dict"])
    if step.get("var") is not None:
        _match(step["var"], _IDENT, "名字无效")
    if "key" in step:
        if step["key"] is None or isinstance(step["key"], dict) and "null" in step["key"]:
            raise ValueError("key 不能是 null")
        net_arg(step["key"])
    if "value" in step:
        net_arg(step["value"])
    if "max" in step and (not _is_int(step["max"]) or not 1 <= step["max"] <= 200):
        raise ValueError("max 无效")


def check_net(step: dict) -> None:
    op = step["op"]
    if op.startswith("dict."):
        _check_dict(step)
        return
    check_timeout(step)
    if op == "net.context":
        _fields(step.get("fields"))
        if step.get("var") is not None:
            _match(step["var"], _IDENT, "名字无效")
        return
    if op == "net.load":
        if step["dir"] not in NET_DIRS:
            raise ValueError("dir 只能是 " + "、".join(NET_DIRS))
        _match(step["assembly"], _ASM, "程序集名无效")
        if ".." in step["assembly"]:
            raise ValueError("程序集名无效")
        _match(step["var"], _IDENT, "名字无效")
        return
    _target(step, op)
    _names(step)
    _values(step)
    check_member(step)


def _target(step: dict, op: str) -> None:
    by_object = step.get("target") is not None
    by_type = step.get("assembly") is not None or step.get("type") is not None
    if op == "net.new" and by_object:
        raise ValueError("net.new 用 assembly + type")
    if by_object == by_type:
        raise ValueError("target 与 assembly + type 只能给一种")
    if by_object:
        _ref(step["target"])
        return
    if step.get("assembly") is None or step.get("type") is None:
        raise ValueError("静态成员要同时给 assembly 和 type")
    _ref(step["assembly"])
    _match(step["type"], _TYPE, "类型名无效")


def _names(step: dict) -> None:
    for key in ("method", "prop", "name", "var"):
        if step.get(key) is not None:
            _match(step[key], _IDENT, "名字无效")
    if "tolerate" in step and not isinstance(step["tolerate"], bool):
        raise ValueError("tolerate 应为布尔值")
    if "max" in step and (not _is_int(step["max"]) or not 1 <= step["max"] <= 200):
        raise ValueError("max 无效")


def _values(step: dict) -> None:
    args = step.get("args", [])
    if not isinstance(args, list):
        raise ValueError("参数必须是数组")
    for item in args:
        if item == CONNSTR and step["op"] == "net.call":
            continue
        net_arg(item)
    if "byref" in step:
        refs = step["byref"]
        if not isinstance(refs, list) or any(not _is_int(i) or not 0 <= i < len(args) for i in refs):
            raise ValueError("引用参数序号无效")
    if "value" in step:
        net_arg(step["value"])


def net_arg(value: object) -> None:
    """net.* 的实参：字面量、$var、short/int/bool/date，另加 strings、string[]、dict 和 {"null": 类型名}。"""
    if value is None or isinstance(value, (bool, int, float)):
        return
    if isinstance(value, str):
        if value.startswith("$"):
            _ref(value)
        return
    if not isinstance(value, dict) or len(value) != 1:
        raise ValueError("参数形式无效")
    key, inner = next(iter(value.items()))
    _typed(key, inner)


def _typed(key: str, inner: object) -> None:
    check = _TYPED.get(key)
    if check is None or not check(inner):
        raise ValueError("参数形式无效")


def _strings(inner: object) -> bool:
    return isinstance(inner, list) and all(isinstance(item, str) for item in inner)


def _dict(inner: object) -> bool:
    return isinstance(inner, dict) and all(_dict_value(value) for value in inner.values())


def _type_name(inner: object) -> bool:
    return isinstance(inner, str) and _TYPE.fullmatch(inner) is not None


def _date(inner: object) -> bool:
    return isinstance(inner, str) and _DATE.fullmatch(inner) is not None


_TYPED = {
    "short": _is_int,
    "int": _is_int,
    "bool": lambda inner: isinstance(inner, bool),
    "date": _date,
    "strings": _strings,
    "string[]": _strings,
    "dict": _dict,
    "null": _type_name,
}


def _dict_value(value: object) -> bool:
    return isinstance(value, (str, bool, int, float))


# 与 ProbeGuard.SecretWords / SecretWhole 相同（token 不算：门户模拟要把用户令牌当参数传）。
# 按词判断：某个词以这些开头才算（cBankReconNo 的 Recon 里有 conn，不算）。
_SECRET_WORDS = ("conn", "pwd", "passw", "secret", "credential")
_SECRET_WHOLE = ("ufdbname", "connstr", "connectionstring", "password", "passwd")


def _words(name: str) -> list[str]:
    # 与 ProbeGuard.Words 相同：非字母处、小写后接大写处、大写缩写后接新词处（DBConn → db、conn）断开。
    words: list[str] = []
    cur = ""
    for i, ch in enumerate(name):
        prev = name[i - 1] if i > 0 else ""
        nxt = name[i + 1] if i + 1 < len(name) else ""
        acronym = prev.isupper() and nxt.islower()
        cut = not ch.isalpha() or (ch.isupper() and i > 0 and (prev.islower() or acronym))
        if cut and cur:
            words.append(cur.lower())
            cur = ""
        if ch.isalpha():
            cur += ch
    if cur:
        words.append(cur.lower())
    return words


def _secretish(name: str) -> bool:
    lower = name.lower()
    if any(item in lower for item in _SECRET_WHOLE):
        return True
    return any(word.startswith(_SECRET_WORDS) for word in _words(name))


def check_member(step: dict) -> None:
    """与 ProbeGuard.Member / Method 相同：prop 名像连接串、口令就拒绝；method 只拦这类属性的 get_ / set_ 访问器。"""
    prop = step.get("prop")
    if isinstance(prop, str) and _secretish(prop):
        raise ValueError("不能读写连接串、口令类成员")
    method = step.get("method")
    if isinstance(method, str) and method.lower().startswith(("get_", "set_")) and _secretish(method[4:]):
        raise ValueError("不能调用连接串、口令类属性的访问器")


def _fields(value: object) -> None:
    # 只能另设字符串字段；连接串、口令类字段（名字含 conn / pwd / password）由探针自己填或一律不许设。
    if value is None:
        return
    if not isinstance(value, dict):
        raise ValueError("fields 必须是对象")
    for name, text in value.items():
        _match(name, _IDENT, "名字无效")
        if _secretish(name):
            raise ValueError("fields 不能设置连接串或口令字段")
        if not isinstance(text, str):
            raise ValueError("fields 的值必须是字符串")


def _ref(text: object) -> None:
    if text in (_SECRET, CONNSTR):
        raise ValueError("$__secret、$__connstr 只能当 call / net.call 的参数")
    _match(text, _REF, "需要变量引用")


def _match(text: object, pattern: re.Pattern[str], message: str) -> None:
    if not isinstance(text, str) or pattern.fullmatch(text) is None:
        raise ValueError(message)


