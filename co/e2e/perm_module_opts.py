"""记录级数据权限的模块选项表与纯计算：与桥共用同一份数据文件 co/bridge/res/perm-module-options.json，
不保留第二份硬编码副本。供 perm_oracle 与 e2e 用例复用。
"""

from __future__ import annotations

import json
import re
from dataclasses import dataclass
from pathlib import Path

MOD_TAG = "M"
SCHEMA_NAME = "u8co.perm-module-options"
SCHEMA_VERSION = 1
SPEC_PATH = Path(__file__).resolve().parents[1] / "bridge" / "res" / "perm-module-options.json"

_MODULE_RE = re.compile(r"^[A-Z][A-Z0-9_]{0,15}\Z")
_OBJ_RE = re.compile(r"^[a-z][a-z0-9_]{0,31}\Z")
_IDENT_RE = re.compile(r"^[A-Za-z_][A-Za-z0-9_]{0,63}\Z")
_TOP_KEYS = frozenset({"schema", "version", "modules", "objects", "options"})
_OPT_KEYS = frozenset({"module", "obj", "option", "master", "inverted", "verified"})


@dataclass(frozen=True)
class OptionSpec:
    """一条（模块、业务对象）→ AccInformation 选项规格。"""

    module: str
    obj: str
    option: str | None
    master: str | None = None
    inverted: bool = False
    verified: bool = True


def _require_ident(value: object, label: str) -> str:
    if not isinstance(value, str) or not _IDENT_RE.fullmatch(value):
        raise ValueError(f"{label} 不是合法标识符：{value!r}")
    return value


def _opt_bool(row: dict, key: str, default: bool, label: str) -> bool:
    value = row.get(key, default)
    if type(value) is not bool:
        raise ValueError(f"{label}.{key} 必须是布尔值")
    return value


def _parse_modules(raw: object) -> frozenset[str]:
    if not isinstance(raw, list) or not raw:
        raise ValueError("modules 必须是非空数组")
    found: set[str] = set()
    for item in raw:
        if not isinstance(item, str) or not _MODULE_RE.fullmatch(item):
            raise ValueError(f"modules 项非法：{item!r}")
        if item in found:
            raise ValueError(f"modules 重复：{item}")
        found.add(item)
    return frozenset(found)


def _parse_objects(raw: object) -> frozenset[str]:
    if not isinstance(raw, list) or not raw:
        raise ValueError("objects 必须是非空数组")
    found: set[str] = set()
    for item in raw:
        if not isinstance(item, str) or not _OBJ_RE.fullmatch(item):
            raise ValueError(f"objects 项非法：{item!r}")
        if item in found:
            raise ValueError(f"objects 重复：{item}")
        found.add(item)
    return frozenset(found)


def _parse_one(raw: object, modules: frozenset[str], objects: frozenset[str], index: int) -> OptionSpec:
    label = f"options[{index}]"
    if not isinstance(raw, dict):
        raise ValueError(f"{label} 必须是对象")
    extra = set(raw) - _OPT_KEYS
    if extra:
        raise ValueError(f"{label} 含未知键：{sorted(extra)}")
    mod = raw.get("module")
    if not isinstance(mod, str) or mod not in modules:
        raise ValueError(f"{label} 未知模块：{mod!r}")
    obj = raw.get("obj")
    if not isinstance(obj, str) or obj not in objects:
        raise ValueError(f"{label} 未知对象：{obj!r}")
    verified = _opt_bool(raw, "verified", True, label)
    opt_raw = raw.get("option")
    opt = None if opt_raw is None else _require_ident(opt_raw, f"{label}.option")
    master_raw = raw.get("master")
    master = None if master_raw is None else _require_ident(master_raw, f"{label}.master")
    inverted = _opt_bool(raw, "inverted", False, label)
    if opt is None and verified:
        raise ValueError(f"{label} 已核对选项缺少 option")
    if opt is None and (master is not None or inverted):
        raise ValueError(f"{label} option 为空时不能设 master 或 inverted")
    return OptionSpec(mod, obj, opt, master, inverted, verified)


def _check_header(data: object) -> dict:
    if not isinstance(data, dict):
        raise ValueError("顶层必须是 JSON 对象")
    extra = set(data) - _TOP_KEYS
    if extra:
        raise ValueError(f"含未知键：{sorted(extra)}")
    if data.get("schema") != SCHEMA_NAME:
        raise ValueError(f"schema 不匹配：{data.get('schema')!r}")
    version = data.get("version")
    if type(version) is not int or version != SCHEMA_VERSION:
        raise ValueError(f"不支持的 version：{version!r}")
    return data


