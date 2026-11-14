"""DE 2.8.2 tile fields used by editor wall drags, AIV walls and gate placement."""
from wide_runtime import GRID, MANAGER, STOCK


# Each group identifies an original four-byte operand and its validated sites.
# Layer displacements use the stock manager, which also owns non-tile fields.
LAYER_SITES = {
    0x42d8b30: (0x770a5,),
    0x48f71b0: (
        0x5ce54, 0x5d0c5, 0x6cbcd, 0x6cbf3, 0x6cc09, 0x6cc26, 0x6cc3c, 0x6cc5b,
        0x6cc7a, 0x6cc99, 0x6ccb8, 0x6cccb, 0x6ccdb, 0x6cce9, 0x6ccf8, 0x6cd33,
        0x6f3c3, 0x6f3d7, 0x6f3f6, 0x6f40a, 0x73f83, 0x7418c, 0x7434c, 0x76fb3,
        0x77092, 0x77d3a, 0x77e00, 0x7a56b, 0x7a8fa,
    ),
    0x4a7faf0: (0x73f96, 0x741c0, 0x74380, 0x76fdd, 0x770ca,),
    0x4ace010: (0x6cd07, 0x6f6cc, 0x7a5e2,),
    0x4b6aa50: (0x5cfbb, 0x73f8f, 0x741b1, 0x74371, 0x76fcf, 0x77d73, 0x7a5ca,),
    0x4c07490: (0x741b9, 0x74379, 0x76fd6, 0x770b4,),
    0x4c559b0: (0x6f56d, 0x77df4, 0x7a63c,),
    0x4ddd350: (
        0x6cb90, 0x6cba7, 0x6cbbb, 0x6cbd8, 0x6cc14, 0x6cc47, 0x6cc66, 0x6cc85,
        0x6cca4, 0x6ccc3, 0x6ccf0, 0x6f46c, 0x6f493, 0x6f4a7, 0x6f4ee, 0x6f51e,
        0x6f539, 0x6f6ba, 0x73f7c, 0x74185, 0x74345, 0x76fac, 0x7709e, 0x77d5a,
    ),
    0x4e2b870: (0x6cb89, 0x6f464, 0x77d53,),
    0x4e79d90: (
        0x6cd3e, 0x6cd49, 0x6f733, 0x6f73e, 0x74197, 0x741a0, 0x74357, 0x74360,
        0x76fbe, 0x76fc7, 0x770ac, 0x770c3,
    ),
    0x4f64cf0: (
        0x6cf3d, 0x6cfa5, 0x6d019, 0x6d02d, 0x6d040, 0x6d05e, 0x6d07a, 0x741a8,
        0x74368,
    ),
    0x5001730: (0x6cb97, 0x6f422, 0x6f454, 0x6f474, 0x77d48,),
}


def bind_wall_placement(plan):
    """Apply the 1600 wall rules to an existing geometry and movement plan."""
    world = plan.world
    if world.width != 1600:
        raise ValueError("Wall placement is verified for 1600-wide worlds.")
    for layer, sites in LAYER_SITES.items():
        for site in sites:
            plan.operand(site, layer - MANAGER, plan.layers[layer] - MANAGER)
    # The AIV decoder reads mask+1 on the second tile of its unrolled scan.
    plan.operand(0x545dd, GRID + STOCK.mask + 1, plan.grid + world.mask + 1)
    plan.operand(0x5ce33, STOCK.mask, plan.grid + world.mask - GRID)
    plan.operand(0x6f637, 0x4ddd350, plan.layers[0x4ddd350])
    rows = plan.grid + world.rows + 8
    for site in (0x74148, 0x74308):
        plan.relative(site, GRID + STOCK.rows + 8, rows)
    for site in (0x5ce44, 0x5cfa6, 0x76f8e, 0x7707a):
        plan.operand(site, STOCK.rows + 8, rows - GRID)
    for site in (0x6cb75, 0x6cf30, 0x6cf91, 0x6cffb, 0x6f355, 0x6f628,
                 0x72655, 0x73f46, 0x77d2c, 0x7a4b8, 0x7a8f3):
        plan.operand(site, GRID + STOCK.rows + 8, rows)
    for site in (0x7a458, 0x7a491):
        plan.operand(site, GRID + STOCK.mask, plan.grid + world.mask)
    for site in (0x5ce0a, 0x5ce16, 0x7a42a, 0x7a436, 0x7a465, 0x7a472):
        plan.operand(site, STOCK.width - 1, world.width - 1)
    for site in (0x5ce26, 0x7a443, 0x7a47f):
        plan.operand(site, STOCK.width, world.width)
