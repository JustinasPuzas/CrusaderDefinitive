"""Battlefield plans for Three Standards Pass and Crownstone Basin at 1600."""
import math
import random

from Mods.LargeMaps.human_ai_layouts import Candidate
from Mods.LargeMaps.terrain_detail import Box, Cluster, Corridor, decorate, inside


WIDTH = 1600
HOME_HALF = 106
GRASS, WOOD, STONE, IRON, RIVER, DIRT = 19, 41, 12, 16, 14, 18
THREE = Candidate("Three Standards Pass 1600", 63185, 3,
                  ((487, 551, -1, -1), (428, 786, -1, 1), (472, 1036, -1, 1),
                   (967, 523, 1, -1), (1117, 658, 1, -1), (1302, 803, 1, 1),
                   (1108, 949, 1, 1), (967, 1097, 1, 1)),
                  (("Reed Gate", 560, 34), ("Banner Road", 803, 62), ("Cedar Ford", 1055, 39)),
                  "Coppices and reeds follow a broad river. Each allied keep covers a different "
                  "crossing, with sheltered reinforcement roads behind the banks.")
BASIN = Candidate("Crownstone Basin 1600", 42064, 2,
                  ((391, 639, -1, -1), (416, 928, -1, 1),
                   (1208, 549, -1, -1), (1262, 697, 1, 1),
                   (1260, 928, 1, -1), (1207, 1098, -1, -1)),
                  (("North saddle", 620, 30), ("Basin Road", 802, 31), ("South wash", 985, 30)),
                  "Broken sandstone shelves frame a broad dry basin. Iron and stone lie "
                  "on opposite sides of the basin road, beyond the starting estates.")
CANDIDATES = (THREE, BASIN)
BASIN_ORE = (("Iron seam", IRON, 802, 711, 55, 38),
             ("Crownstone quarry", STONE, 812, 898, 56, 42))
BASIN_POOLS = ((714, 1128, 40, 23), (902, 485, 44, 23))


def painting(strokes, tool, x, y, size):
    if inside(WIDTH, x, y, size + 4):
        strokes.append((tool, x, y, size))


def ellipse(strokes, tool, cx, cy, rx, ry, seed, size=5):
    phase = random.Random(seed).uniform(-math.pi, math.pi)
    for dy in range(-ry, ry + 1, 4):
        for dx in range(-rx, rx + 1, 4):
            u, v = dx / rx, dy / ry
            angle = math.atan2(v, u)
            if math.hypot(u, v) <= .91 + .09 * math.sin(3 * angle + phase):
                painting(strokes, tool, cx + dx, cy + dy, size)


def river_x(y):
    return round(805 + 33 * math.sin(y / 183) + 10 * math.cos(y / 58))


def on_river(x, y, margin, lanes):
    return (abs(x - river_x(y)) < 28 + margin
            and not any(abs(y - cy) < half - margin for _, cy, half in lanes))


def crossings(candidate):
    routes = []
    for name, y, half in candidate.lanes:
        # Leave the full approach and room to turn large formations on either
        # bank. Winding access roads connect the lane to the nearest home pad.
        routes.append(Corridor(name, ((605, y), (785, y), (994, y)), half - 5))
    allies = [entry[:2] for entry in candidate.homes[:candidate.humans]]
    routes.append(Corridor("Allied relief road",
                          tuple((x + 22, y + 13) for x, y in allies), 26))
    for index, (_, y, _) in enumerate(candidate.lanes):
        start_x, start_y = allies[min(index, len(allies) - 1)]
        routes.append(Corridor("West approach", ((start_x + 22, start_y + 12),
                                                (567, y), (625, y)), 22))
    for x, y, _, _ in candidate.homes[candidate.humans:]:
        _, target, _ = min(candidate.lanes, key=lambda lane: abs(y - lane[1]))
        routes.append(Corridor("East approach", ((x - 24, y + 12), (1016, target), (971, target)), 22))
    return routes


def home_terrain(candidate, ground):
    districts = []
    for seat, (x, y, side, flank) in enumerate(candidate.homes, 1):
        bigger = candidate == THREE and seat <= 3
        patches = (
            ("farm", GRASS, x - side * 9, y + flank * 75, 32 if bigger else 25, 25 if bigger else 19),
            ("wood", WOOD, x + side * 74, y + flank * 45, 24 if bigger else 19, 19 if bigger else 15),
            ("stone", STONE, x + side * 72, y - flank * 23, 17 if bigger else 13, 13 if bigger else 10),
            ("iron", IRON, x + side * 76, y + flank * 9, 16 if bigger else 12, 13 if bigger else 10),
        )
        for resource, tool, cx, cy, rx, ry in patches:
            if tool == WOOD:
                rng = random.Random(f"{candidate.seed}/wood/{seat}")
                positions = [(cx + dx, cy + dy) for dx in range(-rx, rx + 1, 3)
                             for dy in range(-ry, ry + 1, 3)
                             if (dx / rx) ** 2 + (dy / ry) ** 2 < 1
                             and inside(WIDTH, cx + dx, cy + dy, 5)]
                rng.shuffle(positions)
                budget = 65 if bigger else 39
                if len(positions) < budget:
                    raise ValueError(f"Woodlot for seat {seat} is clipped by the native border.")
                ground.extend((tool, px, py, 1) for px, py in positions[:budget])
            else:
                ellipse(ground, tool, cx, cy, rx, ry, f"{candidate.seed}/home/{resource}")
            districts.append((seat, resource, cx, cy, rx + 9, ry + 9))
    return districts


