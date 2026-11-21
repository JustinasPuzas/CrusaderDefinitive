"""Check the live picker fixture's native timber and granary observations."""

import argparse
import csv
import json
from pathlib import Path
import re

FIELDS = "clock seat wood granary_id x y request input_x input_y map_size".split()


def verify(run, bepinex_log, seat):
    with (run / "rush-keeper.tsv").open(encoding="utf-8", newline="") as f:
        rows = list(csv.DictReader(f, fieldnames=FIELDS, delimiter="\t"))
    for row in rows:
        for field in set(FIELDS) - {"request"}:
            row[field] = int(row[field])
    if not rows or any(r["seat"] != seat or r["map_size"] != 400 for r in rows):
        raise ValueError("Unexpected native seat or map width in controller trace.")
    if any(before["clock"] >= after["clock"] for before, after in zip(rows, rows[1:])):
        raise ValueError("Expected one advancing native tick per sample row.")
    first = next((r for r in rows if r["granary_id"] >= 0), None)
    if first is None or rows[0]["granary_id"] >= 0:
        raise ValueError("No newly built granary was observed.")
    request = next((r for r in reversed(rows) if r["request"] == "granary" and r["clock"] < first["clock"]), None)
    if request is None or first["clock"] - request["clock"] > 30:
        raise ValueError("No matching granary request preceded the native structure.")
    debit = next(((before, after) for before, after in zip(rows, rows[1:])
                  if request["clock"] <= before["clock"] < after["clock"] <= first["clock"] + 2
                  and after["clock"] - before["clock"] == 1 and after["wood"] < before["wood"]), None)
    if debit is None:
        raise ValueError("The native structure appeared without an adjacent observed timber debit.")
    log = bepinex_log.read_text(encoding="utf-8-sig", errors="replace")
    connected = re.search(rf"The Rush Keeper connected on AI seat {seat}: [^\r\n]*Border Patrol\.map", log)
    if not connected:
        raise ValueError("The host log did not connect the registered controller on the expected seat and map.")
    if re.search(r"Battlefield mismatch|battlefields diverged|AI seat disconnected|failed to converge", log, re.I):
        raise ValueError("The local match logged a synchronization failure.")
    return {"map": "Border Patrol", "nativeSeat": seat, "request": request,
            "firstGranary": first, "woodBefore": debit[0]["wood"], "woodAfter": debit[1]["wood"],
            "debitClock": debit[1]["clock"], "connectionLog": connected.group(0)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("run", type=Path)
    parser.add_argument("bepinex_log", type=Path)
    parser.add_argument("--seat", type=int, default=2)
    args = parser.parse_args()
    print(json.dumps(verify(args.run, args.bepinex_log, args.seat), indent=2))


if __name__ == "__main__":
    main()
