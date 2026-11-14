"""Natural defenses and sparse vegetation for Thornwatch Marches."""
import math
import random


def summit(cx, cy):
    """Flat castle platform with longer slopes towards its east and west roads."""
    for dy in range(-42,43):
        for dx in range(-84,85):
            grade = math.hypot(max(abs(dy)-18, 0), max(abs(dx)-24, 0)*.4)
            height = 24 - round(grade)
            if height>0:
                yield cx+dx, cy+dy, height


def marches(seed, width, starts):
    rng = random.Random(f"thornwatch/{seed}/defenses")
    flora = random.Random(f"thornwatch/{seed}/flora")
    stamps, witnesses = [], []
    occupied = set()
    # Castle layouts, human construction and starting economies have native
    # footprints in tiles. The clearings stay the same size on a larger world.
    def inside(x, y, margin):
        return abs(x-width/2) + abs(y-width/2) < width/2 - 2*margin - 7

    def stamp(tool, x, y, brush):
        x, y = round(x), round(y)
        if not inside(x, y, brush + 3):
            return False
        stamps.append((tool,x,y,brush))
        occupied.add((x//8,y//8))
        return True

    def clear(x, y, margin=0):
        return all(max(abs(x-sx),abs(y-sy)) > 84+margin for sx,sy in starts)

    def sample(tool, x, y, brush):
        if stamp(tool,x,y,brush):
            witnesses.append((tool,round(x),round(y)))

    # Small outcrops, low scrub and exposed stone follow the old drainage
    # channels. Scatter trunks independently so the groves have clear edges.
    ground = random.Random(f"thornwatch/{seed}/washes")
    for _ in range(140):
        x, y = ground.randrange(width), ground.randrange(width)
        if not inside(x,y,20) or not clear(x,y,20):
            continue
        angle = ground.uniform(-.9,-.2)
        tool = ground.choice((11,18,341,341))
        length = ground.randrange(14,32)*min(width/800,2)
        for offset in range(-round(length), round(length), 4):
            bend = 5*math.sin(offset/length*2.4)
            px = x+offset*math.cos(angle)-bend*math.sin(angle)
            py = y+offset*math.sin(angle)+bend*math.cos(angle)
            if clear(px,py,9):
                stamp(tool,px,py,3+round(4*(1-abs(offset)/length)))

    # A marsh belt around the first keep has open eastern and western entrances.
    # The deeper pools inside each crescent force a detour even for units that
    # can wade through the native marsh.
    cx, cy = starts[0]
    phase = rng.uniform(-.11,.11)
    radius = 102 if width==800 else 117
    def outside_district(x,y,margin):
        # The moat already follows an ellipse outside the castle. Preserve the
        # actual home mines and farms without carving square corners in the water.
        return (not (abs(x-cx)<83+margin and abs(y-cy)<52+margin) and
                all(max(abs(x-sx),abs(y-sy))>85+margin for sx,sy in starts[1:]))
    for side in (-1,1):
        for degrees in range(19,163,2):
            a = math.radians(degrees) + phase
            wave = 4*math.sin(3*a+phase) + 3*math.sin(7*a)
            r = radius + wave
            x, y = cx+r*math.cos(a), cy+side*r*.87*math.sin(a)
            if not outside_district(x,y,3):
                continue
            for offset in (-9,-4,1,6,11):
                stamp(17,x+offset*math.cos(a),y+side*offset*math.sin(a),7)
            if degrees%12==1:
                stamp(130,x+15*math.cos(a),y+side*15*math.sin(a),1)
                stamp(341,x+18*math.cos(a),y+side*18*math.sin(a),4)
        for degrees in range(25,158,3):
            a = math.radians(degrees)+phase
            r = radius + 4*math.sin(3*a+phase) + 3*math.sin(7*a)
            x, y = cx+r*math.cos(a), cy+side*r*.87*math.sin(a)
            if outside_district(x,y,6):
                stamp(14,x,y,5)
                if degrees==91:
                    witnesses.append((14,round(x),round(y)))
                    sample(17,x+10*math.cos(a),y+side*10*math.sin(a),3)

    # The heights use a broad flat foundation. The stone ledges along its north
    # and south slopes leave the longer east and west ramps free for carts.
    hx, hy = starts[1]
    if width==800:
        for dx in range(-28,29,4):
            for dy in range(-28,29,4):
                stamp(2,hx+dx,hy+dy,8)
        stamp(24,hx,hy,24)
        for dx in range(28,53,4):
            stamp(3,hx+dx,hy+24,6)
    for side in (-1,1):
        for dx in range(-28,31,3):
            y = hy+side*(36+round(4*math.cos(dx/12)))
            x = hx+dx
            # On the stock map, home resources are concentrated within 85 tiles.
            # Decorative non-quarry stones keep these deposits out of that budget.
            stamp(11,x,y,4)
            if width>800 and abs(dx)<15:
                stamp(12,x,y,3)

    # A wooded approach has individual trunks, a broad winding lane between
    # the stands, and clear ground beside the castle for its first buildings.
    for seat,(sx,sy) in enumerate(starts[2:],2):
        angle = math.atan2(width/2-sy,width/2-sx)
        front = 105 if width==800 else 116
        for flank in (-1,1):
            for n in range(26):
                a = angle + flank*(.33+n*.026)
                r = front + 8*math.sin(a*4+seat)
                x, y = sx+r*math.cos(a), sy+r*math.sin(a)
                if not clear(x,y,5):
                    continue
                if seat%2:  # Weathered rock spurs flanking the open saddle.
                    stamp(11,x,y,6)
                    if n%2==0:
                        stamp(12,x,y,4)
                else:
                    stamp(341,x,y,5)
                    for _ in range(5):
                        px, py = x+rng.uniform(-5,5), y+rng.uniform(-5,5)
                        stamp(rng.choice((40,41,42,43)),px,py,1)

    # Disperse small stands as well as isolated trees. A deterministic budget
    # limits native tree objects even on a 3200 map.
    single_trees = 52 if width==800 else 126 if width==1600 else 210
    planted = 0
    for _ in range(single_trees*15):
        if planted==single_trees:
            break
        x, y = flora.randrange(width), flora.randrange(width)
        if not inside(x,y,19) or not clear(x,y,17) or (x//8,y//8) in occupied:
            continue
        for field in range(1 if planted%4 else 4):
            px, py = x+flora.randrange(-7,8), y+flora.randrange(-7,8)
            tool = flora.choice((40,41,42,43))
            if field==0 and planted%20==0:
                sample(tool,px,py,1)
            else:
                stamp(tool,px,py,1)
        if planted%3==0:
            stamp(341,x+4,y+4,4)
            stamp(130,x+9,y+3,1)
        if planted%7==0:
            stamp(11,x-9,y+5,4)
        planted+=1
    return stamps,witnesses
