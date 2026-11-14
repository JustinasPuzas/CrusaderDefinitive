"""Twinwall March: two native CPU castle plans meet across an open courtyard."""
import json
import math
import random


def march(seed, width, starts):
    rng = random.Random(f"twinwall/{seed}/march")
    stamps, witnesses = [], []
    # Two drovers' roads skirt the builders' turf and join at a clump of date palms.
    for sign in (-1, 1):
        for step in range(101):
            t = step / 100
            x = round(width*(.38 + .35*t))
            y = round(width*(.5 + sign*.135*math.sin(math.pi*t)))
            if min(max(abs(x-sx), abs(y-sy)) for sx,sy in starts) > 90:
                stamps.append((18,x,y,5))
                if step % 25 == 0:
                    witnesses.append((18,x,y))
    road = [(x,y) for tool,x,y,size in stamps]
    for _ in range(130):
        x = rng.randrange(width//5, width*4//5)
        y = rng.randrange(width//5, width*4//5)
        if abs(x-width//2)+abs(y-width//2) > width//2-40 or any(
                max(abs(x-sx),abs(y-sy)) < 100 for sx,sy in starts):
            continue
        if any(abs(x-rx)<19 and abs(y-ry)<19 for rx,ry in road):
            continue
        stamps.append((19,x,y,4))
        for j in range(rng.randrange(1,5)):
            stamps.append((rng.choice((40,41,42)), x+j*2, y+rng.randrange(-2,3),1))
    return stamps, witnesses


def write_wing(work, source, north):
    """Keep the lord's economic build list; replace its private curtain with one U."""
    castle = json.loads(source.read_text(encoding="utf-8-sig"))
    def frame(tool, cells):
        return dict(itemType=tool, tilePositionOfsets=[100*y+x for x,y in cells], shouldPause=False)
    # Castle editor coordinates, not world coordinates. The matching keeps are
    # 32 tiles apart, so the north wing ends one tile before the south wing starts.
    outside = 80 if north else 23
    join = 38 if north else 69
    step = -1 if north else 1
    frames = castle["frames"]
    west, east = 79, 26
    walls = [frame(144, [(51,east+1)])]
    runs = [[(outside,y) for y in range(east,west+1)],
            [(x,west) for x in range(outside+step,join+step,step)],
            [(x,east) for x in range(min(outside,join),51)],
            [(x,east) for x in range(56,max(outside,join)+1)]]
    for run in runs:
        # The castle editor normally submits wall strokes in short build steps.
        for i in range(0,len(run),6):
            walls.append(frame(25,run[i:i+6]))
    # Tool 25/26, towers, gates and stairs belong to the private fort plan.
    private = {25,26,27,28, *range(110,115), *range(144,150), *range(180,186)}
    rim = [(v%100,v//100) for f in walls for v in f["tilePositionOfsets"]]
    def clear(f):
        return all(max(abs(v%100-x),abs(v//100-y)) > 9
                   for v in f["tilePositionOfsets"] for x,y in rim)
    castle["frames"] = frames[:2] + walls + [f for f in frames[2:] if f["itemType"] not in private and clear(f)]
    target = work / ("North Wing.aivjson" if north else "South Wing.aivjson")
    target.write_text(json.dumps(castle,separators=(",",":")),encoding="ascii")
    return target
