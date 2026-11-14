"""Seeded battlefield features shared by the stock and wide skirmish editors."""
import math
import random


LANDSCAPES = {"classic": "Classic", "reedwater": "Reedwater Fords", "caravan": "Caravan Wells",
              "thornwatch": "Thornwatch Marches"}
STEAM_SCENARIOS = {"reedwater": 17, "caravan": 73, "thornwatch": 91, "twinwall": 113}
WIDE_LANDSCAPES = {**LANDSCAPES, "twinwall":"Twinwall March"}
GRASS, WOOD, STONE, IRON = 19, 41, 12, 16
RIVER, FORD, DIRT, SAND, SCRUB = 14, 15, 18, 11, 341


def battlefield(style, seed, width, starts, defenders):
    """Return editor stamps and witness tiles to verify in the saved map."""
    if style == "twinwall":
        from Mods.LargeMaps.twinwall import march
        return march(seed, width, starts)
    if style == "thornwatch":
        from Mods.LargeMaps.thornwatch import marches
        return marches(seed, width, starts)
    if style not in ("reedwater", "caravan"):
        raise ValueError("Choose a listed landscape.")
    form = random.Random(f"{style}/{seed}/ground")
    groves = random.Random(f"{style}/{seed}/resources")
    scale = width / 800
    stamps, witnesses = [], []
    roadway = set()

    def inside(x, y, margin):
        return abs(x - width / 2) + abs(y - width / 2) < width / 2 - 2*margin - 6

    def safe(x, y, margin):
        return (inside(x, y, margin) and
                all(max(abs(x - sx), abs(y - sy)) > 85 + margin for sx, sy in starts))

    def paint(tool, x, y, size):
        x, y = round(x), round(y)
        if safe(x, y, size + 2) and (x//5,y//5) not in roadway:
            stamps.append((tool, x, y, size))
            return True
        return False

    # Set crossings and banks from the same curve. The ford is a full transverse
    # band, so an army entering from either bank has a continuous shallow route.
    phase = form.uniform(-math.pi, math.pi)
    def channel(y):
        x = width * (.50 + .052 * math.sin(2 * math.pi * y / width + phase)
                     + .019 * math.sin(5 * math.pi * y / width + phase))
        # Bend the river round each home district before painting either bank.
        # Taper the influence of a castle along the river to avoid square bends.
        for seat, (sx, sy) in enumerate(starts):
            padding = 103 + 13 * scale
            influence = max(0, min(1, 1 - (abs(y-sy) - padding) / (60*scale)))
            if seat < defenders:
                x += max(0, sx + padding - x) * influence
            else:
                x -= max(0, x - (sx - padding)) * influence
        return x

    def blob(tool, x, y, rx, ry, angle, brush=7):
        """Fill a rotated, slightly asymmetric patch at native brush spacing."""
        co, si = math.cos(angle), math.sin(angle)
        for v in range(-round(ry), round(ry)+1, 5):
            span = rx * math.sqrt(max(0, 1-(v/ry)**2))
            for u in range(-round(span), round(span)+1, 5):
                skew = u + .22*v
                paint(tool, x+co*skew-si*v, y+si*skew+co*v, brush)

    # Wind-scoured dunes and old flood channels give the empty flanks a grain.
    # These marks spend no home resources and are all laid under the landmarks.
    weather = random.Random(f"{style}/{seed}/flanks")
    for _ in range(155 if style == "caravan" else 95):
        x, y = weather.randrange(width), weather.randrange(width)
        length = weather.uniform(14, 44) * scale
        if not safe(x, y, min(length*.45, 32)):
            continue
        angle = (-.41 if style=="caravan" else .71) + weather.uniform(-.38,.38)
        thickness = weather.uniform(2.5, 6.5) * scale
        ground = weather.choice((SAND,SAND,SCRUB)) if style=="caravan" else weather.choice((DIRT,SCRUB,SCRUB))
        co, si = math.cos(angle), math.sin(angle)
        for u in range(-round(length), round(length)+1, 5):
            t = u/length
            middle = thickness*(1-2*t*t)
            span = max(0, thickness*(1-t*t))
            for v in range(-round(span), round(span)+1, 5):
                paint(ground, x+u*co-(middle+v)*si, y+u*si+(middle+v)*co, 5)

    if style == "reedwater":
        crossings = [width * v for v in (form.uniform(.31, .36), .50, form.uniform(.65, .70))]
        # Riparian meadows sweep along the outside of alternating bends. Clumps
        # and clearings use the same bank geometry as the channel itself.
        for n in range(3, 34):
            y = (n + groves.uniform(-.35,.35))*width/36
            bank = -1 if math.sin(y/width*19+phase) < 0 else 1
            cx = channel(y) + bank*groves.uniform(19,27)*scale
            angle = 1.45 + groves.uniform(-.30,.30)
            blob(GRASS, cx,y, groves.uniform(14,32)*scale,groves.uniform(6,12)*scale,angle)
            for _ in range(18):
                px = cx + bank*groves.uniform(4,12)*scale
                py = y + groves.uniform(-17,17)*scale
                if min(abs(py-ford) for ford in crossings)>19*scale:
                    paint(WOOD, px, py, 1)
        for y in range(8, width - 8, 5):
            cx = channel(y)
            radius = round(scale * (8 + 3 * math.sin(y / width * 14 + phase)))
            shallow = min(abs(y - crossing) for crossing in crossings) < 13 * scale
            for dx in range(-radius, radius + 1, 5):
                paint(FORD if shallow else RIVER, cx + dx, y, 7)
            if inside(round(cx), y, radius + 12) and (y % 40 == 8 or
                    any(abs(y - cross) < 2.5 for cross in crossings)) and all(
                        abs(abs(y-cross)-13*scale)>8 for cross in crossings):
                witnesses.append((FORD if shallow else RIVER, round(cx), y))

    # Choose commons from the frontier between the nearest opposing keeps.
    # Paired targets stay well outside the personal resource districts. At
    # Reedwater the commons follow opposite banks. At Caravan they anchor the road.
    commons = []
    for flank, target_y in enumerate((.35, .65)):
        candidates = []
        for y in range(int(width * (target_y - .16)), int(width * (target_y + .16)), 4):
            for x in range(int(width * .26), int(width * .74), 4):
                if not safe(x, y, round(26 * min(2, scale)) + 6):
                    continue
                west = min(math.hypot(x-sx, y-sy) for sx, sy in starts[:defenders])
                east = min(math.hypot(x-sx, y-sy) for sx, sy in starts[defenders:])
                bank = (x - channel(y)) * (-1 if flank == 0 else 1)
                if style == "reedwater" and abs(bank) < 16 * scale + 28 * min(2, scale):
                    continue
                score = abs(west-east) + abs(y-width*target_y) * .38
                if style == "reedwater":
                    score += abs(bank - (18 * scale + 34)) * .70
                if commons and math.hypot(x-commons[0][0], y-commons[0][1]) < 65 * min(2, scale):
                    continue
                candidates.append((score, x, y))
        if not candidates:
            raise ValueError("No space for a frontier district with this layout.")
        _, cx, cy = min(candidates)
        commons.append((cx, cy))

    if style == "caravan":
        # Two spurs meet the wells. The road between them stays open for armies.
        (north_x, north_y), (south_x, south_y) = commons
        waypoints = [(width*.20, width*.55), (north_x, north_y),
                     (south_x, south_y), (width*.83, width*.48)]
        for (ax, ay), (bx, by) in zip(waypoints, waypoints[1:]):
            length = math.hypot(bx-ax, by-ay)
            steps = math.ceil(length / 4)
            bend = form.uniform(8, 19) * scale
            for i in range(steps + 1):
                t = i / steps
                curve = bend * math.sin(math.pi*t)
                x = ax+(bx-ax)*t - (by-ay)*curve/length
                y = ay+(by-ay)*t + (bx-ax)*curve/length
                if inside(x,y,10):
                    stamps.append((DIRT, round(x), round(y), 9))
                    for gx in range(round(x)//5-2,round(x)//5+3):
                        for gy in range(round(y)//5-2,round(y)//5+3):
                            roadway.add((gx,gy))
                if i in range(12,steps-10,24) and safe(x,y,14):
                    witnesses.append((DIRT,round(x),round(y)))

        # Clusters of waterholes follow an old watercourse on either flank.
        # Leave their facing sides open for approaches from the caravan road.
        for nx, ny, direction in ((.40,.25,1),(.23,.51,-1),(.65,.69,-1),(.64,.37,1),(.42,.73,1)):
            x = width*(nx+groves.uniform(-.014,.014))
            y = width*(ny+groves.uniform(-.014,.014))
            angle = direction*.48
            for delta in (-15,4,17):
                ox, oy = x+delta*scale, y+math.sin(delta/13)*8*scale
                blob(GRASS,ox,oy,17*scale,10*scale,angle)
                if delta!=4:
                    blob(RIVER,ox,oy,10*scale,5*scale,angle,5)
            for _ in range(35):
                paint(WOOD, x+groves.gauss(0,13)*scale, y+groves.uniform(9,16)*scale, 1)

    for flank, (cx, cy) in enumerate(commons):
        # Leave a clear track through the middle of each district. Vary the
        # islands of arable ground; native tree objects are placed individually.
        reach = min(2, scale)
        def beside_track(dx, dy, margin):
            # Pick the nearest bank of the road with room for the whole patch.
            for drift in range(0,85,4):
                for angle in range(0,360,30):
                    x = round(cx+dx+drift*math.cos(math.radians(angle)))
                    y = round(cy+dy+drift*math.sin(math.radians(angle)))
                    if safe(x,y,margin) and all((gx,gy) not in roadway
                            for gx in range((x-margin)//5,(x+margin)//5+1)
                            for gy in range((y-margin)//5,(y+margin)//5+1)):
                        return x,y
            raise ValueError("No open roadside for a frontier resource.")
        for sign in (-1, 1):
            ox, oy = beside_track(sign*14*reach, -5*reach, round(11*reach))
            for dy in range(-round(9*reach), round(9*reach)+1, 4):
                half = (11 if style == "reedwater" else 8) * reach * math.sqrt(max(0, 1-(dy/(10*reach))**2))
                for dx in range(-round(half), round(half)+1, 4):
                    paint(GRASS, ox + dx, oy + dy, 5)
            witnesses.append((GRASS, round(ox), round(oy)))
            for i in range(22 if style == "reedwater" else 8):
                x = ox + groves.uniform(-8, 8)*reach
                y = oy - (9 + groves.uniform(0, 5))*reach
                paint(WOOD, x, y, 1)
        if style == "caravan":
            tool = IRON if flank == 0 else STONE
            mx, my = beside_track(0, 17*reach, 15)
            for i in range(7):
                paint(tool, mx + (i-3)*3, my + math.sin(i)*2, 6)
            witnesses.append((tool, mx, my))
            witnesses.append((DIRT, cx, cy))
    return stamps, witnesses
