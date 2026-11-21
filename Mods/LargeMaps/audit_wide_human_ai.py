"""Compare paired 1600 native terrain exports and show the results."""
import argparse
import base64
from collections import Counter
import csv
from html import escape
import json
from pathlib import Path
import struct
import sys
import zlib

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from Mods.LargeMaps.audit_human_ai import audit, flood, points, OPEN, INSIDE, FARM, WOOD, STONE, IRON, RIVER, FORD
from Mods.LargeMaps.terrain_detail import ROCKS, SHRUBS
from Mods.LargeMaps.validate_human_ai import digest
from Mods.LargeMaps.wide_human_ai import CANDIDATES, BASIN, WIDTH


VIEWS = {
    CANDIDATES[0].slug: (
        ("Reed Gate and the middle-bank woods", (555, 414, 1060, 785)),
        ("Cedar Ford and the southern woodlots", (530, 889, 1060, 1230))),
    BASIN.slug: (
        ("Iron seam and northern sandstone shoulder", (560, 443, 1095, 817)),
        ("Crownstone quarry and the southern wash", (561, 797, 1111, 1190))),
}
SURFACES = ((215, 184, 133), (193, 155, 109), (180, 162, 109),
            (182, 172, 144), (117, 135, 82), (160, 149, 127))
SHOT_ALLOWANCE = 190
TOWER_FOOTPRINT_ALLOWANCE = 9


def read(folder):
    names = ("terrain", "links", "surface", "height")
    layers = {name: (folder / (name + ".bin")).read_bytes() for name in names}
    if any(len(layer) != WIDTH ** 2 for layer in layers.values()):
        raise ValueError("Expected four complete native terrain layers.")
    return layers


def scene_witnesses(path):
    witnesses = {"trees": set(), "rocks": set(), "shrubs": set()}
    counts = Counter()
    with path.open(encoding="utf-8", newline="") as stream:
        for row in csv.DictReader(stream, delimiter="\t"):
            tool, x, y, requested, flags, _, organism, height, links = map(int, row.values())
            reason = None
            category = None
            if tool in ROCKS:
                category = "rocks"
                if flags & (0x1000 | 0x20000 | 0x80000):
                    reason = "resource flag"
                elif organism == 0 and not flags & 0x80:
                    reason = "missing prop"
            elif tool in SHRUBS:
                category = "shrubs"
                if organism == 0:
                    reason = "missing shrub"
                elif flags & 0x1000:
                    counts["shrubs_with_wood"] += 1
            elif tool in range(40, 44):
                category = "trees"
                if organism == 0 or not flags & 0x1000:
                    reason = "missing tree"
            elif tool == 90:
                counts["hills_painted"] += 1
                counts["hills_saved"] += height == requested
            if category:
                counts[category + "_painted"] += 1
                if reason is None:
                    witnesses[category].add((x, y))
                    counts[category + "_saved"] += 1
                    if not links:
                        counts[category + "_no_walk_link"] += 1
                else:
                    counts[category + "_" + reason] += 1
    return witnesses, dict(counts)


def strongholds(meta, layers, report):
    estate_heights = []
    for left, top, right, bottom in meta["estates"]:
        estate_heights.append(max(layers["height"][i] for i in points(left, top, right, bottom, width=WIDTH)
                                  if layers["terrain"][i] & INSIDE))
    report["estate_ground_maximum"] = estate_heights
    if max(estate_heights) > 8:
        report["failures"].append("A starting estate contains raised terrain.")
    for name, tool, x, y, rx, ry in meta["contested"]:
        flag = STONE if tool == 12 else IRON
        ore = [divmod(i, WIDTH) for i in points(x - rx - 6, y - ry - 6, x + rx + 6, y + ry + 6, width=WIDTH)
               if layers["terrain"][i] & flag]
        if not ore:
            report["contested"][name]["estate_gaps"] = []
            report["failures"].append(f"{name} is absent from the reopened map.")
            continue
        # Measure across the closest actual ore pixel, including diagonal approach
        # and a tower/crew footprint that can extend beyond the district mouth.
        distances = [min(max(left - tx, tx - right, top - ty, ty - bottom, 0) for ty, tx in ore)
                     for left, top, right, bottom in meta["estates"]]
        available = min(distances) - TOWER_FOOTPRINT_ALLOWANCE
        report["contested"][name]["estate_gaps"] = distances
        report["contested"][name]["net_after_tower_footprint"] = available
        if available < SHOT_ALLOWANCE:
            report["failures"].append(f"{name} clears only {available} tiles after tower footprint allowance.")


