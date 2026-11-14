"""Build a relocation plan for a private x64 DE 2.8.2 process. Never writes a game DLL."""
import hashlib
import re
from pathlib import Path
import struct

from geometry import Layout, patch_geometry_operands
from Shared.game import NATIVE_SHA256

GRID = 0x3a11dc0
MANAGER = 0x405edb0
STOCK = Layout(800)
# The arena is mapped at this exact module-relative address. Both absolute RVA
# operands and RIP-relative x64 operands can address its entire contents.
ARENA = 0x10000000

# Stock RVA and in-memory bytes per tile. 0x46848b0 uses four bytes in memory
# and two on disk. 0x5759230 is the packed, 18-byte-per-tile save section.
LAYERS = {
    0x419f6b0:4, 0x42d8b30:4, 0x4411fb0:4, 0x454b430:4, 0x46848b0:4,
    0x47bdd30:2, 0x485a770:2, 0x48f71b0:4, 0x4a312b0:1, 0x4a7faf0:1,
    0x4ace010:2, 0x4b6aa50:2, 0x4c07490:1, 0x4c559b0:2, 0x4cf23f0:2,
    0x4d8ee30:1, 0x4ddd350:1, 0x4e2b870:1, 0x4e79d90:1, 0x4ec82b0:1,
    0x4f167d0:1, 0x4f64cf0:2, 0x5001730:1, 0x504fc50:2, 0x50ec690:2,
    0x51890d0:1, 0x51d75f0:1, 0x5225b10:2, 0x52c2550:2, 0x535ef90:1,
    0x53ad4b0:1, 0x53fb9d0:1, 0x5449ef0:1, 0x5759230:18,
    0x57f5c70:2, 0x5cdae70:1, 0x5d2aca0:1,
}


class Plan:
    def __init__(self, native, width, arena=ARENA):
        if width not in (1600, 3200):
            raise ValueError("Unsupported expanded width")
        self.world = Layout(width)
        raw = Path(native).read_bytes()
        if hashlib.sha256(raw).hexdigest() != NATIVE_SHA256:
            raise ValueError("Unsupported CrusaderDE.dll")
        pe = struct.unpack_from("<I", raw, 0x3c)[0]
        optional_size = struct.unpack_from("<H", raw, pe+20)[0]
        section = pe+24+optional_size
        if raw[section:section+5] != b".text":
            raise ValueError("Missing engine text section")
        size, self.start, _, file_offset = struct.unpack_from("<IIII", raw, section+8)
        self.text = raw[file_offset:file_offset+size]
        self.edits = {}
        self.grid = arena
        self.scratch = self.grid + ((self.world.end + 4095) & ~4095)
        cursor = self.scratch + width*width*4
        self.layers = {}
        for rva, stride in LAYERS.items():
            self.layers[rva] = cursor
            cursor += (self.world.cells*stride + 4095) & ~4095
        self.size = cursor-self.grid

    def operand(self, site, original, new):
        if struct.unpack_from("<i", self.text, site-self.start)[0] != original:
            raise ValueError(f"Unexpected original operand at {site:#x}")
        if site in self.edits and self.edits[site] != (original, new):
            raise ValueError(f"Conflicting relocations at {site:#x}")
        self.edits[site] = (original,new)

    def relative(self, site, old, new):
        self.operand(site,old-site-4,new-site-4)

    def write(self, out):
        with open(out, "wb") as f:
            f.write(b"CLWIDE01")
            f.write(struct.pack("<6i",self.world.width,self.grid,self.size,self.grid,self.scratch,len(self.layers)))
            for rva, new in self.layers.items():
                f.write(struct.pack("<3i",rva,new,self.world.cells*LAYERS[rva]))
            f.write(struct.pack("<i",len(self.edits)))
            for site,(old,new) in sorted(self.edits.items()):
                f.write(struct.pack("<3i",site,old,new))


