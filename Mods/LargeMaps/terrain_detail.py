"""Seeded slopes, ground textures and scenery for native desert maps."""
from collections import Counter
from dataclasses import dataclass
import math
import random


STONE_TEXTURE = 11
PEBBLES = 13
DIRT = 18
SCRUB_GRASS = 341
SHRUBS = (130, 132, 135, 138, 153)
ROCKS = (205, 206, 207, 208, 209)


@dataclass(frozen=True)
class Box:
    left: int
    top: int
    right: int
    bottom: int

    def contains(self, x, y, padding=0):
        return self.left - padding <= x <= self.right + padding and self.top - padding <= y <= self.bottom + padding

    def tuple(self):
        return self.left, self.top, self.right, self.bottom


@dataclass(frozen=True)
class Corridor:
    name: str
    points: tuple
    half_width: int

    def contains(self, x, y, padding=0):
        radius = self.half_width + padding
        for (ax, ay), (bx, by) in zip(self.points, self.points[1:]):
            dx, dy = bx - ax, by - ay
            t = min(1, max(0, ((x - ax) * dx + (y - ay) * dy) / (dx * dx + dy * dy)))
            if (x - ax - dx * t) ** 2 + (y - ay - dy * t) ** 2 <= radius ** 2:
                return True
        return False


@dataclass(frozen=True)
class Cluster:
    x: int
    y: int
    long: int
    short: int
    angle: float
    style: str
    height: int = 0


def inside(width, x, y, margin=0):
    return abs(x - (width - 1) / 2) + abs(y - (width - 1) / 2) < width / 2 - 9 - 2 * margin


def decorate(width, seed, clusters, reserves, routes, wet):
    """Return native strokes, gentle height cells and separated mapper counts."""
    rng = random.Random(f"terrain-detail/{seed}")
    strokes, samples = [], []
    heights = {}
    counts = Counter()
    objects = set()

    def safe(x, y, margin):
        return (inside(width, x, y, margin) and not wet(x, y, margin)
                and not any(area.contains(x, y, margin) for area in reserves)
                and not any(route.contains(x, y, margin) for route in routes))

    def add(tool, x, y, size, category, clearance):
        if not safe(x, y, clearance):
            return False
        strokes.append((tool, x, y, size))
        counts[category] += 1
        return True

    for cluster in clusters:
        cx, cy, a, b = cluster.x, cluster.y, cluster.long, cluster.short
        cos, sin = math.cos(cluster.angle), math.sin(cluster.angle)
        variation = rng.uniform(0, 2 * math.pi)

        def grain(x, y):
            dx, dy = x - cx, y - cy
            u, v = (dx * cos + dy * sin) / a, (-dx * sin + dy * cos) / b
            angle = math.atan2(v, u)
            return math.hypot(u, v) / (1 + .12 * math.cos(3 * angle + variation)
                                      + .07 * math.cos(5 * angle - variation))

        extent = round(1.22 * max(a, b))
        max_grade = cluster.height
        if max_grade:
            # Protect lanes even at the foot. A flat base of height 8 grades up
            # slowly to the crest; keep a separate height reserve from props.
            if not safe(cx, cy, extent + 5):
                raise ValueError(f"Rocky shoulder at {(cx, cy)} intersects a protected area.")
            for y in range(cy - extent, cy + extent + 1):
                for x in range(cx - extent, cx + extent + 1):
                    rise = round(max_grade * max(0, 1 - grain(x, y) ** 2) ** 2)
                    if rise:
                        heights[x, y] = max(heights.get((x, y), 8), 8 + rise)
            samples.append((90, cx, cy, 8 + max_grade))

        # Correlated patches rather than noise on individual tiles. The edges
        # overlap and taper into the surrounding unpainted sand.
        for y0 in range(cy - extent, cy + extent + 1, 10):
            for x0 in range(cx - extent, cx + extent + 1, 10):
                x, y = x0 + rng.randint(-3, 3), y0 + rng.randint(-3, 3)
                radius = grain(x, y)
                if radius > .97 + rng.uniform(-.10, .04):
                    continue
                wave = math.sin((x - cx) / 27 + variation) + math.cos((y - cy) / 39)
                if cluster.style == "wood":
                    tool = SCRUB_GRASS if radius < .67 or wave > .42 else DIRT
                else:
                    tool = STONE_TEXTURE if radius < .63 else PEBBLES if wave > .3 else DIRT
                add(tool, x, y, rng.randint(6, 8), "texture", 14)

        # Place individual native objects at a repeatable spacing. Wood is
        # harvestable, so it is counted separately from brush and rock scenery.
        spacing = 7 if cluster.style == "wood" else 10
        for y0 in range(cy - extent, cy + extent + 1, spacing):
            for x0 in range(cx - extent, cx + extent + 1, spacing):
                x, y = x0 + rng.randint(-2, 2), y0 + rng.randint(-2, 2)
                radius = grain(x, y)
                if radius > 1 or (x // 4, y // 4) in objects:
                    continue
                probability = (1 - radius) * (.74 if cluster.style == "wood" else .49) + .07
                if rng.random() > probability:
                    continue
                draw = rng.random()
                if cluster.style == "wood" and draw < .73:
                    tool, category = rng.choice((40, 41, 42, 42, 43)), "wild_tree"
                elif cluster.style == "stone" and draw < .42:
                    tool, category = rng.choice(ROCKS), "decorative_rock"
                else:
                    tool, category = rng.choice(SHRUBS), "shrub"
                if add(tool, x, y, 1, category, 11):
                    objects.add((x // 4, y // 4))
    return strokes, [(x, y, h) for (x, y), h in sorted(heights.items())], dict(counts), samples