def reproducible_compare(before, after, old_result, new_result, meta):
    changes = {}
    for name, key in (("trees", WOOD), ("quarry", STONE), ("iron", IRON), ("farm", FARM)):
        changes[name] = sum(bool(v & key) for v in after["terrain"]) - sum(bool(v & key) for v in before["terrain"])
    protected_changes = sum(
        before["terrain"][i] != after["terrain"][i] or before["height"][i] != after["height"][i]
        for area in meta["estates"] for i in points(*area, width=WIDTH))
    new_result["scenery_delta"] = changes
    new_result["protected_estate_tile_changes"] = protected_changes
    new_result["native_surface_changes"] = sum(a != b for a, b in zip(before["surface"], after["surface"]))
    new_result["native_elevation_changes"] = sum(a != b for a, b in zip(before["height"], after["height"]))
    if protected_changes:
        new_result["failures"].append(f"{protected_changes} protected estate tiles changed under scenery.")
    for index, (old, new) in enumerate(zip(old_result["resources"], new_result["resources"]), 1):
        for name in ("farm", "wood", "stone", "iron"):
            if old[name]["tiles"] != new[name]["tiles"] or old[name]["walk"] != new[name]["walk"]:
                new_result["failures"].append(f"Slot {index} {name} lost its initial amount or walking distance.")
    for lane, old in old_result["routes"].items():
        new = new_result["routes"][lane]
        if new["minimum_width"] < old["minimum_width"] - 4 or new["crossing_walk"] != old["crossing_walk"]:
            new_result["failures"].append(f"Scenery narrowed or diverted {lane}.")
    for name, old in old_result["contested"].items():
        new = new_result["contested"][name]
        before_walks, after_walks = old["west_east_walk"], new["west_east_walk"]
        new["baseline_west_east_walk"] = before_walks
        # Preserve field supply exactly. Small detours around separate scenery
        # are acceptable as long as access remains comparable for both teams.
        if old["tiles"] != new["tiles"] or any(
                a is None or b is None or abs(a - b) > max(4, a // 50)
                for a, b in zip(before_walks, after_walks)):
            new_result["failures"].append(f"Scenery materially changed the quantity or route to {name}.")


def co_op_test_waypoints(folder, layers, meta):
    """Give both LAN clients matching rounds of ordinary player movement orders."""
    terrain, links = layers["terrain"], layers["links"]
    paths = []
    for (x, y), (_, crossing_y, _) in zip(meta["keeps"][:2], meta["lanes"][:2]):
        start = (y + 16) * WIDTH + x + 10
        goal = crossing_y * WIDTH + 877
        distance = flood(terrain, start, width=WIDTH, links=links)
        if distance[goal] < 1:
            raise ValueError("No native route for a Crownstone LAN test squad.")
        path = [goal]
        while path[-1] != start:
            cell = path[-1]
            previous = next((cell - offset for offset, bit in
                             ((-WIDTH, 1), (WIDTH, 16), (-1, 64), (1, 4))
                             if distance[cell - offset] == distance[cell] - 1 and links[cell - offset] & bit), None)
            if previous is None:
                raise ValueError("Cannot trace Crownstone's native LAN route.")
            path.append(previous)
        paths.append(path[::-1])
    turns = (max(map(len, paths)) + 40) // 41
    rows = []
    for turn in range(1, turns + 1):
        row = []
        for path in paths:
            point = round((len(path) - 1) * turn / turns)
            for shift in (0, -1, 1, -2, 2, -3, 3):
                if 0 <= point + shift < len(path):
                    cell = path[point + shift]
                    if all(terrain[cell + step] & OPEN for step in range(4)):
                        row.extend((cell % WIDTH, cell // WIDTH))
                        break
            else:
                raise ValueError("No archer formation space for one of the LAN test legs.")
        rows.append(" ".join(map(str, row)))
    (folder / "test-coop-waypoints.txt").write_text("\n".join(rows) + "\n", encoding="ascii")


def png(path, size, rows):
    def chunk(name, data):
        return struct.pack(">I", len(data)) + name + data + struct.pack(">I", zlib.crc32(name + data))
    path.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", *size, 8, 2, 0, 0, 0))
                     + chunk(b"IDAT", zlib.compress(b"".join(rows))) + chunk(b"IEND", b""))


def native_preview(path, layers, region):
    left, top, right, bottom = region
    terrain, heights, surface = (layers[name] for name in ("terrain", "height", "surface"))
    rows = []
    for y in range(top, bottom):
        row = bytearray([0])
        for x in range(left, right):
            i = y * WIDTH + x
            tile = terrain[i]
            if not tile:
                row.extend((38, 43, 39))
                continue
            relief = min(13, max(0, heights[i] - 8))
            shade = relief * -2 + (heights[i - 1] - heights[i + 1]) * 3
            shade += (x * 17 ^ y * 67 ^ (x * y) >> 4) % 9 - 4
            rgb = SURFACES[min(surface[i], len(SURFACES) - 1)]
            for mask, color in ((WOOD, (47, 78, 52)), (RIVER, (66, 113, 126)), (FORD, (102, 143, 139)),
                                (IRON, (135, 75, 49)), (STONE, (151, 144, 131)), (FARM, (105, 140, 74))):
                if tile & mask:
                    rgb = color
                    break
            row.extend(max(0, min(255, value + shade)) for value in rgb)
        rows.append(bytes(row))
    png(path, (right - left, bottom - top), rows)


def graphic(path, layers, region, keep_marks, witnesses, routes=(), estate_boxes=(), ore=()):
    left, top, right, bottom = region
    image = path.with_suffix(".png")
    native_preview(image, layers, region)
    out = [f'<svg xmlns="http://www.w3.org/2000/svg" width="{right-left}" height="{bottom-top}" '
           f'viewBox="{left} {top} {right-left} {bottom-top}" '
           'role="img" aria-label="Terrain readback diagram">',
           f'<image href="data:image/png;base64,{base64.b64encode(image.read_bytes()).decode("ascii")}" '
           f'x="{left}" y="{top}" width="{right-left}" height="{bottom-top}"/>']
    for category, radius, color in (("trees", 3.6, "#345437"), ("rocks", 3.1, "#a59a86"), ("shrubs", 2.3, "#858956")):
        for x, y in sorted(witnesses[category]):
            if left <= x < right and top <= y < bottom:
                out.append(f'<circle cx="{x+1.5}" cy="{y+1.5}" r="{radius+1}" fill="#32291f" opacity=".24"/>'
                           f'<circle cx="{x}" cy="{y}" r="{radius}" fill="{color}"/>')
    for x0, y0, x1, y1 in estate_boxes:
        out.append(f'<rect x="{x0}" y="{y0}" width="{x1-x0}" height="{y1-y0}" '
                   'fill="none" stroke="#fcebc0" stroke-width="2" stroke-dasharray="7 5"/>')
    for name, x, y, rx, ry in ore:
        out.append(f'<ellipse cx="{x}" cy="{y}" rx="{rx+9}" ry="{ry+9}" stroke="#fae7af" '
                   f'stroke-width="2.6" fill="none"/><text x="{x}" y="{y+4}">{escape(name)}</text>')
    for name, info in routes:
        x, y = info["left"]
        right_x, right_y = info["right"]
        out.append(f'<path d="M{x},{y} L{right_x},{right_y}" stroke="#fff7d0" opacity=".65" '
                   f'stroke-dasharray="8 8" stroke-width="4"/><text x="{(x+right_x)//2}" y="{y-14}">{escape(name)}</text>')
    for slot, (x, y, human) in enumerate(keep_marks, 1):
        if left <= x < right and top <= y < bottom:
            color = "#244871" if human else "#8a3b2d"
            out.append(f'<circle cx="{x}" cy="{y}" r="20" fill="{color}" stroke="#fff0cb" stroke-width="2.5"/>'
                       f'<text x="{x}" y="{y+6}">{slot}</text>')
    out.append('<style>text{font:bold 19px system-ui,sans-serif;text-anchor:middle;fill:#fff7dd;'
               'paint-order:stroke;stroke:#28211b;stroke-width:4px}</style></svg>')
    path.write_text("".join(out), encoding="utf-8")


def card(meta, report, slug, native):
    role = f"{meta['humans']}v{len(meta['keeps'])-meta['humans']}"
    roles = [(i, xy, "Human" if i <= meta["humans"] else "AI") for i, xy in enumerate(meta["keeps"], 1)]
    table = "".join(f"<tr><th>{i}</th><td>{kind}</td><td>{x}, {y}</td>"
                    + "".join(f"<td>{r['tiles']} / {r['walk']}</td>" for r in
                              (report["resources"][i-1][key] for key in ("farm", "wood", "stone", "iron")))
                    + "</tr>" for i, (x, y), kind in roles)
    stages = native.get("phase_codes", {})
    native_text = ", ".join(f"{phase} {'passed' if status == 0 else f'exit {status}'}"
                            for phase, status in stages.items())
    landmarks = "".join(f"<li>{escape(name)} has {r['tiles']:,} mineral tiles and west/east walks "
                        f"of {r['west_east_walk'][0]} and {r['west_east_walk'][1]} tiles. Nearest estate "
                        f"clearance is {min(r['estate_gaps'], default=0)} tiles before the tower footprint allowance.</li>"
                        for name, r in report["contested"].items())
    apps = report.get("scenery", {})
    decor = (f"{report['scenery_delta']['trees']} extra harvestable vegetation tiles, "
             f"{apps.get('shrubs_saved', 0)} visible shrub stamps "
             f"({apps.get('shrubs_with_wood', 0)} carry the native wood flag), "
             f"and {apps.get('hills_saved', 0)} confirmed hill crests. "
             f"Saved surface detail changed on {report['native_surface_changes']:,} tiles. "
             f"{apps.get('rocks_saved', 0)} of {apps.get('rocks_painted', 0)} standalone rock stamps "
             "were confirmed by the terrain or organism layers.")
    issues = "".join(f"<li>{escape(issue)}</li>" for issue in report["failures"])
    crops = "".join(f'<h3>{escape(label)}</h3><div class="pair">'
                    f'<object data="{slug}/base/crop-{index}.svg" aria-label="{escape(label)} before"></object>'
                    f'<object data="{slug}/detail/crop-{index}.svg" aria-label="{escape(label)} after"></object></div>'
                    for index, (label, _) in enumerate(VIEWS[slug]))
    return f"""
    <section><h2>{escape(meta["title"])} <small>{role}</small></h2><p>{escape(meta['description'])}</p>
    <p><strong>Saved scenery.</strong> {decor}</p>
    <p><strong>Native fixture.</strong> {native_text}.</p>
    <div class="pair captions"><div>1600 baseline</div><div>1600 with detail</div></div>
    <div class="pair"><object data="{slug}/base/overview.svg" aria-label="Whole map before"></object>
    <object data="{slug}/detail/overview.svg" aria-label="Whole map with details"></object></div>
    {crops}
    <p>Resources list saved tiles followed by dry walking distance. Keep numbers match the maps above.</p>
    <table><thead><tr><th>Slot</th><th>Role</th><th>Keep</th><th>Farm</th><th>Wood</th>
    <th>Stone</th><th>Iron</th></tr></thead><tbody>{table}</tbody></table>
    {f'<ul>{landmarks}</ul>' if landmarks else ''}
    {f'<ul class="issues">{issues}</ul>' if issues else ''}
    <p><a href="{slug}/detail/audit.json">Detailed audit</a> · <a href="{slug}/detail/terrain.log">Native reopen log</a></p></section>
    """


def review(root):
    cards = []
    for c in CANDIDATES:
        folder = root / c.slug
        results, inputs = {}, {}
        for variant in ("base", "detail"):
            stage = folder / variant
            meta = json.loads((stage / "plan.json").read_text(encoding="utf-8"))
            if not (stage / "terrain.bin").exists():
                print(f"Waiting for {c.title} {variant}", flush=True)
                break
            layers = read(stage)
            result = audit(meta, layers["terrain"], layers["links"])
            strongholds(meta, layers, result)
            witnesses, counts = scene_witnesses(stage / "detail-readback.tsv")
            result["scenery"] = counts
            result["native_terrain_sha256"] = digest(stage / "terrain.bin")
            if variant == "detail":
                reproducible_compare(inputs["base"], layers, results["base"], result, meta)
                if c == BASIN and not result["failures"]:
                    co_op_test_waypoints(stage, layers, meta)
            marks = [(x, y, i < meta["humans"]) for i, (x, y) in enumerate(meta["keeps"])]
            ore = [(name, x, y, rx, ry) for name, _, x, y, rx, ry in meta["contested"]]
            graphic(stage / "overview.svg", layers, (0, 0, WIDTH, WIDTH), marks, witnesses,
                    result["routes"].items(), meta["estates"], ore)
            for i, (_, crop) in enumerate(VIEWS[c.slug]):
                graphic(stage / ("crop-" + str(i) + ".svg"), layers, crop, marks, witnesses, ore=ore)
            (stage / "audit.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
            results[variant], inputs[variant] = result, layers
            print(c.title, variant, result["failures"], flush=True)
        if "detail" in results:
            native = json.loads((stage / "native.json").read_text(encoding="utf-8"))
            cards.append(card(meta, result, c.slug, native))
    if cards:
        header = """<!doctype html><meta charset="utf-8"><meta name="viewport" content="width=device-width">
        <title>Crusader 1600 terrain review</title>
        <style>
        body{background:#ece5d7;color:#322b22;font:16px/1.55 system-ui,sans-serif;max-width:1150px;margin:auto;padding:24px}
        h1,h2,h3{font-family:Georgia,serif;margin:.5em 0} h1{font-size:2.45rem}h2{font-size:2rem}
        section{background:#fbf6eb;padding:22px;border:1px solid #cdbfa4;margin:20px 0;border-radius:4px}
        small{font:600 .47em system-ui,sans-serif;color:#705442}p{margin:.55em 0}a{color:#26475e}
        .pair{display:grid;grid-template-columns:1fr 1fr;gap:12px}.captions{text-align:center;font-weight:650;margin:9px 0}
        object{width:100%;display:block;background:#262b27;border-radius:4px}
        table{border-collapse:collapse;font-size:.9rem}th,td{padding:.22rem .8rem;text-align:left;border-bottom:1px solid #daceb4}
        .issues{color:#8d3629}
        </style><h1>Crusader battlefields at 1600</h1>
        <p>These diagrams use terrain reopened by the native wide editor. Blue keep markers are
        suggested human starts, red are AI, and light squares mark the designed starting estates.</p>
        <p>Central firing separation is measured from those estate edges. The wide game does not
        enforce estate boundaries. The numeric allowance is a design margin, not a verified maximum
        for every weapon. The fixture does not establish three-account Steam play.</p>
        """
        (root / "index.html").write_text(header + "".join(cards), encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    review(parser.parse_args().output)
