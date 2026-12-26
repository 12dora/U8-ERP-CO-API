"""secure_files：链接、暂存目录、整组回退、权限的规则；其他模块不得自己改属主、权限或换文件。"""

from __future__ import annotations

import ast
import os
import stat
from pathlib import Path

import pytest
from u8co_api import secure_files as sf
from u8co_api import secure_folder

pytestmark = pytest.mark.skipif(os.name != "posix", reason="链接、属主和权限位按 POSIX 断言")
PACKAGE = Path(sf.__file__).parent


def _mode(path: Path) -> int:
    return stat.S_IMODE(os.stat(path).st_mode)


def _put(path: Path, text: str, mode: int = 0o600) -> Path:
    path.write_text(text, encoding="utf-8")
    path.chmod(mode)
    return path


@pytest.fixture
def owned(monkeypatch) -> list:
    """记下每次改属主的对象（inode）；不真改。"""
    found: list = []
    monkeypatch.setattr(os, "fchown", lambda fd, uid, gid: found.append(os.fstat(fd).st_ino))
    return found


@pytest.fixture
def victim(tmp_path: Path) -> Path:
    (tmp_path / "etc").mkdir()
    (tmp_path / "etc").chmod(0o755)
    return _put(tmp_path / "etc" / "shadow", "hashes", 0o640)


def test_new_files_and_stricter_modes(tmp_path: Path) -> None:
    target = tmp_path / "a"
    sf.write(str(target), b"one", sf.Access(0o644))
    assert target.read_bytes() == b"one" and _mode(target) == 0o644
    target.chmod(0o600)
    sf.write(str(target), b"two", sf.Access(0o644))
    assert target.read_bytes() == b"two" and _mode(target) == 0o600
    # 放宽了的按上限收回，setuid 不沿用。
    target.chmod(0o4755)
    sf.write(str(target), b"three", sf.Access(0o600, keep=0o666))
    assert _mode(target) == 0o644
    sf.adjust(str(target), sf.Access(0o400))
    assert _mode(target) == 0o400
    assert [p.name for p in tmp_path.iterdir()] == ["a"]


def test_a_link_only_trusted_accounts_can_make_is_followed(tmp_path: Path) -> None:
    real = _put(tmp_path / "real", "old")
    link = tmp_path / "link"
    link.symlink_to(real)
    sf.write(str(link), b"new")
    assert link.is_symlink() and real.read_bytes() == b"new" and sf.read(str(link)) == b"new"


def test_a_link_others_can_make_is_refused(tmp_path: Path, victim: Path) -> None:
    open_dir = tmp_path / "shared"
    open_dir.mkdir()
    open_dir.chmod(0o777)
    (open_dir / "file").symlink_to(victim)
    (open_dir / "dir").symlink_to(victim.parent)
    for path in (open_dir / "file", open_dir / "dir" / "shadow", open_dir / "dir" / "new"):
        for act in (lambda p: sf.write(p, b"x"), sf.read, sf.resolve, lambda p: sf.adjust(p, sf.Access())):
            with pytest.raises(sf.UnsafePath):
                act(str(path))
    assert victim.read_text(encoding="utf-8") == "hashes" and _mode(victim) == 0o640
    assert sorted(p.name for p in victim.parent.iterdir()) == ["shadow"]


@pytest.mark.parametrize(
    ("parent", "link", "trusted"),
    [
        ((0o755, 0), 0, True),
        ((0o755, "me"), "me", True),
        ((0o1777, 0), "me", True),
        ((0o755, 10001), 0, False),
        ((0o755, 0), 10001, False),
        ((0o777, 0), 0, False),
    ],
)
def test_which_links_are_trusted(parent, link, trusted) -> None:
    def info(mode: int, uid) -> os.stat_result:
        uid = os.geteuid() if uid == "me" else uid
        return os.stat_result((mode, 0, 0, 1, uid, os.getegid(), 0, 0, 0, 0))

    mode, owner = parent
    assert secure_folder.trusted_link(info(stat.S_IFDIR | mode, owner), info(stat.S_IFLNK | 0o777, link)) is trusted


def test_nothing_below_the_deployment_root_is_followed(tmp_path: Path, victim: Path) -> None:
    root = tmp_path / "site"
    root.mkdir()
    (root / "data").symlink_to(victim.parent)
    (root / "key").symlink_to(victim)
    for act in (
        lambda: sf.make_directory(str(root / "data"), sf.Access(0o700), str(root)),
        lambda: sf.write(str(root / "data" / "new"), b"x", root=str(root)),
        lambda: sf.write(str(root / "key"), b"x", root=str(root)),
        lambda: sf.read(str(root / "key"), root=str(root)),
        lambda: sf.adjust(str(root / "key"), sf.Access(), str(root)),
        lambda: sf.write(str(tmp_path / "outside"), b"x", root=str(root)),
    ):
        with pytest.raises(sf.UnsafePath):
            act()
    assert _mode(victim.parent) == 0o755 and victim.read_text(encoding="utf-8") == "hashes"


