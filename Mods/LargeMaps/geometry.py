"""Run the DE 2.8.2 native diamond-grid routines on private storage (64-bit Windows)."""
import ctypes as C
import hashlib
from pathlib import Path
import struct
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from Shared.game import NATIVE_SHA256


class Layout:
    def __init__(self, width):
        self.width = width
        self.half = width // 2
        self.cells = self.half * (width + 2)
        # The 0xe4 byte header is followed by the square occupancy mask, a
        # packed-index -> row table, four rotation tables and 12-byte row records.
        self.mask = 0xe4
        self.reverse = self.mask + width ** 2
        self.rotations = self.reverse + 2 * self.cells
        self.rows = self.rotations + 4 * (4 * self.cells + 16)
        self.end = self.rows + 12 * (width + 1)


def patch_geometry_operands(width, old, new, operand, border_offset):
    # Each address below is an instruction operand, relative to the stock
    # module. Keep this list explicit: e.g. some 1600 constants mean 2*800.
    for before, after, locations in [
        (4*800**2, 4*width**2, [0x4bc42]),
        (399, new.half-1, [0x4bc57]), (400, new.half, [0x4bc64]),
        (798, width-2, [0x4bc73,0x59afc]), (799, width-1, [0x4bf27]),
        (800, width, [0x4bccf,0x4bcdb,0x4bd46,0x4bd56,0x4bde2,0x4bf12,
                      0x4bf9c,0x4bff9,0x4c019,0x4c029,0x4c059,0x4c09c,
                      0x4c0de,0x4c0f5,0x4c127,0x4c163,0x4c16c,0x59af2,0x501c5,0x50206]),
        (-800, -width, [0x4bdd7,0x4be29,0x4be77,0x4bebc,0x4befe,0x4bf4c,0x4bfb2]),
        (1600, 2*width, [0x4bde9,0x4bed5,0x4bfb9,0x4c0b5]),
        (801, width+1, [0x4bdf0,0x4bedc,0x4bfc0,0x4c0bc]),
        (3204, 4*(width+1), [0x4bdfa,0x4bee6,0x4bfca,0x4c0c6]),
        (320000, width*new.half, [0x4bcf2,0x4bf6b]),
        (319200, width*(new.half-1), [0x4bd5e]),
        (639200, width*(width-1), [0x4be48]),
        (old.rotations//4, new.rotations//4, [0x4c072,0x4c108]),
        (old.reverse, new.reverse, [0x501e3]),
        (old.rows+4, new.rows+4, [0x4bc5e]),
        (old.rows+8, new.rows+8, [0x501a0]),
        (old.rows+12*400+4, new.rows+12*new.half+4, [0x4bce2]),
        # Border flag offsets are relative to the terrain manager argument.
        (0x898400, border_offset, [0x59aa3,0x59abf,0x59ae4,0x59b03,0x59b1b,0x59b35]),
        (0x8983fc, border_offset-4, [0x59acb,0x59b27]),
    ]:
        for site in locations:
            operand(site, before, after)
    for delta, sites in [(0,[0x4bd8b,0x4be42,0x4be85,0x4bf22,0x4bf65,0x4c022]),
                         (8,[0x4bd92]), (16,[0x4bd99]), (24,[0x4bda0]), (32,[0x4bd71])]:
        for site in sites:
            operand(site, old.rotations+delta, new.rotations+delta)
    for delta, site in [(4,0x4bd6a),(0,0x4bd79),(8,0x4bd81)]:
        operand(site, old.rows+800*12+delta, new.rows+width*12+delta)


def run(native, width):
    if width not in (800, 1600, 3200) or C.sizeof(C.c_void_p) != 8:
        raise ValueError("Expected 64-bit Python and width 800, 1600 or 3200")
    if hashlib.sha256(native.read_bytes()).hexdigest() != NATIVE_SHA256:
        raise ValueError("Unexpected native DLL version")
    dll = C.WinDLL(str(native.resolve()))
    old, new = Layout(800), Layout(width)
    kernel = C.WinDLL("kernel32", use_last_error=True)
    kernel.VirtualAlloc.argtypes = [C.c_void_p, C.c_size_t, C.c_uint, C.c_uint]
    kernel.VirtualAlloc.restype = C.c_void_p
    kernel.VirtualProtect.argtypes = [C.c_void_p, C.c_size_t, C.c_uint, C.POINTER(C.c_uint)]
    kernel.FlushInstructionCache.argtypes = [C.c_void_p, C.c_void_p, C.c_size_t]
    kernel.VirtualFree.argtypes = [C.c_void_p, C.c_size_t, C.c_uint]

    # Only the first page will become executable. The remaining storage is
    # private to this child. The installed DLL's code and globals are untouched.
    page = 4096
    scratch_bytes = 4 * width ** 2
    reserve = page + scratch_bytes + 4 * new.cells + new.end
    print(f"Isolated coordinate tables, scratch and border flags: {reserve:,} bytes", flush=True)
    image = kernel.VirtualAlloc(None, reserve, 0x3000, 0x04)
    if not image:
        raise C.WinError(C.get_last_error())
    try:
        scratch = image + page
        flags = scratch + scratch_bytes
        grid = flags + 4 * new.cells
        # Copies of the geometry builder, terrain border initializer and reverse
        # lookup builder. Use original machine code except at audited operands.
        functions = [(0x4bc10, 0x4c192, 0), (0x59a90, 0x59b47, 0x600),
                     (0x50190, 0x50217, 0x700)]
        for start, end, offset in functions:
            C.memmove(image + offset, dll._handle + start, end - start)

        def operand(rva, previous, value):
            for start, end, offset in functions:
                if start <= rva <= end - 4:
                    address = image + offset + rva - start
                    field = C.c_int32.from_address(address)
                    if field.value != previous or not -(2**31) <= value < 2**31:
                        raise ValueError(f"Unexpected operand at RVA {rva:#x}")
                    field.value = value
                    return
            raise ValueError(f"Operand outside copied code: {rva:#x}")

        def relative(rva, original_target, target, function, offset):
            operand(rva, original_target - (rva + 4),
                    target - (image + offset + rva + 4 - function))

        # Redirect the square index scratchpad and its end pointer. The builder
        # calls memset once. A local tail jump reaches the original CRT routine.
        relative(0x4bc37, 0x42d910, scratch, 0x4bc10, 0)
        relative(0x4c13b, 0x69e910, scratch + scratch_bytes, 0x4bc10, 0)
        thunk = image + 0x800
        C.memmove(thunk, b'\x48\xb8' + struct.pack('<Q', dll._handle + 0x1a8d20) + b'\xff\xe0', 12)
        relative(0x4bc51, 0x1a8d20, thunk, 0x4bc10, 0)
        relative(0x501b1, 0x48f71b0, flags, 0x50190, 0x700)

        patch_geometry_operands(width, old, new, operand, 0)

        previous = C.c_uint()
        if not kernel.VirtualProtect(image, page, 0x20, C.byref(previous)):
            raise C.WinError(C.get_last_error())
        if not kernel.FlushInstructionCache(-1, image, page):
            raise C.WinError(C.get_last_error())
        call = C.WINFUNCTYPE(None, C.c_void_p)
        call(image)(grid)
        call(image+0x600)(flags)
        call(image+0x700)(grid)
        validate(new, grid, scratch, flags)
    finally:
        kernel.VirtualFree(image, 0, 0x8000)


def validate(layout, grid, scratch, flags):
    w = layout.width
    square = (C.c_int32 * (w*w)).from_address(scratch)
    rows = (C.c_int32 * (3*(w+1))).from_address(grid+layout.rows)
    reverse = (C.c_int16 * layout.cells).from_address(grid+layout.reverse)
    border = (C.c_uint32 * layout.cells).from_address(flags)
    mask = (C.c_ubyte * (w*w)).from_address(grid+layout.mask)
    packed = 0
    for y in range(w):
        length = 2 * min(y+1, w-y)
        left = (w-length)//2
        if list(rows[3*y:3*y+3]) != [left, packed, packed-left]:
            raise ValueError(f"Incorrect native row record at y={y}")
        for x in range(w):
            inside = left <= x < left+length
            idx = packed+x-left if inside else 0
            live = inside and idx != 0 and not (border[idx] & 0x30)
            if square[y*w+x] != idx or mask[y*w+x] != int(live):
                raise ValueError(f"Incorrect native tile at ({x},{y})")
            if inside and idx and reverse[idx] != y:
                raise ValueError(f"Incorrect reverse mapping for index {idx}")
        packed += length
    if packed != layout.cells or rows[w*3+1] != packed:
        raise ValueError("Diamond tile count mismatch")
    # Every camera orientation must visit every packed tile exactly once.
    # The third and fourth traversals are the reverse of the first and second.
    rotations = (C.c_int32 * (4*packed)).from_address(grid + layout.rotations + 8*4)
    for orientation in range(4):
        seen = bytearray(packed)
        start = orientation*packed
        for offset in range(packed):
            idx = rotations[start+offset]
            if not 0 <= idx < packed or seen[idx]:
                raise ValueError(f"Invalid rotation {orientation} at offset {offset}")
            seen[idx] = 1
            if orientation >= 2 and idx != rotations[(orientation-1)*packed-1-offset]:
                raise ValueError(f"Opposite rotation disagrees at offset {offset}")
    print(f"{w} x {w}: verified {packed:,} packed positions against native forward and reverse lookup tables.")
    print("  All four rotation tables cover the entire diamond exactly once.")
    for x,y in [(w//2,w//2), (w-4,w//2), (w//2,w-4)]:
        idx = square[y*w+x]
        if not mask[y*w+x]:
            raise ValueError(f"Expected interior tile at ({x},{y})")
        print(f"  Interior tile ({x},{y}) -> index {idx:,} -> row {reverse[idx]}")


if __name__ == "__main__":
    run(Path(sys.argv[1]), int(sys.argv[2]))
