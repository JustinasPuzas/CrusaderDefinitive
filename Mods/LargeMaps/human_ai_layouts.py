"""Seeds, home economies and routes for the human-versus-AI review maps."""
import math
import random
from dataclasses import dataclass

from Mods.LargeMaps.generate import GRASS, WOOD, STONE, IRON, DIRT, RIVER
from Mods.LargeMaps.landscapes import SCRUB


@dataclass(frozen=True)
class Candidate:
    title: str
    seed: int
    humans: int
    # x, y, direction from the keep to the rear economy, farm flank
    homes: tuple
    lanes: tuple
    description: str

    @property
    def slug(self):
        return self.title.lower().replace(" ", "-")


THREE_STANDARDS = Candidate(
    "Three Standards Pass", 63185, 3,
    ((253, 247, -1, 1), (215, 394, -1, 1), (254, 548, -1, -1),
     (475, 223, 1, 1), (568, 324, 1, -1), (655, 399, 1, 1),
     (568, 472, 1, 1), (475, 574, 1, -1)),
    (("Reed Gate", 260, 28), ("Banner Road", 394, 42), ("Cedar Ford", 531, 30)),
    "Three western keeps hold the river crossings. Reinforcements can follow the "
    "west bank from Reed Gate to Banner Road and the southern Cedar Ford. "
    "Five eastern keeps can threaten each crossing, with a reserve behind the middle.",
)

QUARRY = Candidate(
    "Crownstone Basin", 42064, 2,
    ((238, 339, -1, -1), (239, 462, -1, 1),
     (466, 220, 1, 1), (569, 339, 1, -1),
     (569, 456, 1, 1), (466, 579, 1, -1)),
    (("North saddle", 303, 24), ("Basin Road", 402, 19), ("South wash", 492, 24)),
    "Two allied keeps guard the west bank of a broad dry basin. "
    "Each keep has its own oasis, woods, stone and iron. The biggest iron seam "
    "and quarry sit on either side of Basin Road, within reach of both armies.",
)

CANDIDATES = (THREE_STANDARDS, QUARRY)
COMMONS = (("Iron seam", IRON, 396, 349, 34, 22),
           ("Crownstone quarry", STONE, 401, 448, 35, 24))


def build(candidate):
    rng = random.Random(candidate.seed)
    stamps = []
    grove_tiles = set()
    keeps = [home[:2] for home in candidate.homes]
    resources = []

    def put(tool, x, y, size):
        if abs(x - 399.5) + abs(y - 399.5) < 392 - size * 2:
            stamps.append((tool, x, y, size, 1))
            return True
        return False

    def ellipse(tool, x, y, rx, ry, size=5):
        for dy in range(-ry, ry + 1, 4):
            for dx in range(-rx, rx + 1, 4):
                if (dx / rx) ** 2 + (dy / ry) ** 2 <= 1:
                    put(tool, x + dx, y + dy, size)

    def grove(x, y, count, radius_x, radius_y):
        positions = [(x + dx, y + dy) for dx in range(-radius_x, radius_x + 1, 3)
                     for dy in range(-radius_y, radius_y + 1, 3)
                     if (dx / radius_x) ** 2 + (dy / radius_y) ** 2 <= 1]
        rng.shuffle(positions)
        placed = 0
        for px, py in positions:
            if any((px + dx, py + dy) in grove_tiles
                   for dx in range(-2, 3) for dy in range(-2, 3)):
                continue
            if put(WOOD, px, py, 1):
                placed += 1
                grove_tiles.add((px, py))
                if placed == count:
                    return
        raise ValueError(f"Only placed {placed}/{count} trees at {(x, y)}")

    # Broken dry washes and occasional scrub outside keep yards and roads.
    for _ in range(145):
        x, y = rng.randrange(45, 755), rng.randrange(35, 765)
        if any(max(abs(x-a), abs(y-b)) < 79 for a, b in keeps):
            continue
        if any(abs(y-center) < half_width + 10 for _, center, half_width in candidate.lanes):
            if 300 < x < 500:
                continue
        direction = rng.choice((-1, 1))
        for i in range(rng.randint(2, 7)):
            put(rng.choice((DIRT, SCRUB, SCRUB)), x + i * 5, y + direction * i * 3, 5)

    if candidate == THREE_STANDARDS:
        for y in range(4, 799, 4):
            if any(abs(y-center) < half_width for _, center, half_width in candidate.lanes):
                continue
            x = round(396 + 11 * math.sin(y / 57) + 6 * math.sin(y / 23))
            for dx in (-8, -4, 0, 4, 8):
                put(RIVER, x + dx, y, 6)
        # The southern road is screened by cedars off the route. The north and
        # middle crossings keep their long lines of sight.
        for x, y in ((334, 482), (456, 498), (342, 572), (454, 574), (338, 190),
                     (454, 200), (336, 325), (454, 286)):
            grove(x, y, 10, 13, 10)
    else:
        for x, y, rx, ry in ((351, 548, 29, 17), (449, 269, 26, 18)):
            ellipse(RIVER, x, y, rx, ry, 6)
        for x, y in ((330, 375), (471, 383), (333, 423), (474, 426), (330, 512), (457, 515)):
            grove(x, y, 8, 10, 10)
        for _, tool, x, y, rx, ry in COMMONS:
            ellipse(tool, x, y, rx, ry, 5)
    for _, y, width in candidate.lanes:
        for x in range(311, 489, 5):
            if candidate == QUARRY and any(
                ((x - cx) / (rx + 7)) ** 2 + ((y - cy) / (ry + 7)) ** 2 <= 1
                for _, _, cx, cy, rx, ry in COMMONS
            ):
                continue
            for offset in (-6, 0, 6) if width > 35 else (0,):
                put(DIRT, x, y + offset + round(2 * math.sin(x / 15)), 6)

    for seat, (x, y, side, flank) in enumerate(candidate.homes, 1):
        strong = candidate == THREE_STANDARDS and seat <= candidate.humans
        # Identical travel bands for all roles. Human estates on Three Standards
        # have roughly five-thirds the productive area to offset two fewer keeps.
        home = (
            ("farm", GRASS, x - side * 8, y + flank * 56,
             28 if strong else 22, 19 if strong else 15),
            ("wood", WOOD, x + side * 53, y + flank * 49,
             21 if strong else 17, 19 if strong else 15),
            ("stone", STONE, x + side * 57, y - flank * 22,
             14 if strong else 11, 12 if strong else 9),
            ("iron", IRON, x + side * 57, y + flank * 7,
             14 if strong else 11, 12 if strong else 9),
        )
        for name, tool, cx, cy, rx, ry in home:
            if tool == WOOD:
                grove(cx, cy, 55 if strong else 33, rx, ry)
            else:
                ellipse(tool, cx, cy, rx, ry, 5)
            resources.append((seat, name, cx, cy, rx + 9, ry + 9))
        stamps.append((60, x, y, 0, seat))
    return stamps, resources
