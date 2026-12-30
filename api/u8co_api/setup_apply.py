"""把 setup 的结果写进目录。内容没变的文件不动；compose.yml 只在没有时生成。"""

from __future__ import annotations

import json
import os
import sys
from contextlib import contextmanager

from u8co_api import keys_cli, managed_dir, secure_files, setup_tls
from u8co_api.setup_dir import COMPOSE, Layout, SetupError, Writer, decode_env, merge_env, read_bytes, read_env
from u8co_api.setup_plan import Plan
from u8co_api.setup_templates import (
    COMPOSE_YML,
    PUSH_SECRET,
    REDIS_PROFILE,
    events_config,
    new_push_secret,
    use_push,
)

_ENV_HEADER = "# 由 u8co-api setup 生成；全部变量见 docs/configuration.md。没有口令和密钥。\n"


def apply(plan: Plan, found: Layout) -> tuple[list[str], str]:
    """返回（改动的文件, 新建的调用方密钥或空串）。"""
    if plan.key_file:
        _check_key_file(found, plan.key_file, creating=plan.key is not None)
    writer = Writer(found)
    _directories(writer, plan.fresh)
    if plan.key and plan.key_file:
        with _open_key_file(found, plan.key_file) as save_key:
            return _write_all(writer, plan, save_key)
    return _write_all(writer, plan, None)


def _write_all(writer: Writer, plan: Plan, save_key) -> tuple[list[str], str]:
    found = writer.layout
    _file(writer, found.secret, (plan.secret + "\n").encode("ascii"))
    if plan.fresh:
        _starting_files(writer)
    _tls(writer, plan)
    if found.runtime == COMPOSE and not os.path.exists(found.compose):
        _file(writer, found.compose, COMPOSE_YML.encode("utf-8"))
    if plan.events:
        _events(writer, plan)
    if not plan.key and not os.path.exists(found.keys):
        _file(writer, found.keys, managed_dir.EMPTY_KEYS)
    token = _key(writer, plan) if plan.key else ""
    if token and save_key is not None:
        save_key(token)
    writer.own_tree(found.path("keys"), found.service)
    # .env 最后写：有它才算已部署，中断后再运行时仍按新部署补齐其余文件和第一把密钥。
    env = _env_values(plan, found, read_env(found))
    text = decode_env(read_bytes(found, found.env)) or _ENV_HEADER
    _file(writer, found.env, merge_env(text, env).encode("utf-8"))
    return writer.changed, token


def _tls(writer: Writer, plan: Plan) -> None:
    if not plan.tls or plan.tls.clear:
        return
    found = writer.layout
    pairs = (
        (managed_dir.TLS_CERT, found.path(*managed_dir.TLS_CERT.split("/")), plan.tls.cert_pem),
        (managed_dir.TLS_KEY, found.path(*managed_dir.TLS_KEY.split("/")), plan.tls.key_pem),
    )
    try:
        changed = [rel for rel, path, data in pairs if secure_files.read(path, root=found.root) != data]
        items = [(path, data, managed_dir.access(found, rel, {})) for rel, path, data in pairs]
        if not changed:
            for path, _data, access in items:
                secure_files.adjust(path, access, found.root)
            return
        with secure_files.replacing(items, found.root) as left:
            pass
    except OSError as exc:
        raise SetupError(f"HTTPS 证书与私钥写入失败（{exc.strerror or exc}）") from None
    writer.changed.extend(changed)
    for path in left:
        print(f"警告：旧文件未能删除，请手工删除：{path}", file=sys.stderr)


def _starting_files(writer: Writer) -> None:
    """新部署里 policy、oidc 命令修改的文件。容器里的信任文件用缺省路径，oidc add 时创建。"""
    found = writer.layout
    starting = {"write-policy.json": managed_dir.OPEN_POLICY}
    if found.runtime != COMPOSE:
        starting["u8co-trust.json"] = managed_dir.EMPTY_TRUST
    for name, data in starting.items():
        if not os.path.exists(found.path("config", name)):
            _file(writer, found.path("config", name), data)


def _file(writer: Writer, path: str, data: bytes) -> None:
    """标准位置上的文件，属主和权限按 managed_dir.access。"""
    found = writer.layout
    rel = os.path.relpath(path, found.root).replace(os.sep, "/")
    writer.file(path, data, managed_dir.access(found, rel, {}))


def _directories(writer: Writer, new: bool = False) -> None:
    for path, mode, owner in managed_dir.directories(writer.layout, new):
        writer.directory(path, mode, owner)


def _env_values(plan: Plan, found: Layout, current: dict[str, str]) -> dict[str, str | None]:
    values: dict[str, str | None] = {
        "U8CO_BRIDGE_URL": plan.bridge_url,
        "U8CO_ACCOUNTS": ",".join(plan.accounts),
        "U8CO_READONLY_ACCOUNTS": ",".join(plan.read_only),
    }
    values.update(setup_tls.tls_env_values(found, plan.tls))
    # 调用统计、按日审计和写入策略文件在新部署里缺省配好；已有部署不改。
    if plan.fresh:
        config = "/config" if found.runtime == COMPOSE else found.path("config")
        values[managed_dir.POLICY] = f"{config}/write-policy.json"
        data = "/data" if found.runtime == COMPOSE else found.path("data")
        values["U8CO_STATS_DB"] = f"{data}/stats.db"
        values["U8CO_AUDIT_DIR"] = f"{data}/audit"
    if found.runtime != COMPOSE:
        if plan.fresh:
            values[managed_dir.TRUST] = found.path("config", "u8co-trust.json")
        values.update({"U8CO_BRIDGE_SECRET_FILE": found.secret, "U8CO_KEYS_FILE": found.keys})
        return {**values, "U8CO_API_HOST": plan.host, "U8CO_API_PORT": str(plan.port)}
    host = f"[{plan.host}]" if ":" in plan.host else plan.host
    values["U8CO_IMAGE_PREFIX"] = plan.image_prefix
    values["U8CO_VERSION"] = plan.image_version
    values["U8CO_PUBLISH"] = f"{host}:{plan.port}"
    if plan.events_enabled:
        values["COMPOSE_PROFILES"] = _profiles(current.get("COMPOSE_PROFILES", ""), plan.push)
    return values