def test_own_files_leaves_links_alone(tmp_path: Path, victim: Path, owned: list) -> None:
    keys = tmp_path / "keys"
    keys.mkdir()
    plain = _put(keys / "u8co-keys.json", "{}")
    (keys / "x").symlink_to(victim)
    os.link(victim, keys / "y")
    (keys / "sub").mkdir()
    skipped = sf.own_files(str(keys), (10001, 10001), str(tmp_path))
    assert sorted(Path(p).name for p in skipped) == ["sub", "x", "y"]
    assert owned == [plain.stat().st_ino]


@pytest.mark.parametrize("kind", ["link", "open-directory"])
def test_a_swapped_stage_directory_is_refused(tmp_path: Path, victim: Path, monkeypatch, kind: str) -> None:
    target = _put(tmp_path / "policy", "old")
    real = secure_folder.Folder.mkdir

    def swapped(folder, name: str, mode: int) -> None:
        real(folder, name, mode)
        os.rename(folder.path_of(name), folder.path_of(name + ".moved"))
        if kind == "link":
            os.symlink(victim.parent, folder.path_of(name))
        else:
            os.mkdir(folder.path_of(name))
            os.chmod(folder.path_of(name), 0o755)

    monkeypatch.setattr(secure_folder.Folder, "mkdir", swapped)
    with pytest.raises(OSError):
        sf.write(str(target), b"new")
    assert target.read_text(encoding="utf-8") == "old"
    assert sorted(p.name for p in victim.parent.iterdir()) == ["shadow"]


def test_a_stage_swapped_after_opening_changes_nothing_else(tmp_path: Path, victim: Path) -> None:
    target = tmp_path / "keys.json"

    def swap(_fd: int) -> None:
        stage = next(tmp_path.glob(".u8co-stage-*"))
        stage.rename(tmp_path / "moved")
        stage.mkdir()
        (stage / "new").symlink_to(victim)

    sf.write(str(target), b"content", check=swap)
    assert target.read_bytes() == b"content" and not target.is_symlink()
    assert victim.read_text(encoding="utf-8") == "hashes"


def test_a_group_is_put_back_with_its_metadata(tmp_path: Path) -> None:
    first, second = _put(tmp_path / "a", "A", 0o400), tmp_path / "b"
    inode = first.stat().st_ino
    with pytest.raises(RuntimeError):
        with sf.replacing([(str(first), b"new a", sf.Access(0o644)), (str(second), b"new b", sf.Access())]):
            assert second.read_bytes() == b"new b"
            raise RuntimeError
    assert first.read_bytes() == b"A" and first.stat().st_ino == inode and _mode(first) == 0o400
    assert [p.name for p in tmp_path.iterdir()] == ["a"]


def test_a_group_can_remove_files_and_bring_them_back(tmp_path: Path) -> None:
    kept, gone = tmp_path / "kept", tmp_path / "gone"
    _put(kept, "old", 0o640)
    _put(gone, "secret", 0o400)
    inode = os.stat(gone).st_ino
    items = [(str(gone), None, sf.Access()), (str(kept), b"new", sf.Access(0o640))]
    with pytest.raises(RuntimeError), sf.replacing(items):
        assert not gone.exists() and kept.read_bytes() == b"new"
        raise RuntimeError
    assert (os.stat(gone).st_ino, gone.read_bytes(), kept.read_bytes()) == (inode, b"secret", b"old")
    with sf.replacing(items) as left:
        pass
    assert not gone.exists() and kept.read_bytes() == b"new" and left == []
    assert not list(tmp_path.glob(".u8co-stage-*"))



def test_what_cannot_be_put_back_is_named_and_kept(tmp_path: Path, monkeypatch) -> None:
    first = _put(tmp_path / "a", "A")
    real = secure_folder.Folder.move

    def stuck(folder, name, into, new) -> None:
        if name == "old":
            raise PermissionError(13, "stuck")
        real(folder, name, into, new)

    monkeypatch.setattr(secure_folder.Folder, "move", stuck)
    with pytest.raises(sf.NotRestored) as caught:
        with sf.replacing([(str(first), b"new", sf.Access())]):
            raise RuntimeError
    kept = Path(str(caught.value).rsplit(": ", 1)[1])
    assert kept.read_text(encoding="utf-8") == "A"


def test_lock_files(tmp_path: Path, victim: Path) -> None:
    held = sf.acquire(str(tmp_path / "f"), 1)
    with pytest.raises(sf.Busy):
        sf.acquire(str(tmp_path / "f"), 0.1)
    sf.release(held)
    (tmp_path / "g.lock").symlink_to(victim)
    with pytest.raises(sf.UnsafePath):
        sf.acquire(str(tmp_path / "g"), 1)