def parse_specs(data: object) -> tuple[frozenset[str], frozenset[str], tuple[OptionSpec, ...]]:
    """校验并解析模块选项表 JSON 对象。"""
    root = _check_header(data)
    modules = _parse_modules(root.get("modules"))
    objects = _parse_objects(root.get("objects"))
    raw_opts = root.get("options")
    if not isinstance(raw_opts, list) or not raw_opts:
        raise ValueError("options 必须是非空数组")
    specs: list[OptionSpec] = []
    seen: set[tuple[str, str]] = set()
    for idx, item in enumerate(raw_opts):
        spec = _parse_one(item, modules, objects, idx)
        pair = (spec.module, spec.obj)
        if pair in seen:
            raise ValueError(f"重复的 (module, obj)：{spec.module}.{spec.obj}")
        seen.add(pair)
        specs.append(spec)
    return modules, objects, tuple(specs)


def load_specs(path: Path = SPEC_PATH) -> tuple[frozenset[str], frozenset[str], tuple[OptionSpec, ...]]:
    """读取并校验模块选项表 JSON 文件（兼容 UTF-8 BOM，与 C# StreamReader 一致）。"""
    return parse_specs(json.loads(path.read_text(encoding="utf-8-sig")))


MODULES, OBJECTS, ALL_SPECS = load_specs(SPEC_PATH)
ACTIVE_SPECS: tuple[OptionSpec, ...] = tuple(spec for spec in ALL_SPECS if spec.verified)
SPEC_MAP: dict[tuple[str, str], OptionSpec] = {(spec.module, spec.obj): spec for spec in ALL_SPECS}
OPTION_MODULES: tuple[str, ...] = tuple(sorted({spec.module for spec in ACTIVE_SPECS}))
OPTION_NAMES: tuple[str, ...] = tuple(
    sorted({spec.option for spec in ACTIVE_SPECS if spec.option} | {spec.master for spec in ACTIVE_SPECS if spec.master})
)


def find_spec(module: str, obj: str) -> OptionSpec | None:
    return SPEC_MAP.get((module.strip().upper(), obj.strip().lower()))


def _flag(text: object) -> bool:
    return str(text or "").strip().lower() in ("1", "true")


def _explicit_false(text: object) -> bool:
    return str(text or "").strip().lower() in ("0", "false")


def default_module_options() -> dict[str, dict[str, bool]]:
    """全部已核对模块选项均为 False 的空映射。"""
    found: dict[str, dict[str, bool]] = {mod: {} for mod in OPTION_MODULES}
    for spec in ACTIVE_SPECS:
        found[spec.module][spec.obj] = False
    return found


def _eval_one(spec: OptionSpec, raw: dict[tuple[str, str], str]) -> bool:
    if not spec.option:
        return False
    if spec.master and not _flag(raw.get((spec.module, spec.master.lower()), "")):
        return False
    if spec.inverted:
        return _explicit_false(raw.get((spec.module, spec.option.lower()), ""))
    return _flag(raw.get((spec.module, spec.option.lower()), ""))


def eval_module_options(cells: list[list[str]]) -> dict[str, dict[str, bool]]:
    """M|<cSysID>|<cName>|<cValue> 行 → {module: {obj: bool}}（只含已核对选项）。"""
    raw: dict[tuple[str, str], str] = {}
    for row in cells:
        if len(row) >= 4 and row[0] == MOD_TAG:
            mod, name = row[1].strip().upper(), row[2].strip().lower()
            if mod and name:
                raw[(mod, name)] = row[3].strip()
    found = default_module_options()
    for spec in ACTIVE_SPECS:
        found[spec.module][spec.obj] = _eval_one(spec, raw)
    return found


def compare_module_options(want: dict[str, dict[str, bool]], payload: dict) -> list[str]:
    """比对响应里的 module_options 与账套库算出的是否逐项一致。"""
    got = payload.get("module_options")
    if not isinstance(got, dict):
        return ["module_options 缺失或不是对象"]
    diffs: list[str] = []
    for mod in sorted(set(want) | set(got)):
        mine, theirs = want.get(mod), got.get(mod)
        if not isinstance(mine, dict) or not isinstance(theirs, dict):
            diffs.append(f"{mod} 缺失或类型不对")
            continue
        for obj in sorted(set(mine) | set(theirs)):
            if mine.get(obj) != theirs.get(obj) or type(theirs.get(obj)) is not bool:
                diffs.append(f"{mod}.{obj} 应 {mine.get(obj)} 实 {theirs.get(obj)}")
    if not diffs:
        return []
    return ["module_options 不一致：" + "；".join(diffs[:4])]
