"""归属线的限制与均衡。纯函数，不读写文件。

- limits：用例只能归属到所列的线。账套选项决定用例只能在某些账套上得出结论时写。
- reserve：这些线只接别处跑不了的归属用例（everywhere 副本本来就集中在它上面）。
- known_na 登记过的（线, 用例）不再归过去。
- 均衡：原归属线仍可用的留在原线，其余按耗时从长到短放到预计总时长最短的线；然后不断把用例从较长的线挪到
  较短的线，直到没有能缩短较长那条的挪法。
"""

from __future__ import annotations

from collections.abc import Collection, Mapping

# 第 2 版分片文件里本模块解析的键。
KEYS = ("limits", "reserve")

Options = Mapping[str, Mapping[str, int]]


def _strings(value: object, where: str) -> tuple[str, ...]:
    if not isinstance(value, list) or not value or not all(isinstance(item, str) and item for item in value):
        raise ValueError(where + " 必须是非空的名字列表")
    if len(value) != len(set(value)):
        raise ValueError(where + " 里名字重复")
    return tuple(value)


def parse_limits(raw: object) -> dict[str, tuple[str, ...]]:
    """[{"lanes": [线…], "cases": [用例…]}] -> {用例: 可归属的线}。一条用例只能出现一次。"""
    if not isinstance(raw, list) or not all(isinstance(item, dict) for item in raw):
        raise ValueError('limits 必须是 [{"lanes": […], "cases": […]}] 列表')
    out: dict[str, tuple[str, ...]] = {}
    for item in raw:
        lanes = _strings(item.get("lanes"), "limits.lanes")
        for name in _strings(item.get("cases"), "limits.cases"):
            if name in out:
                raise ValueError("limits 里用例 " + name + " 出现两次")
            out[name] = lanes
    return out


def parse_reserve(raw: object) -> tuple[str, ...]:
    return () if raw == [] else _strings(raw, "reserve")


def limits_list(limits: Mapping[str, tuple[str, ...]], names: Collection[str]) -> list[dict[str, list[str]]]:
    """写回分片文件的形式：同一组线并成一项，用例按 names 的顺序，names 里没有的去掉。"""
    groups: dict[tuple[str, ...], list[str]] = {}
    for name in names:
        if name in limits:
            groups.setdefault(limits[name], []).append(name)
    return [{"lanes": list(lanes), "cases": cases} for lanes, cases in sorted(groups.items())]


def candidates(passed: list[str], limit: Collection[str] | None, noted: Collection[str], reserve: Collection[str]) -> list[str]:
    """实测 PASS 的线里能归属的：在限制内、没登记 known_na；还有别的线可选时不用保留线。"""
    found = [label for label in passed if (limit is None or label in limit) and label not in noted]
    free = [label for label in found if label not in reserve]
    return free or found


def parked(current: str | None, noted: list[str], limit: tuple[str, ...]) -> str | None:
    """没有可归属的 PASS 线时放哪：原归属线合适（登记了 known_na 或在限制内）就不动，否则 known_na 的线、
    限制里的第一条；两者都没有返回 None，由调用方按缺省规则定。有限制时只在限制内的线里挑。"""
    if limit:
        noted = [label for label in noted if label in limit]
    if current and (current in noted or current in limit):
        return current
    return next(iter([*noted, *limit]), None)


def _place(options: Options, totals: dict[str, int], current: Mapping[str, str], default: str) -> dict[str, str]:
    choice = {name: current[name] for name, lanes in options.items() if current.get(name) in lanes}
    for name, label in choice.items():
        totals[label] += options[name][label]
    waiting = sorted((name for name in options if name not in choice), key=lambda name: -max(options[name].values()))
    for name in waiting:
        lanes = list(options[name])

        def score(label: str, name: str = name, lanes: list[str] = lanes) -> tuple:
            mine = totals[label] + options[name][label]
            others = max((totals[item] for item in lanes if item != label), default=0)
            # 先比候选里最长的那条，再比本线；并列时不放 default，再按候选顺序。
            return (max(mine, others), mine, label == default, lanes.index(label))

        choice[name] = min(lanes, key=score)
        totals[choice[name]] += options[name][choice[name]]
    return choice


def _move_from(source: str, options: Options, totals: Mapping[str, int], choice: Mapping[str, str]) -> tuple[str, str] | None:
    """把 source 上的哪条用例挪到哪条线后，这两条线里较长的那条最短；没有比现在短的返回 None。"""
    best: tuple | None = None
    for name, label in choice.items():
        if label != source:
            continue
        own = options[name][source]
        for target, ms in options[name].items():
            peak = max(totals[source] - own, totals[target] + ms)
            if target != source and peak < totals[source] and (best is None or (peak, -own) < best[0]):
                best = ((peak, -own), name, target)
    return (best[1], best[2]) if best else None


def _next_move(options: Options, totals: Mapping[str, int], choice: Mapping[str, str]) -> tuple[str, str] | None:
    for source in sorted(totals, key=lambda label: -totals[label]):
        move = _move_from(source, options, totals, choice)
        if move:
            return move
    return None


def balance(options: Options, loads: Mapping[str, int], current: Mapping[str, str], default: str) -> dict[str, str]:
    """options：{用例: {可归属的线: 耗时}}；loads：各线已定下的时长；current：原归属线。返回 {用例: 线}。"""
    totals = dict(loads)
    choice = _place(options, totals, current, default)
    while move := _next_move(options, totals, choice):
        name, target = move
        totals[choice[name]] -= options[name][choice[name]]
        totals[target] += options[name][target]
        choice[name] = target
    return choice