# ---- 只有 secure_files 能改属主、权限和换文件 ----

_OS = {"chown", "fchown", "lchown", "chmod", "fchmod", "lchmod", "replace", "rename", "renames", "symlink", "link"}
_SHUTIL = {"copy", "copy2", "copyfile", "copymode", "copystat", "copytree", "move", "chown", "rmtree"}
# pathlib 的同名方法（replace 与 str.replace 同名，不查）。
_METHODS = {"chmod", "lchmod", "rename", "symlink_to", "hardlink_to"}
_OWNER = ("secure_files.py", "secure_folder.py")


def _forbidden(tree: ast.AST) -> list[int]:
    found = []
    for node in ast.walk(tree):
        if isinstance(node, ast.ImportFrom) and node.module in ("os", "shutil"):
            found += [node.lineno for alias in node.names if alias.name in _OS | _SHUTIL]
        if not isinstance(node, ast.Attribute):
            continue
        base = node.value.id if isinstance(node.value, ast.Name) else ""
        by_module = (base == "os" and node.attr in _OS) or (base == "shutil" and node.attr in _SHUTIL)
        if by_module or (base not in ("os", "shutil") and node.attr in _METHODS):
            found.append(node.lineno)
    return found


def test_only_the_owner_uses_the_folder_layer() -> None:
    users = [path.name for path in PACKAGE.glob("*.py") if "secure_folder" in path.read_text(encoding="utf-8")]
    assert users == ["secure_files.py"]


def test_only_the_owner_changes_files() -> None:
    offenders = {
        path.name: lines
        for path in sorted(PACKAGE.glob("*.py"))
        if path.name not in _OWNER and (lines := _forbidden(ast.parse(path.read_text(encoding="utf-8"))))
    }
    assert offenders == {}
    assert _forbidden(ast.parse("import os\nos.replace(a, b)\nshutil.copy2(a, b)\np.chmod(1)\n")) == [2, 3, 4]


def test_only_private_files_get_a_closed_stage(tmp_path: Path, monkeypatch) -> None:
    """Windows 上 0700 的目录不继承 ACL，文件换上后服务读不到。"""
    modes = []
    real = secure_folder.Folder.mkdir
    monkeypatch.setattr(sf, "POSIX", False)
    monkeypatch.setattr(secure_folder.Folder, "mkdir", lambda f, n, m: modes.append(m) or real(f, n, m))
    for private in (False, True):
        sf.write(str(tmp_path / "f"), b"x", sf.Access(private=private))
    assert modes == [0o777, 0o700]


@pytest.fixture
def foreign_directory(tmp_path: Path, monkeypatch) -> Path:
    """tmp_path 归另一个用户，当前用户改不了属主。"""
    real = secure_folder.Folder.info

    def info(folder) -> os.stat_result:
        found = real(folder)
        if folder.path != str(tmp_path):
            return found
        return os.stat_result((*found[:4], found.st_uid + 1, *found[5:]))

    def refused(fd: int, uid: int, gid: int) -> None:
        raise PermissionError(1, "Operation not permitted")

    monkeypatch.setattr(secure_folder.Folder, "info", info)
    monkeypatch.setattr(os, "fchown", refused)
    return tmp_path


def test_new_files_in_a_foreign_directory_stay_with_the_user(foreign_directory: Path) -> None:
    target = foreign_directory / "site.u8co-backup"
    sf.write(str(target), b"x")
    sf.write(str(target), b"y")
    assert target.read_bytes() == b"y" and target.stat().st_uid == os.geteuid()
    sf.make_directory(str(foreign_directory / "site"), sf.Access(0o700))
    sf.release(sf.acquire(str(foreign_directory / "new"), 1))
    # 指定了属主的仍要成功改成它。
    with pytest.raises(PermissionError, match="root"):
        sf.write(str(foreign_directory / "key"), b"x", sf.Access(owner=(10001, 10001)))
    assert not (foreign_directory / "key").exists()


def test_a_file_of_another_user_is_not_replaced(tmp_path: Path, foreign_directory: Path, monkeypatch) -> None:
    target = _put(tmp_path / "keys.json", "old")
    real = secure_folder.Folder.stat

    def other(folder, name: str) -> os.stat_result | None:
        found = real(folder, name)
        return found if name != "keys.json" else os.stat_result((*found[:4], found.st_uid + 1, *found[5:]))

    monkeypatch.setattr(secure_folder.Folder, "stat", other)
    with pytest.raises(PermissionError, match="另一个用户"):
        sf.write(str(target), b"new")
    assert target.read_text(encoding="utf-8") == "old"
