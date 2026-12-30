"""u8co-api tls import-pfx：把 PFX（PKCS#12）拆成 HTTPS 用的两个 PEM 文件。口令不进命令行。"""

from __future__ import annotations

import argparse
import os
import sys
from collections.abc import Sequence

from cryptography.hazmat.primitives import serialization
from cryptography.hazmat.primitives.serialization import pkcs12

from u8co_api import secure_files
from u8co_api.private_file import read_password_file
from u8co_api.tls import refuse_expired, utc_text

_PFX_LIMIT = 1 << 20


def main(argv: Sequence[str]) -> int:
    args = _parse(argv)
    try:
        expires = _import(args)
    except SystemExit as exc:
        print(exc, file=sys.stderr)
        return 1
    except OSError as exc:
        print(f"写入失败: {exc}", file=sys.stderr)
        return 1
    print(f"已写入证书 {args.cert} 和私钥 {args.key}，证书到期时间 {expires}")
    return 0


def _parse(argv: Sequence[str]) -> argparse.Namespace:
    parser = argparse.ArgumentParser(prog="u8co-api tls", description="HTTPS 证书")
    sub = parser.add_subparsers(dest="command", required=True)
    cmd = sub.add_parser("import-pfx", help="将 PFX 转换为 PEM 证书和私钥（覆盖已有文件）")
    cmd.add_argument("pfx", help="PFX / P12 文件")
    cmd.add_argument("--cert", default=os.environ.get("U8CO_TLS_CERT_FILE", "").strip(), help="证书输出路径")
    cmd.add_argument("--key", default=os.environ.get("U8CO_TLS_KEY_FILE", "").strip(), help="私钥输出路径")
    cmd.add_argument("--password-file", default="", help="PFX 口令文件，- 为标准输入；PFX 没有口令时不写")
    cmd.add_argument("--read-account", action="append", default=[], help="仅 Windows：给该账户读权限，可重复")
    args = parser.parse_args(argv)
    if not args.cert or not args.key:
        parser.error("要给 --cert 和 --key，或设置 U8CO_TLS_CERT_FILE、U8CO_TLS_KEY_FILE")
    if args.read_account and sys.platform != "win32":
        parser.error("--read-account 只用于 Windows")
    if _same_file(args.cert, args.key) or _same_file(args.pfx, args.cert) or _same_file(args.pfx, args.key):
        parser.error("PFX、--cert、--key 必须是三个不同的文件")
    return args


def _same_file(first: str, second: str) -> bool:
    if os.path.exists(first) and os.path.exists(second):
        return os.path.samefile(first, second)
    return os.path.normcase(os.path.realpath(first)) == os.path.normcase(os.path.realpath(second))


def extract_pfx(pfx_path: str, password: str) -> tuple[bytes, bytes, str]:
    """从 PFX 提取 PEM 证书链与未加密 PKCS8 PEM 私钥，返回 (cert_pem, key_pem, 到期时间文本)。"""
    key, leaf, chain = _load(pfx_path, password)
    refuse_expired(leaf, "PFX")
    pem = serialization.Encoding.PEM
    key_pem = key.private_bytes(pem, serialization.PrivateFormat.PKCS8, serialization.NoEncryption())
    cert_pem = b"".join(item.public_bytes(pem) for item in (leaf, *chain))
    return cert_pem, key_pem, utc_text(leaf.not_valid_after_utc)


def _import(args: argparse.Namespace) -> str:
    cert_pem, key_pem, expires = extract_pfx(args.pfx, _password(args.password_file))
    # 证书和私钥一起换：只换成一个时服务会因为不匹配起不来。
    access = secure_files.Access(read_accounts=tuple(args.read_account))
    with secure_files.replacing(((args.key, key_pem, access), (args.cert, cert_pem, access))) as left:
        pass
    for path in left:
        print(f"旧文件没能删除，请手工删除: {path}", file=sys.stderr)
    return expires


def _load(path: str, password: str):
    try:
        with open(path, "rb") as handle:
            data = handle.read(_PFX_LIMIT)
    except OSError:
        raise SystemExit(f"无法读取 PFX 文件: {path}") from None
    try:
        key, leaf, chain = pkcs12.load_key_and_certificates(data, password.encode("utf-8") or None)
    except ValueError:
        raise SystemExit("无法打开 PFX 文件：口令错误，或非 PKCS#12 文件") from None
    if key is None or leaf is None:
        raise SystemExit("PFX 里没有私钥和对应的证书")
    return key, leaf, chain


def _password(source: str) -> str:
    if source == "-":
        return sys.stdin.readline().lstrip("\ufeff").rstrip("\r\n")
    if not source:
        return ""
    value, problem = read_password_file(source)
    if problem:
        raise SystemExit(f"--password-file {problem}")
    return value