def scenery(candidate):
    if candidate == THREE:
        return (
            Cluster(691, 400, 115, 65, -.4, "wood"), Cluster(879, 461, 101, 55, .7, "wood"),
            Cluster(594, 679, 119, 67, .49, "wood"), Cluster(686, 681, 42, 29, .22, "stone", 8),
            Cluster(907, 689, 117, 62, -.6, "wood"), Cluster(1014, 751, 95, 45, -.24, "wood"),
            Cluster(713, 914, 119, 59, -.4, "wood"), Cluster(916, 923, 39, 25, .61, "stone", 9),
            Cluster(974, 928, 103, 53, -.36, "wood"), Cluster(544, 909, 103, 49, .5, "wood"),
            Cluster(688, 1174, 129, 58, -.25, "wood"), Cluster(936, 1195, 125, 49, .2, "wood"),
            Cluster(529, 1272, 80, 37, -.55, "wood"), Cluster(855, 1372, 74, 42, .55, "wood"),
            Cluster(1057, 411, 82, 39, -.1, "stone"), Cluster(1157, 797, 79, 36, -.71, "stone"),
            Cluster(332, 692, 87, 55, .36, "wood"), Cluster(355, 954, 83, 55, .36, "wood"),
        )
    return (
        Cluster(652, 505, 91, 41, -.65, "stone"), Cluster(771, 484, 47, 26, -.41, "stone", 13),
        Cluster(901, 527, 148, 55, -.34, "stone"), Cluster(1032, 508, 95, 43, .56, "stone"),
        Cluster(493, 474, 102, 60, -.14, "stone"), Cluster(543, 747, 86, 45, -.6, "stone"),
        Cluster(612, 719, 96, 41, -.72, "stone"), Cluster(979, 717, 98, 52, .52, "stone"),
        Cluster(567, 866, 109, 41, .46, "stone"), Cluster(1054, 865, 87, 57, -.27, "stone"),
        Cluster(727, 1175, 139, 52, -.5, "stone"), Cluster(966, 1192, 114, 48, -.41, "stone"),
        Cluster(822, 1169, 42, 27, -.34, "stone", 11), Cluster(604, 1108, 85, 58, .24, "wood"),
        Cluster(677, 1088, 112, 44, -.35, "wood"), Cluster(890, 454, 83, 45, -.15, "wood"),
        Cluster(336, 786, 95, 45, -.27, "wood"), Cluster(1340, 799, 92, 44, .15, "stone"),
        Cluster(811, 1325, 77, 32, -.11, "stone"),
    )


def plan(candidate, detailed):
    ground = []
    routes = crossings(candidate)
    estates = [Box(x - HOME_HALF, y - HOME_HALF, x + HOME_HALF, y + HOME_HALF)
               for x, y, *_ in candidate.homes]
    reserves = estates.copy()
    ore = BASIN_ORE if candidate == BASIN else ()
    for name, tool, x, y, rx, ry in ore:
        # Leave the resource faces, firing lines and room for troops to form
        # completely open. Nothing in this blueprint claims those tiles.
        reserves.append(Box(x - rx - 34, y - ry - 30, x + rx + 34, y + ry + 30))
        ellipse(ground, tool, x, y, rx, ry, f"{candidate.seed}/{name}")
    if candidate == THREE:
        wet = lambda x, y, pad: on_river(x, y, pad, candidate.lanes)
        for y in range(8, WIDTH - 8, 5):
            if not wet(river_x(y), y, 0):
                continue
            width = round(15 + 3 * math.sin(y / 56) + 3 * math.cos(y / 121))
            for dx in range(-width, width + 1, 5):
                painting(ground, RIVER, river_x(y) + dx, y, 7)
    else:
        def wet(x, y, pad):
            return any(((x - cx) / (rx + pad + 10)) ** 2 + ((y - cy) / (ry + pad + 10)) ** 2 <= 1
                       for cx, cy, rx, ry in BASIN_POOLS)
        for x, y, rx, ry in BASIN_POOLS:
            ellipse(ground, RIVER, x, y, rx, ry, f"{candidate.seed}/water/{x}", 7)

    for route in routes:
        for (ax, ay), (bx, by) in zip(route.points, route.points[1:]):
            steps = max(1, math.ceil(math.hypot(bx - ax, by - ay) / 7))
            for step in range(steps + 1):
                x, y = round(ax + (bx - ax) * step / steps), round(ay + (by - ay) * step / steps)
                if not wet(x, y, 6) and not any(r.contains(x, y, 8) for r in reserves):
                    painting(ground, DIRT, x, y, 7)
    districts = home_terrain(candidate, ground)
    scene, heights, counts, samples = ([], [], {}, [])
    if detailed:
        scene, heights, counts, samples = decorate(WIDTH, candidate.seed, scenery(candidate),
                                                   reserves, routes, wet)
        # Home resource stamps go last and retain identical mapper coordinates.
        ground = scene + ground
    metadata = {"title": candidate.title, "description": candidate.description,
                "width": WIDTH, "seed": candidate.seed, "humans": candidate.humans,
                "keeps": [home[:2] for home in candidate.homes],
                "home_resources": districts, "estates": [box.tuple() for box in estates],
                "contested": ore, "lanes": candidate.lanes,
                "roads": [(route.name, route.points, route.half_width) for route in routes],
                "scenery_strokes": counts, "summit_cells": len(heights)}
    return ground, heights, samples, metadata
