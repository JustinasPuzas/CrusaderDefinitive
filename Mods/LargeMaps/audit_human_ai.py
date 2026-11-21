"""Audit movement and resources and render an overview of both map candidates."""
import argparse
from array import array
from collections import deque
from html import escape
import json
from pathlib import Path
import statistics
import struct
import sys
import zlib

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from Mods.LargeMaps.human_ai_layouts import CANDIDATES


WIDTH = 800
OPEN, FARM, WOOD, STONE, IRON, RIVER, FORD, INSIDE = (1 << i for i in range(8))
RESOURCES = {"farm": FARM, "wood": WOOD, "stone": STONE, "iron": IRON}
NEIGHBORS = (-WIDTH, -1, 1, WIDTH)
PAINT = {11: OPEN, 12: STONE, 14: RIVER, 16: IRON, 18: OPEN, 19: OPEN | FARM, 41: WOOD, 341: OPEN}
COLORS = {0: (37, 42, 42), INSIDE: (180, 151, 107), OPEN: (224, 192, 142),
          FARM: (118, 148, 84), WOOD: (54, 88, 55), STONE: (153, 149, 140),
          IRON: (146, 83, 53), RIVER: (61, 121, 132), FORD: (99, 150, 152)}


def planned_terrain(path):
    tiles = bytearray(WIDTH * WIDTH)
    for y in range(2, WIDTH - 2):
        left = WIDTH // 2 - min(y + 1, WIDTH - y) + 2
        start, end = y * WIDTH + left, (y + 1) * WIDTH - left
        tiles[start:end] = bytes([INSIDE | OPEN]) * (end - start)
    for row in path.read_text(encoding="ascii").splitlines():
        tool, x, y, size, _ = map(int, row.split())
        if tool not in PAINT:
            continue
        for dy in range(-size, size + 1):
            for dx in range(-size, size + 1):
                if dx * dx + dy * dy > size * size:
                    continue
                index = (y + dy) * WIDTH + x + dx
                if tiles[index] & INSIDE:
                    tiles[index] = INSIDE | PAINT[tool]
    return tiles


def points(left, top, right, bottom, *, width=WIDTH):
    return (y * width + x for y in range(top, bottom + 1) for x in range(left, right + 1))


def flood(tiles, origin, limit=None, *, width=WIDTH, links=None):
    left, top, right, bottom = limit or (1, 1, width - 2, width - 2)
    distance = array("i", [-1]) * len(tiles)
    if not tiles[origin] & OPEN:
        return distance
    distance[origin] = 0
    queue = deque([origin])
    steps_with_links = ((-width, 1), (width, 16), (-1, 64), (1, 4))
    while queue:
        index = queue.popleft()
        steps = distance[index] + 1
        permitted = links[index] if links else 255
        for offset, mask in steps_with_links:
            if not permitted & mask:
                continue
            next_index = index + offset
            if distance[next_index] >= 0 or not tiles[next_index] & OPEN:
                continue
            y, x = divmod(next_index, width)
            if limit is None or (left <= x <= right and top <= y <= bottom):
                distance[next_index] = steps
                queue.append(next_index)
    return distance


def resource_access(tiles, flag, region, distance, x_min=None, side=None, *, width=WIDTH):
    count = 0
    best = None
    for index in region:
        if not tiles[index] & flag:
            continue
        count += 1
        for offset in (-width, width, -1, 1):
            neighbor = index + offset
            walk = distance[neighbor]
            if walk >= 0 and (side is None or side * (neighbor % width - x_min) >= 0):
                best = walk if best is None else min(best, walk)
    return {"tiles": count, "walk": best}


