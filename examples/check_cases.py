"""Check synthetic fixture expectations. No Windows calls, no volume scan."""
from collections import defaultdict
from pathlib import Path
import json
import sys


def compute(a, b):
    def answer(status, d=None, g=None, l=None, events=None):
        n = None if g is None else g - l
        u = None if d is None or n is None else d - n
        return dict(status=status, D=d, G=g, L=l, N=n, U=u, events=events or {})

    if (a["volume"] != b["volume"] or a["metric"] != b["metric"]
            or any(s["state"] not in ("ready", "partial") for s in (a, b))):
        return answer("blocked")
    d = None
    if a["capacity"] == b["capacity"] and None not in (a["capacity"], a["free"], b["free"]):
        d = a["free"] - b["free"]

    def by_id(scan):
        objects = defaultdict(list)
        for entry in scan["files"]:
            objects[entry[0]].append(entry)
        return objects

    def covered(paths, other):
        return all(not (p == gap or p.startswith(gap + "\\"))
                   for p in paths for gap in other["gaps"])

    left, right = by_id(a), by_id(b)
    g = l = valid = 0
    events = {}
    for key in sorted(left.keys() | right.keys()):
        rows_a, rows_b = left[key], right[key]
        pa, pb = ({r[1] for r in rows} for rows in (rows_a, rows_b))
        va, vb = ({r[2] for r in rows} for rows in (rows_a, rows_b))
        if (len({r[3] for r in rows_a + rows_b}) != 1
                or None in va | vb or len(va) > 1 or len(vb) > 1
                or (not rows_a and not covered(pb, a))
                or (not rows_b and not covered(pa, b))):
            events[key] = "unknown"
            continue
        valid += 1
        delta = next(iter(vb), 0) - next(iter(va), 0)
        g += max(0, delta)
        l += max(0, -delta)
        if not rows_a or not rows_b:
            events[key] = "appear" if rows_b else "disappear"
            continue
        parts = []
        if pa != pb:
            parts.append("move" if len(pa) == len(pb) == 1 else "links")
        if delta:
            parts.append("grow" if delta > 0 else "shrink")
        if parts:
            events[key] = "+".join(parts)
    if not valid and (events or a["gaps"] or b["gaps"]):
        return answer("noComparable", d, events=events)
    return answer("filesOnly" if d is None else "ok", d, g, l, events)


def main():
    data = json.loads(Path(__file__).with_name("cases.json").read_text(encoding="utf-8"))

    def resolve(value):
        record = data["scans"][value] if isinstance(value, str) else value
        return {**data["defaults"], **record}

    failures, seen = [], set()
    for case in data["cases"]:
        code = case["id"]
        if code in seen:
            raise ValueError("Repeated ID: " + code)
        seen.add(code)
        actual = compute(resolve(case["a"]), resolve(case["b"]))
        if actual != case["expected"]:
            failures.append(code)
            print(code, "expected", case["expected"], "got", actual)
    print(f"{len(seen) - len(failures)}/{len(seen)} fixture checks passed")
    return int(bool(failures))


if __name__ == "__main__":
    sys.exit(main())
