"""Deterministic rules prototype for a standalone Outposts and Roads adapter."""

from dataclasses import dataclass
from hashlib import sha256
import json


Tile = tuple[int, int]
UnitIdentity = tuple[int, int]  # Seat and match-stable native unit identity.
STATE_VERSION = 1


@dataclass(frozen=True)
class Site:
    key: str
    anchor_tile: Tile
    anchor_footprint: frozenset[Tile]
    district: frozenset[Tile]


@dataclass(frozen=True)
class Anchor:
    building_id: int
    seat: int


@dataclass(frozen=True)
class Layout:
    sites: tuple[Site, ...]
    protected: frozenset[Tile]  # Starting castles and resource cores.
    road_tiles: frozenset[Tile]  # Frozen eligible dry lanes, including work access.
    trail_threshold: int

    def __post_init__(self) -> None:
        if self.trail_threshold < 1 or self.protected & self.road_tiles:
            raise ValueError("Road tiles and threshold must respect the layout")
        used_keys = set()
        used_tiles = set(self.protected)
        for site in self.sites:
            if site.key in used_keys or site.district & used_tiles:
                raise ValueError("Sites must be distinct and outside protected ground")
            if site.anchor_tile not in site.anchor_footprint or not site.anchor_footprint <= site.district:
                raise ValueError("An anchor footprint must fit within its site")
            if site.anchor_footprint & self.road_tiles:
                raise ValueError("An anchor cannot block the road")
            used_keys.add(site.key)
            used_tiles.update(site.district)

    def fingerprint(self) -> str:
        value = [
            [[s.key, s.anchor_tile, sorted(s.anchor_footprint), sorted(s.district)]
             for s in sorted(self.sites, key=lambda site: site.key)],
            sorted(self.protected),
            sorted(self.road_tiles),
            self.trail_threshold,
        ]
        return sha256(json.dumps(value, separators=(",", ":")).encode()).hexdigest()


class Rules:
    def __init__(self, layout: Layout) -> None:
        self.layout = layout
        self._sites = {site.key: site for site in layout.sites}
        self._anchors: dict[str, Anchor] = {}
        self._traffic: dict[Tile, int] = {}
        self._built_roads: set[Tile] = set()
        self._previous: dict[UnitIdentity, Tile] = {}
        self._sample_tick = -1

    def owner(self, site: str) -> int | None:
        anchor = self._anchors.get(site)
        return anchor.seat if anchor else None

    def can_found(self, site: str, seat: int, nearby_seats: frozenset[int]) -> bool:
        return (
            site in self._sites
            and seat > 0
            and self.owner(site) is None
            and nearby_seats == {seat}
        )

    def confirm_anchor(self, site: str, seat: int, tile: Tile, building_id: int) -> bool:
        """Record a previously authorized foundation after native paid readback."""
        spec = self._sites[site]
        if (tile != spec.anchor_tile or seat <= 0 or building_id <= 0
                or self.owner(site) is not None
                or any(a.building_id == building_id for a in self._anchors.values())):
            return False
        self._anchors[site] = Anchor(building_id, seat)
        return True

    def reconcile_anchors(self, live_towers: dict[int, tuple[int, Tile]]) -> None:
        """Use a complete read of live eligible towers, their seats and origins."""
        self._anchors = {
            site: anchor for site, anchor in self._anchors.items()
            if live_towers.get(anchor.building_id) == (anchor.seat, self._sites[site].anchor_tile)
        }

    def allows_build(self, site: str, seat: int, footprint: frozenset[Tile]) -> bool:
        """Check district rules before native placement checks and payment."""
        return (
            self.owner(site) == seat
            and bool(footprint)
            and footprint <= self._sites[site].district
            and self.layout.road_tiles.isdisjoint(footprint)
            and self._sites[site].anchor_footprint.isdisjoint(footprint)
        )

    def allows_road(self, site: str, seat: int, tile: Tile) -> bool:
        return (
            self.owner(site) == seat
            and tile in self.layout.road_tiles
            and tile in self._sites[site].district
            and tile not in self._built_roads
        )

    def confirm_paid_road(self, site: str, seat: int, tile: Tile) -> bool:
        """Record an authorized road purchase after adapter payment confirmation."""
        if not self.allows_road(site, seat, tile):
            return False
        self._built_roads.add(tile)
        return True

    def sample_traffic(self, tick: int, units: dict[UnitIdentity, Tile]) -> None:
        """Count arrivals by observed workers/haulers at a completed native tick."""
        if tick <= self._sample_tick:
            raise ValueError("Traffic samples must advance the simulation clock")
        occupied = {}
        for identity, tile in units.items():
            if tile not in self.layout.road_tiles:
                continue
            occupied[identity] = tile
            if self._previous.get(identity) != tile:
                self._traffic[tile] = min(
                    self._traffic.get(tile, 0) + 1, self.layout.trail_threshold
                )
        self._previous = occupied
        self._sample_tick = tick

    def road_at(self, tile: Tile) -> str | None:
        if tile in self._built_roads:
            return "built"
        if self._traffic.get(tile, 0) >= self.layout.trail_threshold:
            return "trail"
        return None

    def snapshot(self) -> str:
        state = {
            "version": STATE_VERSION,
            "layout": self.layout.fingerprint(),
            "anchors": [[site, anchor.building_id, anchor.seat]
                        for site, anchor in sorted(self._anchors.items())],
            "traffic": sorted(self._traffic.items()),
            "built_roads": sorted(self._built_roads),
            "previous": sorted(self._previous.items()),
            "sample_tick": self._sample_tick,
        }
        return json.dumps(state, sort_keys=True, separators=(",", ":"))

    @classmethod
    def restore(cls, layout: Layout, snapshot: str) -> "Rules":
        """Read a matching checkpoint produced by this prototype."""
        state = json.loads(snapshot)
        if state["version"] != STATE_VERSION or state["layout"] != layout.fingerprint():
            raise ValueError("Checkpoint uses a different rules version or layout")
        rules = cls(layout)
        rules._anchors = {k: Anchor(building_id, seat)
                          for k, building_id, seat in state["anchors"]}
        rules._traffic = {tuple(tile): count for tile, count in state["traffic"]}
        rules._built_roads = {tuple(tile) for tile in state["built_roads"]}
        rules._previous = {tuple(unit): tuple(tile) for unit, tile in state["previous"]}
        rules._sample_tick = state["sample_tick"]
        return rules