def home_regions(deposits, *, width=WIDTH):
    # Brush margins can touch. Assign any shared sample to the closest deposit
    # center so it contributes to only one starting economy.
    claims = {name: {} for name in RESOURCES}
    for seat, name, x, y, rx, ry in deposits:
        for index in points(x - rx, y - ry, x + rx, y + ry, width=width):
            cost = (x - index % width) ** 2 + (y - index // width) ** 2
            previous = claims[name].get(index)
            if previous is None or (cost, seat) < previous:
                claims[name][index] = (cost, seat)
    regions = {(seat, name): [] for seat, name, *_ in deposits}
    for name, spots in claims.items():
        for index, (_, seat) in spots.items():
            regions[seat, name].append(index)
    return regions


def crossing(tiles, left, right, middle, half, *, width=WIDTH, links=None):
    top, bottom = middle - half, middle + half
    start = middle * width + left
    if not tiles[start] & OPEN:
        start = next((y * width + left for y in range(top, bottom + 1)
                      if tiles[y * width + left] & OPEN), start)
    bounds = (left, top, right, bottom)
    distances = flood(tiles, start, bounds, width=width, links=links)
    destinations = [i for i in points(right, top, right, bottom, width=width) if distances[i] >= 0]
    # Measure the width of the continuous dry corridor across every column.
    clearance = bottom - top + 1
    for x in range(left, right + 1):
        longest = current = 0
        for index in points(x, top, x, bottom, width=width):
            current = current + 1 if distances[index] >= 0 else 0
            longest = max(longest, current)
        clearance = min(clearance, longest)
    return {"left": [left, start // width], "right": [right, middle],
            "crossing_walk": min((distances[i] for i in destinations), default=None),
            "minimum_width": clearance}


def audit(meta, tiles, links=None):
    failures = []

    def require(condition, message):
        if not condition:
            failures.append(message)

    seat_count = len(meta["keeps"])
    humans = meta["humans"]
    width = meta["width"]
    wide = width > WIDTH
    homes = [(y + 12) * width + x for x, y in meta["keeps"]]
    routes = {}
    resources = [{} for _ in homes]
    distances = [flood(tiles, origin, width=width, links=links) for origin in homes]
    regions = home_regions(meta["home_resources"], width=width)
    for seat, name, x, y, _, _ in meta["home_resources"]:
        result = resource_access(tiles, RESOURCES[name], regions[seat, name], distances[seat - 1], width=width)
        result["center"] = [x, y]
        resources[seat - 1][name] = result
        minimum = {"farm": 400, "wood": 28, "iron": 95, "stone": 95}[name]
        require(result["tiles"] >= minimum and result["walk"] is not None and result["walk"] <= (125 if wide else 105),
                f"Slot {seat} lacks nearby {name} ({result['tiles']} tiles, walk {result['walk']}).")

    for seat, (x, y) in enumerate(meta["keeps"], 1):
        walk = distances[seat - 1]
        require(all(walk[i] >= 0 for i in homes), f"Slot {seat} cannot reach every keep from its courtyard.")
        radius = 45 if wide else 31
        pad = sum(bool(tiles[i] & OPEN) for i in points(x - radius, y - radius, x + radius, y + radius, width=width)
                  if max(abs(i % width - x), abs(i // width - y)) > 10)
        require(pad >= (7300 if wide else 3100), f"Slot {seat} has limited clear castle and economy ground ({pad} tiles).")
        resources[seat - 1]["workspace"] = pad

    for name, y, half in meta["lanes"]:
        left, right = (623, 977) if wide else (314, 485)
        lane = crossing(tiles, left, right, y, half, width=width, links=links)
        require(lane["crossing_walk"] is not None and lane["minimum_width"] >= 15,
                f"{name} lacks a continuous crossing 15 tiles wide.")
        routes[name] = lane

    reinforcements = []
    for seat in range(humans - 1):
        west = 610 if wide else 345
        distance = flood(tiles, homes[seat], (1, 1, west, width - 2), width=width, links=links)[homes[seat + 1]]
        require(0 < distance <= (375 if wide else 205),
                "The allied west road does not adequately connect neighboring human keeps.")
        reinforcements.append(distance)
    teams = []
    for group in (resources[:humans], resources[humans:]):
        summary = {}
        for name in RESOURCES:
            walks = [s[name]["walk"] for s in group if s[name]["walk"] is not None]
            summary[name] = {"tiles": sum(s[name]["tiles"] for s in group),
                             "mean_walk": round(statistics.mean(walks), 1) if walks else None}
        teams.append(summary)

    if seat_count == 8:
        for name in RESOURCES:
            first, second = (team[name] for team in teams)
            larger = max(first["tiles"], second["tiles"])
            require(larger > 0 and abs(first["tiles"] - second["tiles"]) / larger <= .25,
                    f"Team-wide {name} supply differs by more than 25 percent.")
            walks = first["mean_walk"], second["mean_walk"]
            require(None not in walks and abs(walks[0] - walks[1]) <= 22,
                    f"Average walks to {name} differ by more than 22 tiles.")

    field = {}
    for label, tool, x, y, rx, ry in meta["contested"]:
        name = "stone" if tool == 12 else "iron"
        bounds = (x - rx - 6, y - ry - 6, x + rx + 6, y + ry + 6)
        reaches = []
        for edge, side, group in ((x - 8, -1, distances[:humans]), (x + 8, 1, distances[humans:])):
            access = [resource_access(tiles, RESOURCES[name], points(*bounds, width=width), d, edge, side, width=width)
                      for d in group]
            reaches.append(min((r["walk"] for r in access if r["walk"] is not None), default=None))
        count = access[0]["tiles"]
        require(count > sum(t[name]["tiles"] for t in teams), f"{label} is smaller than combined local {name}.")
        require(None not in reaches and max(reaches) <= (490 if wide else 240)
                and abs(reaches[0] - reaches[1]) <= (85 if wide else 51),
                f"{label} does not have comparable west/east reach ({reaches}).")
        field[label] = {"tiles": count, "west_east_walk": reaches, "center": [x, y]}
    return {"routes": routes, "reinforcements": reinforcements, "resources": resources,
            "team_totals": teams, "contested": field, "failures": failures}


def terrain_png(path, tiles):
    priority = (RIVER, FORD, IRON, STONE, WOOD, FARM, OPEN, INSIDE)
    palette = [bytes(COLORS[next((flag for flag in priority if value & flag), 0)]) for value in range(256)]
    rows = [b"\x00" + b"".join(palette[tile] for tile in tiles[y * WIDTH:(y + 1) * WIDTH])
            for y in range(WIDTH)]

    def chunk(name, content):
        return struct.pack(">I", len(content)) + name + content + struct.pack(">I", zlib.crc32(name + content))

    path.write_bytes(b"\x89PNG\r\n\x1a\n"
                     + chunk(b"IHDR", struct.pack(">IIBBBBB", WIDTH, WIDTH, 8, 2, 0, 0, 0))
                     + chunk(b"IDAT", zlib.compress(b"".join(rows))) + chunk(b"IEND", b""))


def card(meta, audit_result, folder, native_done):
    title = escape(meta["title"])
    layer = [f'<image href="{folder}/terrain.png" x="0" y="0" width="800" height="800"/>']
    humans = meta["humans"]
    for name, route in audit_result["routes"].items():
        x, y = route["left"]
        right, last_y = route["right"]
        layer.append(f'<path class="route" d="M{x},{y} L{right},{last_y}"/>')
        layer.append(f'<text class="lane" x="399" y="{y - 11}">{escape(name)}</text>')
    for slot, (x, y) in enumerate(meta["keeps"], 1):
        kind = "human" if slot <= humans else "ai"
        layer.append(f'<g class="{kind}"><title>Slot {slot}, ({x}, {y})</title>'
                     f'<circle cx="{x}" cy="{y}" r="15"/><text x="{x}" y="{y + 5}">{slot}</text></g>')
    for name, values in audit_result["contested"].items():
        x, y = values["center"]
        layer.append(f'<rect class="claim" x="{x-42}" y="{y-31}" width="84" height="62" rx="13"/>'
                     f'<text class="ore" x="{x}" y="{y+4}">{escape(name)}</text>')
    details = []
    for slot, home in enumerate(audit_result["resources"], 1):
        x, y = meta["keeps"][slot - 1]
        role = "1 · Human" if slot <= humans else "2 · AI"
        cells = "".join(f'<td>{r["tiles"]} / {r["walk"]}</td>' for r in (home[key] for key in RESOURCES))
        details.append(f"<tr><th>{slot}</th><td>{role}</td><td>{x}, {y}</td>{cells}</tr>")
    for label, team in zip(("Humans total", "AI total"), audit_result["team_totals"]):
        cells = "".join(f'<td>{r["tiles"]} / {r["mean_walk"]}</td>' for r in team.values())
        details.append(f'<tr class="totals"><th colspan="3">{label}</th>{cells}</tr>')
    routes = ", ".join(f'{name} ({r["minimum_width"]} tiles)'
                       for name, r in audit_result["routes"].items())
    reinforcement = " and ".join(map(str, audit_result["reinforcements"]))
    field = "".join(
        f"<li>{escape(name)} has {r['tiles']} mineral tiles. Closest human and AI walks to their "
        f"respective faces are {r['west_east_walk'][0]} and {r['west_east_walk'][1]} tiles.</li>"
        for name, r in audit_result["contested"].items()
    )
    failures = audit_result["failures"]
    status = "Native terrain and keep checks passed" if native_done and not failures else (
        "Native terrain readback · review findings" if native_done else "Plan preview · native checks pending")
    issues = "".join(f"<li>{escape(issue)}</li>" for issue in failures)
    native_links = (f'<a href="{folder}/{title.replace(" ", "%20")}.map">Map file</a> · '
                    f'<a href="{folder}/verify.log">Native seat log</a> · ' if native_done else "")
    return f"""
    <section><h2>{title}</h2>
    <p class="status">{status} · {humans}v{len(meta['keeps']) - humans} · 800 tiles · seed {meta['seed']}</p>
    <p>{escape(meta['description'])}</p>
    <svg viewBox="0 0 800 800" role="img" aria-label="{title} battlefield, starting keeps and approach lanes">
      {"".join(layer)}
    </svg>
    <p><b>Narrowest measured dry widths.</b> {routes}. The west-bank relief walks between adjacent allies are
        {reinforcement} tiles.</p>
    {f'<ul>{field}</ul>' if field else ''}
    <p><b>Home economy.</b> Each resource cell lists terrain tiles followed by shortest dry walk
    from the keep apron. Team totals show tiles and average walks.</p>
    <div class="table"><table><thead><tr><th>Slot</th><th>Team</th><th>Keep</th>
      <th>Farm</th><th>Wood</th><th>Stone</th><th>Iron</th></tr></thead>
      <tbody>{"".join(details)}</tbody></table></div>
    {f'<ul class="findings">{issues}</ul>' if issues else ''}
    <p class="links">{native_links}<a href="{folder}/audit.json">Terrain audit</a> ·
      <a href="{folder}/plan.json">Layout data</a></p></section>
    """


def render(output):
    cards = []
    native_pass = True
    for candidate in CANDIDATES:
        folder = output / candidate.slug
        meta = json.loads((folder / "plan.json").read_text(encoding="utf-8"))
        path = folder / "terrain.bin"
        native = path.is_file() and (folder / "native.json").is_file()
        tiles = path.read_bytes() if native else planned_terrain(folder / "plan.txt")
        if len(tiles) != WIDTH ** 2:
            raise ValueError("Terrain dimensions differ from the map specification.")
        result = audit(meta, tiles)
        result["terrain_source"] = "native reopen" if native else "planned brush coverage"
        (folder / "audit.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
        terrain_png(folder / "terrain.png", tiles)
        cards.append(card(meta, result, candidate.slug, native))
        native_pass &= native and not result["failures"]
        print(f"{candidate.title}: {result['terrain_source']}", flush=True)
        for failure in result["failures"]:
            print("  " + failure, flush=True)
    css = """
    :root{color-scheme:light;font:16px/1.5 Georgia,serif;color:#33271f;background:#efe7d9}
    body{max-width:1110px;margin:auto;padding:24px}
    h1{font-size:2.4rem;margin-bottom:.3rem}h2{font-size:1.65rem;margin:0}
    a{color:#235864}p{margin:.7rem 0}
    .grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,470px),1fr));gap:24px}
    section{min-width:0;background:#fcf5e8;border:1px solid #ccbd9f;padding:18px;border-radius:4px}
    svg{width:100%;display:block;border:1px solid #675745;border-radius:3px}
    svg text{text-anchor:middle;fill:white;font:bold 16px Arial,sans-serif}
    svg .lane,svg .ore{font-size:15px;paint-order:stroke;stroke:#25221c;stroke-width:3.5px}
    .human circle{fill:#174d78;stroke:#e6f3ff;stroke-width:2}
    .ai circle{fill:#872b23;stroke:#fff1dc;stroke-width:2}
    .route{stroke:#fff4cc;stroke-width:3;stroke-dasharray:7 5;fill:none}
    .claim{stroke:#ffeabd;stroke-width:2;fill:none}
    .status,.links,table{font-family:system-ui,sans-serif;font-size:.84rem}
    .status{font-weight:650;color:#315b5d}
    .table{overflow-x:auto}table{border-collapse:collapse;width:100%;white-space:nowrap}
    td,th{text-align:left;border-bottom:1px solid #dacbb1;padding:.25rem}
    .totals{background:#f1e7d2;font-weight:620}.findings{color:#792c25}
    """
    (output / "index.html").write_text(f"""<!doctype html>
    <html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
    <title>Human versus AI map candidates</title><style>{css}</style>
    <h1>Human versus AI map candidates</h1>
    <p>Blue shields mark human starts, red shields mark AI starts, and dashed lines show suggested
    approaches. Green marks farmable oasis and dark green marks trees. Pale gray marks stone,
    rust marks iron, and blue-green marks water. The light outlines mark contested deposits.</p>
    <p>Host Three Standards Pass in standard Steam Multiplayer with both friends, then assign
    everyone to the suggested teams and starts. The dedicated Co-op lobby admits two humans.
    Crownstone Basin fits either lobby type.</p>
    <p>The map stores terrain and keep locations. The lobby sets human and AI roles, teams and
    settings. The native fixture substitutes registered
    remote human seats locally, so online invites and long matches still need a playtest.</p>
    <main class="grid">{"".join(cards)}</main></html>""", encoding="utf-8")
    return native_pass


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--require-native", action="store_true")
    args = parser.parse_args()
    passed = render(args.output)
    sys.exit(int(args.require_native and not passed))