def _profiles(current: str, push: bool) -> str:
    """加上事件服务要的 profile；使用者另加的保留。推送时不启动 Redis。"""
    kept = [item for item in current.split(",") if item and not (push and item == REDIS_PROFILE)]
    wanted = ("events",) if push else ("events", REDIS_PROFILE)
    return ",".join(dict.fromkeys([*kept, *wanted]))


def _events(writer: Writer, plan: Plan) -> None:
    found = writer.layout
    writer.directory(found.path("events"), 0o755, found.user)
    files = {}
    for acc, (operator, password) in plan.operators.items():
        name = found.operator_name(acc)
        document = {"acc": acc, "operator": operator, "password": password}
        _file(writer, found.path("events", name), _json(document))
        files[acc] = found.events_view(name)
    try:
        current = json.loads(read_bytes(found, found.events_config) or b"{}")
        secret = managed_dir.BRIDGE_SECRET_MOUNT if found.runtime == COMPOSE else found.secret
        config = events_config(current, plan.bridge_url, secret, files)
        if plan.push_url:
            use_push(config, plan.push_url, found.events_view(PUSH_SECRET))
    except (ValueError, AttributeError, TypeError):
        raise SetupError(f"现有 {found.events_config} 配置无效，请修正后再运行") from None
    if found.runtime != COMPOSE:
        config.setdefault("state_path", found.path("data", "events-state.sqlite3"))
    if plan.push:
        _push_secret(writer, plan, config)
    else:
        redis_host = "redis" if found.runtime == COMPOSE else "127.0.0.1"
        config.setdefault("redis", {}).setdefault("url", f"redis://{redis_host}:6379/0")
    if config != current:
        _file(writer, found.events_config, _json(config))


def _push_secret(writer: Writer, plan: Plan, config: dict) -> None:
    """标准位置的验签密钥：给了推送地址而还没有时生成；已有的内容不改，只按约定调整属主和权限。"""
    found = writer.layout
    push = managed_dir.push_settings(_json(config)) or {}
    if push.get("secret_file") != found.events_view(PUSH_SECRET):
        return
    path = found.path("events", PUSH_SECRET)
    data = read_bytes(found, path)
    if data is None and plan.push_url:
        data = new_push_secret()
    if data is not None:
        _file(writer, path, data)


def _json(document: dict) -> bytes:
    return (json.dumps(document, ensure_ascii=False, indent=2) + "\n").encode("utf-8")


def _key(writer: Writer, plan: Plan) -> str:
    name, levels = plan.key
    path = writer.layout.keys
    flags = [f"--{level}" for level in levels]
    args = keys_cli.build_parser().parse_args(["create", "--name", name, "--accounts", "all", *flags])
    token = keys_cli.run(args, path)["token"]
    writer.changed.append(os.path.relpath(path, writer.layout.root))
    return token


def _is_managed_target(found: Layout, target: str) -> bool:
    for base, candidate in ((found.root, target), (os.path.realpath(found.root), os.path.realpath(target))):
        prefix = base.rstrip(os.sep) + os.sep
        if candidate != base and not candidate.startswith(prefix):
            continue
        rel = os.path.relpath(candidate, base).replace(os.sep, "/")
        if rel == "." or managed_dir.is_managed(rel) or rel.split("/")[0] in ("data", "backup"):
            return True
    return False


def _check_key_file(found: Layout, path: str, creating: bool) -> None:
    target = os.path.abspath(path)
    if _is_managed_target(found, target):
        raise SetupError(f"调用方密钥文件不能指向部署目录的托管路径：{path}")
    if not creating:
        return
    if os.path.lexists(target):
        raise SetupError(f"调用方密钥文件已存在，未覆盖：{path}。请更换路径或删除该文件后重试")
    parent = os.path.dirname(target)
    if parent != found.root and not os.path.isdir(parent):
        raise SetupError(f"调用方密钥文件的目标目录不存在：{parent}")


@contextmanager
def _open_key_file(found: Layout, path: str):
    target = os.path.abspath(path)
    inside = target.startswith(found.root.rstrip(os.sep) + os.sep)
    access = secure_files.Access(0o600, found.user)
    cm = secure_files.create_exclusive(target, access, root=found.root if inside else "")
    try:
        commit = cm.__enter__()
    except FileExistsError:
        raise SetupError(f"调用方密钥文件已存在，未覆盖：{path}。请更换路径或删除该文件后重试") from None
    except OSError as exc:
        raise SetupError(f"无法写入调用方密钥文件 {path}（{exc.strerror or exc}）") from None

    def save(token: str) -> None:
        try:
            commit((token + "\n").encode("ascii"))
        except OSError as exc:
            raise SetupError(f"无法写入调用方密钥文件 {path}（{exc.strerror or exc}）") from None

    try:
        yield save
    except BaseException:
        cm.__exit__(*sys.exc_info())
        raise
    cm.__exit__(None, None, None)
