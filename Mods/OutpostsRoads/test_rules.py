import json
import unittest

from rules import Layout, Rules, Site


SITE = Site(
    "ford", (20, 20), frozenset({(20, 20), (20, 21)}),
    frozenset((x, y) for x in range(17, 24) for y in range(17, 24)),
)
LANE = (19, 20)
ROAD = (19, 21)
HOME = (8, 8)
MINERAL = (24, 20)
LAYOUT = Layout((SITE,), frozenset({HOME, MINERAL}), frozenset({LANE, ROAD}), 3)


class ClaimTests(unittest.TestCase):
    def test_ordinary_builds_and_loss_of_rights(self):
        rules = Rules(LAYOUT)
        hovel = frozenset({(21, 20), (22, 20)})
        self.assertFalse(rules.can_found("ford", 1, frozenset({1, 2})))
        self.assertFalse(rules.can_found("ford", 1, frozenset()))
        self.assertTrue(rules.can_found("ford", 1, frozenset({1})))
        self.assertFalse(rules.allows_build("ford", 1, hovel))
        self.assertFalse(rules.confirm_anchor("ford", 1, LANE, 11))
        self.assertTrue(rules.confirm_anchor("ford", 1, SITE.anchor_tile, 11))
        self.assertTrue(rules.allows_build("ford", 1, hovel))
        self.assertFalse(rules.allows_build("ford", 2, hovel))
        for tile in [HOME, MINERAL, LANE, SITE.anchor_tile, (24, 21)]:
            self.assertFalse(rules.allows_build("ford", 1, hovel | {tile}))
        self.assertFalse(rules.allows_build("ford", 1, frozenset()))
        self.assertFalse(rules.can_found("ford", 2, frozenset({2})))
        rules.reconcile_anchors({11: (1, SITE.anchor_tile)})
        self.assertEqual(1, rules.owner("ford"))
        rules.reconcile_anchors({11: (2, SITE.anchor_tile)})
        self.assertIsNone(rules.owner("ford"))
        self.assertFalse(rules.allows_build("ford", 1, hovel))
        self.assertFalse(rules.allows_build("ford", 2, hovel))
        self.assertTrue(rules.can_found("ford", 2, frozenset({2})))
        self.assertTrue(rules.confirm_anchor("ford", 2, SITE.anchor_tile, 22))
        self.assertTrue(rules.allows_build("ford", 2, hovel))
        rules.reconcile_anchors({})
        self.assertIsNone(rules.owner("ford"))

        self.assertTrue(rules.confirm_anchor("ford", 1, SITE.anchor_tile, 11))
        rules.reconcile_anchors({11: (1, HOME)})
        self.assertIsNone(rules.owner("ford"))

    def test_layout_protects_home_and_resource_cells(self):
        with self.assertRaises(ValueError):
            Layout((SITE,), frozenset({SITE.anchor_tile}), frozenset({LANE}), 3)
        with self.assertRaises(ValueError):
            Layout((SITE,), frozenset({MINERAL}), frozenset({MINERAL}), 3)


class RoadTests(unittest.TestCase):
    def test_paid_road_is_immediate_and_persists_after_anchor_loss(self):
        rules = Rules(LAYOUT)
        self.assertIsNone(rules.road_at(ROAD))
        self.assertFalse(rules.allows_road("ford", 1, ROAD))
        rules.confirm_anchor("ford", 1, SITE.anchor_tile, 11)
        self.assertFalse(rules.allows_road("ford", 2, ROAD))
        self.assertTrue(rules.allows_road("ford", 1, ROAD))
        self.assertTrue(rules.confirm_paid_road("ford", 1, ROAD))
        self.assertFalse(rules.confirm_paid_road("ford", 1, ROAD))
        rules.reconcile_anchors({})
        self.assertFalse(rules.allows_road("ford", 1, LANE))
        self.assertEqual("built", rules.road_at(ROAD))

    def test_trails_count_arrivals_and_cap_state(self):
        rules = Rules(LAYOUT)
        worker = (1, 20)
        rules.sample_traffic(1, {worker: LANE})
        rules.sample_traffic(2, {worker: LANE})
        rules.sample_traffic(3, {worker: HOME, (1, 22): MINERAL})
        rules.sample_traffic(4, {worker: LANE})
        self.assertIsNone(rules.road_at(LANE))
        rules.sample_traffic(5, {worker: LANE, (1, 22): LANE})
        self.assertEqual("trail", rules.road_at(LANE))
        rules.sample_traffic(6, {(1, 100): LANE, (1, 101): HOME})
        self.assertEqual([[list(LANE), 3]], json.loads(rules.snapshot())["traffic"])
        self.assertEqual([[[1, 100], list(LANE)]], json.loads(rules.snapshot())["previous"])
        with self.assertRaises(ValueError):
            rules.sample_traffic(6, {})

    def test_restart_and_reordered_inputs_produce_same_checkpoint(self):
        original = Rules(LAYOUT)
        original.confirm_anchor("ford", 1, SITE.anchor_tile, 11)
        original.confirm_paid_road("ford", 1, ROAD)
        original.sample_traffic(8, {(1, 20): LANE, (2, 21): HOME})
        restored = Rules.restore(LAYOUT, original.snapshot())
        self.assertEqual(original.snapshot(), restored.snapshot())

        entries = [((2, 21), LANE), ((1, 20), LANE), ((1, 30), ROAD)]
        original.sample_traffic(9, dict(entries))
        restored.sample_traffic(9, dict(reversed(entries)))
        self.assertEqual(original.snapshot(), restored.snapshot())
        self.assertIsNone(restored.road_at(LANE))
        restored.sample_traffic(10, {(1, 31): LANE})
        self.assertEqual("trail", restored.road_at(LANE))
        self.assertEqual("built", restored.road_at(ROAD))
        with self.assertRaises(ValueError):
            Rules.restore(Layout((SITE,), LAYOUT.protected, LAYOUT.road_tiles, 4),
                          original.snapshot())


if __name__ == "__main__":
    unittest.main()
