"""World lookups used by the DE 2.8.2 mouse cursor and formation order."""
from wide_runtime import GRID, MANAGER, STOCK


def bind_ground_order(plan, queue, path_context):
    world = plan.world
    width = world.width
    rows = plan.grid + world.rows + 8
    reverse = plan.grid + world.reverse
    # The cursor owner remains the stock object. Its result fields are read
    # directly by RunTick. Only its per-tile arrays move to the wide world.
    flags = 0x48f71b0
    building = 0x4b6aa50
    component = 0x50ec690
    layers = plan.layers
    sites = [
        (GRID + STOCK.rows + 8, rows, (0x45a2a, 0x195f86, 0x1960b9, 0x11b603, 0x11b625, 0x11c0b3)),
        (GRID + STOCK.reverse, reverse, (0x195f7a, 0x11c09c)),
        (STOCK.rows + 8, rows - GRID, (0x45b74, 0x8f231)),
        (STOCK.reverse, reverse - GRID, (0x45a8a, 0x45b5f, 0x8f225)),
        (flags - MANAGER, layers[flags] - MANAGER,
         (0x45a42, 0x45a71, 0x45aa9, 0x45ac6, 0x45b1e, 0x45b36, 0x45b94, 0x45ba2,
          0x45bf9, 0x45c53, 0x8f115, 0x8f157)),
        (building - MANAGER, layers[building] - MANAGER, (0x45a5b, 0x45ae0, 0x45c2f, 0x8f2ba)),
        (component - MANAGER, layers[component] - MANAGER, (0x45a67, 0x8f11d, 0x8f163)),
        (0x4c07490 - MANAGER, layers[0x4c07490] - MANAGER, (0x45c3e,)),
        (flags, layers[flags], (0x195ec5, 0x195f04, 0x11b643, 0x11b868, 0x11c089)),
        (component, layers[component], (0x195ecd, 0x195f11, 0x11b61d, 0x11b633)),

        # Formation validation checks the world limits, diamond mask and
        # generation of the group search at each selected soldier's tile.
        (STOCK.width - 1, width - 1, (0x11b576, 0x11b582)),
        (STOCK.width, width, (0x11b58f,)),
        (GRID + STOCK.mask, plan.grid + world.mask, (0x11b5a1,)),
        (STOCK.cells, world.cells, (0x11b93c, 0x11b99a, 0x11b9b9)),
        (0x52c2550, layers[0x52c2550], (0x1247bd,)),

        # The three formation position pickers consume the same search queue
        # as the pathfinder. Its first half holds packed tiles, followed by
        # their y coordinates. One instruction indexes the tile queue in ints.
        (0x155f6c, queue - path_context, (0xe1d59, 0xe1e40, 0xe0999, 0xe0a99, 0xe0aed, 0xe0bed)),
        (0x557db, (queue - path_context) // 4, (0xe1d73, 0xe09b3, 0xe0b05)),
        (0x28f3ec, queue + 4 * world.cells - path_context, (0xe1e38, 0xe0a91, 0xe0be5)),
        (0x52c2550, layers[0x52c2550], (0xe1d7b, 0xe1e0b, 0xe09bb, 0xe0a59, 0xe0b0d, 0xe0bb1)),
        (0x5225b10, layers[0x5225b10], (0xe1d9c, 0xe09f0, 0xe0b40)),
        (GRID + STOCK.reverse, reverse, (0xe1da5, 0xe09e7, 0xe0b37)),
        (GRID + STOCK.rows + 8, rows, (0xe1dbf, 0xe1e5b, 0xe0a0d, 0xe0ab4, 0xe0b64, 0xe0c08)),
        (flags, layers[flags], (0xe09d6, 0xe0b26)),
    ]
    for before, after, fields in sites:
        for field in fields:
            plan.operand(field, before, after)