def build_plan(native, output, width=1600, arena=ARENA):
    plan = Plan(native, width, arena)
    world = plan.world
    shift_delta = (width // 800).bit_length() - 1
    # Preserve the existing 0xe4-byte geometry header and all the fields after
    # the stock object. Only the three builder arguments point at the new grid.
    patch_geometry_operands(width, STOCK, world, plan.operand, plan.layers[0x48f71b0]-MANAGER)
    plan.relative(0x4bc37,0x42d910,plan.scratch)
    plan.relative(0x4c13b,0x69e910,plan.scratch+4*width*width)
    plan.relative(0x501b1,0x48f71b0,plan.layers[0x48f71b0])
    # The editor click stores its packed candidate in the old header.
    plan.relative(0x8ab0a,GRID+STOCK.rows+8,plan.grid+world.rows+8)
    # Inspector uses an image-relative address for every packed tile field.
    plan.operand(0x839c7,GRID+STOCK.rows+8,plan.grid+world.rows+8)
    # Only audited routines in the click -> event 0x15 -> post-tick write
    # path. Never globally replace constants shared with unrelated systems.
    ranges = [(0x839d0,0x83ca3), (0x111d0,0x11507), (0x6fe90,0x709a0),
              (0x6a620,0x6a780), (0xe3360,0xe3448), (0x7ae50,0x7b032),
              (0xd86f0,0xd90d0), (0xe3b90,0xe4307)]
    values = {GRID+STOCK.rows+8:plan.grid+world.rows+8,
              GRID+STOCK.reverse:plan.grid+world.reverse,
              GRID+STOCK.mask:plan.grid+world.mask,
              STOCK.rows+8:world.rows+8}
    values.update(plan.layers)
    # The settlement cache validates its keep, camp, stockpile and production
    # slots against the structure occupying each building's packed tile.
    plan.operand(0xcc21e,0x4b6aa50,plan.layers[0x4b6aa50])
    plan.operand(0x69738,STOCK.mask,plan.grid+world.mask-GRID)
    plan.operand(0x6979a,STOCK.mask,plan.grid+world.mask-GRID)
    values.update({rva-MANAGER:new-MANAGER for rva,new in plan.layers.items()})
    for start,end in ranges:
        for old,new in values.items():
            for hit in re.finditer(re.escape(struct.pack("<i",old)),plan.text[start-plan.start:end-plan.start]):
                plan.operand(start+hit.start(),old,new)
    for site in (0x11440,0xe3402):
        plan.relative(site,GRID,plan.grid)
    for rva in (0xd8df5,0xd8faf):
        plan.relative(rva+3,0x51890d0,plan.layers[0x51890d0])
    for rva in (0xe33bc,0xe3c02):
        plan.relative(rva+3,0x52c2550,plan.layers[0x52c2550])
    for site in (0x11418,0x1142c,0xe33e2,0xe33ee,0xe3ba6,0xe3bb2):
        plan.operand(site,799,width-1)
    for site in (0x11439,0xe33fb,0xe3bbf):
        plan.operand(site,800,width)
    plan.operand(0xe347b,STOCK.cells-1,world.cells-1)
    # Native neighbor-index table, eight packed-index deltas per y. The
    # dirty-region updater indexes it directly using image+RVA+32*y.
    # The builder consumes scratch only during reconstruction. Give the
    # neighbor table dedicated storage so save/load can rebuild both.
    neighbors = plan.grid+plan.size
    plan.size += 32*width
    plan.relative(0xd9111,MANAGER,neighbors)
    # The size-N brush enumerator reads neighbor offsets directly through
    # the manager pointer. Its visited and terrain layers share that base.
    for site in (0xe344f,0xe350d):
        plan.relative(site,MANAGER,neighbors)
    for layer,sites in ((0x52c2550,(0xe3465,0xe34c4,0xe34d8)),(0x48f71b0,(0xe3489,))):
        for site in sites:
            plan.operand(site,layer-MANAGER,plan.layers[layer]-neighbors)
    plan.operand(0xe33ce,2*STOCK.cells,2*world.cells)

    # Tree placement checks the area around the trunk, allocates an organism,
    # and marks its footprint. The object pool keeps its original capacity.
    plant_sites = [
        (STOCK.width-1, width-1, (0x6e2dd,0x6e2e9,0xf3834,0xf3840)),
        (STOCK.width, width, (0x6e2f6,0xf384d)),
        (GRID+STOCK.mask, plan.grid+world.mask, (0x6e310,0xf385f)),
        (GRID+STOCK.rows+8, plan.grid+world.rows+8, (0x6e355,0xf38bc,0x1074b8,0x595a1)),
        (STOCK.cells-1, world.cells-1, (0xf391e,)),
        (2*STOCK.cells, 2*world.cells, (0xf3896,)),
        (MANAGER, neighbors, (0xf3957,)),
    ]
    for layer,sites in ((0x48f71b0,(0x6e374,0x6e3c6,0x6e481,0x6e497,0x595fd,0x5961c)),
                        (0x4ace010,(0x6e3ef,0x6e4ab))):
        plant_sites.append((layer-MANAGER,plan.layers[layer]-MANAGER,sites))
    for layer,sites in ((0x5225b10,(0xf38d0,0xf3929,0xf39dc)),
                        (0x52c2550,(0xf38e4,0xf3966,0xf39e9)),
                        (0x4ace010,(0xf3978,)),(0x48f71b0,(0xf39c6,)),(0x485a770,(0x1074ec,))):
        plant_sites.append((layer,plan.layers[layer],sites))
    for before,after,sites in plant_sites:
        for site in sites:
            plan.operand(site,before,after)
    plan.relative(0xf3883,0x52c2550,plan.layers[0x52c2550])
    # Both editor initialization and map-to-play reset the search generation.
    # Clear the matching visited layer or a reused generation can invalidate
    # a healthy tree when the loader checks the area around its trunk.
    for site in (0x5bd89,0x71728):
        plan.relative(site,0x52c2550,plan.layers[0x52c2550])
    for site in (0x5bda2,0x71741):
        plan.operand(site,2*STOCK.cells,2*world.cells)
    for start,end in [(0xd86f0,0xd90d0),(0xe3b90,0xe4307)]:
        for delta in range(0,32,4):
            old=MANAGER+delta
            for hit in re.finditer(re.escape(struct.pack("<i",old)),plan.text[start-plan.start:end-plan.start]):
                plan.operand(start+hit.start(),old,neighbors+delta)
    # Keep placement: stock editor trace, through validation, queued building
    # event, building allocation and footprint painting.
    keep_ranges=[(0x77e60,0x79aa9),(0x90cd0,0x92f31),(0x6d580,0x6dfeb),
                 (0x74da0,0x75773),(0xb47e0,0xb5688),(0xbb3d0,0xbba37),
                 (0x7b060,0x7b5c4),(0xeb9a0,0xec12c),(0xd0630,0xd097c),
                 (0x93750,0x93e18),(0x118ca0,0x118dee),(0x17fef0,0x18042a),
                 (0x1909a0,0x190b2b),(0x19a240,0x19a4fa),(0xde0c0,0xde69e),
                 (0x18be50,0x18bf18),(0x182470,0x182ade),(0x182b00,0x184fcc),
                 (0x53d00,0x54cb1),(0x57080,0x572a1),(0x51790,0x52266),
                 (0x52270,0x539ac),(0x5036a,0x504da),(0x50533,0x50616),
                 (0x696d0,0x69847),(0x628f0,0x62aa8),(0x61fc0,0x6223d),(0x79ab0,0x79b83)]
    # The AI validates a candidate castle site against the live layout layer.
    for field in (0x53d84,0x53f61,0x5402c,0x54074,0x541bd,0x54247,0x542cb,0x54357):
        plan.relative(field,0x5cdae6f,plan.layers[0x5cdae70]-1)
    plan.relative(0x543cc,0x5cdae71,plan.layers[0x5cdae70]+1)
    for start,end in keep_ranges:
        rules = dict(values)
        # In these routines the engine header remains stock. Redirect only
        # array operands within the header, relative to its original address.
        rules[STOCK.rows+8]=plan.grid+world.rows+8-GRID
        rules[STOCK.reverse]=plan.grid+world.reverse-GRID
        region=plan.text[start-plan.start:end-plan.start]
        for old,new in rules.items():
            for hit in re.finditer(re.escape(struct.pack("<i",old)),region):
                plan.operand(start+hit.start(),old,new)
        # Match compare-immediate and imul-immediate instructions specifically.
        for pattern,old,new in [(rb"(?:\x3d|\x81[\xf8-\xff])\x1f\x03\x00\x00",799,width-1),
                                (rb"\x69[\xc0-\xff]\x20\x03\x00\x00",800,width)]:
            for hit in re.finditer(pattern,region):
                plan.operand(start+hit.end()-4,old,new)
    plan.operand(0x93799,STOCK.mask,plan.grid+world.mask-GRID)
    plan.relative(0x118ce9,GRID+STOCK.rows+8,plan.grid+world.rows+8)
    plan.operand(0x18031c,799,width-1)
    plan.operand(0x1824e4,799,width-1)
    plan.operand(0x182b6c,799,width-1)
    for site in (0xde19e,0x1802e0,0x1824c5,0x182dbd):
        plan.operand(site,STOCK.cells-1,world.cells-1)

    # Skirmish startup scans resources on a coarse grid: each 48-byte record
    # represents a 5x5 tile region, and the two flood queues store x and y.
    # Keep original per-seat results and generation counter in the AI object.
    coarse=width//5
    owner=0x34a9f70
    cells=coarse*coarse
    # The generation mark uses the expression 48*(index+constant); keep
    # its displacement from the retained owner divisible by 48.
    records=plan.grid+plan.size
    records += (owner-records)%48
    queues=records+48*cells
    plan.size=queues+8*cells-plan.grid
    coarse_rules={0x1e81:(records-owner)//48,0x6400:cells,
                  0x18783c:queues-owner,0x1a083c:queues+4*cells-owner}
    for delta in range(48):
        coarse_rules[0x5b830+delta]=records-owner+delta
    coarse_rules[0x5b818]=records-owner-24
    for start,end in [(0x55fe0,0x565fe), (0x575b0,0x57b7d), (0x57b80,0x58f89)]:
        region=plan.text[start-plan.start:end-plan.start]
        for old,new in coarse_rules.items():
            for hit in re.finditer(re.escape(struct.pack("<i",old)),region):
                plan.operand(start+hit.start(),old,new)
    # The castle planners use the same coarse records and flood queues.
    start,end=0x57b80,0x58f89
    region=plan.text[start-plan.start:end-plan.start]
    for hit in re.finditer(rb"[\x48\x49]\xc1[\xe0-\xe7]\x05",region):
        site=start+hit.start()
        old=struct.unpack_from("<i",plan.text,site-plan.start)[0]
        plan.operand(site,old,old+(shift_delta<<24))
    for hit in re.finditer(rb"\x81[\xf8-\xff]\x9f\x00\x00\x00",region):
        plan.operand(start+hit.end()-4,159,coarse-1)
    # The second flood is used by the AI placement search on ordinary ticks.
    for site in (0x577f9,0x57805):
        plan.operand(site,158,coarse-2)
    plan.operand(0x579d2,-160,-coarse)
    for site in (0x561d9,0x561e6,0x56390,0x5639d):
        plan.operand(site+3,159,coarse-1)
    for site in (0x5612a,0x5618d,0x56204,0x563bb,0x57723,0x57782,0x57824,0x57920,0x579cb,0x57b1b):
        before=struct.unpack_from("<i",plan.text,site-plan.start)[0]
        # shl r64,5 -> shl r64,6: five times x shifted by six is 320*x.
        plan.operand(site,before,before+(shift_delta<<24))
    # Build coarse resource records from the live tile layers at startup and
    # on the stock update path. 48 bytes per record, ordered x-major.
    for start,end in [(0x50720,0x50d80),(0x516b0,0x516cb)]:
        region=plan.text[start-plan.start:end-plan.start]
        rules=dict(values)
        for delta in range(48):
            rules[0x5b830+delta]=records-owner+delta
        for old,new in rules.items():
            for hit in re.finditer(re.escape(struct.pack("<i",old)),region):
                plan.operand(start+hit.start(),old,new)
    for field in (0x50750,0x50764,0x507a7,0x507b4):
        plan.operand(field,160,coarse)
    for field in (0x5077a,0x507ea):
        plan.operand(field,160*48,coarse*48)
    for field in (0x508a3,0x508ae):
        plan.operand(field,157,coarse-3)
    for field in (0x50abb,0x50d51):
        plan.operand(field,STOCK.cells,world.cells)
    plan.operand(0x516c2,160*160*48,coarse*coarse*48)
    for field in (0x508be,0x508ef,0x5091e,0x509ee,0x50a6b,0x50b27,0x50c02,
                  0x50c73,0x50c9f,0x50d07,0x50d28,0x83bcf):
        before=struct.unpack_from("<i",plan.text,field-plan.start)[0]
        plan.operand(field,before,before+(shift_delta<<24))
    for field,stock in ((0x50837,0x48f71b0),(0x50844,0x4a312b0),(0x50acd,0x4e79d90)):
        plan.relative(field,stock,plan.layers[stock])
    surface=0x4a312b0
    for field,other in [(0x50916,0x4e2b870),(0x50975,0x5cdae70)]:
        plan.operand(field,other-surface,plan.layers[other]-plan.layers[surface])
    plan.relative(0x572d7,0x50ec690,plan.layers[0x50ec690])
    plan.relative(0x572de,0x50ec690+2*STOCK.cells,plan.layers[0x50ec690]+2*world.cells)
    # Debug export must inspect the same coarse records consumed by the lord AI.
    region=plan.text[0x83be4-plan.start:0x83c6f-plan.start]
    for delta in range(48):
        old=owner+0x5b830+delta
        for hit in re.finditer(re.escape(struct.pack("<i",old)),region):
            plan.operand(0x83be4+hit.start(),old,records+delta)
    plan.write(output)
    return plan
