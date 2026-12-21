"""Staged Sep-CMA-ES trainer, reference scorer, and C# exporter for FrontierRecruitPolicy.

Implements Option A (0ad1d913) over diagnostic Frontier snapshot sweeps (f0942a88):
  Stage 1 (Probe)   : baseline + initial prior on screen saves
  Stage 2 (Screen)  : Sep-CMA-ES (pop=12, 7-10 gens) on 2 screen saves
  Stage 3 (Confirm) : top 16-24 screen candidates on 6 train saves
  Stage 4 (Held-out): paired baseline vs best candidate on 6 train + 4 unseen saves

Enforces a hard <= 550 total launch budget and deterministic checkpoint/resume on D:.
"""
import argparse
from dataclasses import dataclass
import hashlib
import json
import math
import os
from pathlib import Path
import random
import re
import statistics
import struct
import sys

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from Tools.FrontierSnapshots import snapshot


ACTION_NAMES = (
    "Hold",
    "Crossbowman",
    "Archer",
    "Bow",
    "Sling",
    "Horse",
    "Sword",
    "CamelLancer",
    "BedouinSkirmisher",
    "Sapper",
    "BedouinDemolisher",
    "Assassin",
)
ACTION_COUNT = len(ACTION_NAMES)
FEATURE_COUNT = 18
CURVES_PER_ACTION = 3
GLOBAL_WEIGHT_OFFSET = ACTION_COUNT + ACTION_COUNT * CURVES_PER_ACTION  # 48
GLOBAL_WEIGHT_COUNT = 8
LEGACY_WEIGHT_COUNT = 52
WEIGHT_COUNT = GLOBAL_WEIGHT_OFFSET + GLOBAL_WEIGHT_COUNT  # 56
assert WEIGHT_COUNT == snapshot.POLICY_WEIGHT_COUNT

WEIGHT_SPECIALTY_SCALE_INDEX = 48
WEIGHT_FOCUS_SCALE_INDEX = 49
WEIGHT_COST_SCALE_INDEX = 50
WEIGHT_THREAT_SCALE_INDEX = 51
WEIGHT_RESERVE_SCALE_INDEX = 52
WEIGHT_SIEGE_RESERVE_BIAS_INDEX = 53
WEIGHT_TOWER_GARRISON_URGENCY_INDEX = 54
WEIGHT_MELEE_SCREEN_URGENCY_INDEX = 55

HORSE_CAP_CAVALRY = 40
HORSE_CAP_OTHER = 18
SAPPER_CAP = 42
DEMOLISHER_CAP = 12
ASSASSIN_CAP = 12

SPECIALTIES = ("General", "Armour", "Cavalry", "Siege", "Food")
FOCUSES = ("balanced", "economy", "fortify", "army", "siege", "mobile", "ranged", "heavy")

MAX_LAUNCH_BUDGET = 550
DEFAULT_POPSIZE = 12
DEFAULT_SCREEN_GENS = 8
DEFAULT_CONFIRM_TOP_K = 20
DEFAULT_SIGMA = 0.35
DEFAULT_WEIGHT_BOUND = 5.0

_NOMINAL_COST_EFFICIENCY = (
    1.00,  # Hold (0g)
    0.80,  # Crossbowman (20g)
    0.88,  # Archer (12g)
    0.25,  # Bow (75g)
    0.88,  # Sling (12g)
    0.20,  # Horse (80g)
    0.20,  # Sword (80g)
    0.60,  # CamelLancer (40g)
    0.75,  # BedouinSkirmisher (25g)
    0.50,  # Sapper (50g)
    0.20,  # BedouinDemolisher (80g)
    0.40,  # Assassin (60g)
)

_DEFENSE_ROLE_TAG = (
    -1.0,  # Hold
     1.0,  # Crossbowman
     1.0,  # Archer
     1.0,  # Bow
     0.5,  # Sling
     0.1,  # Horse
     1.0,  # Sword
     0.5,  # CamelLancer
     0.5,  # BedouinSkirmisher
    -1.0,  # Sapper
    -1.0,  # BedouinDemolisher
    -1.0,  # Assassin
)

_TOWER_GARRISON_ROLE_TAG = (
    0.0,  # Hold
    1.0,  # Crossbowman
    1.0,  # Archer
    1.0,  # Bow
    0.0,  # Sling
    0.0,  # Horse
    0.0,  # Sword
    0.0,  # CamelLancer
    0.0,  # BedouinSkirmisher
    0.0,  # Sapper
    0.0,  # BedouinDemolisher
    0.0,  # Assassin
)

_MELEE_SCREEN_ROLE_TAG = (
    0.0,  # Hold
    0.0,  # Crossbowman
    0.0,  # Archer
    0.0,  # Bow
    0.0,  # Sling
    0.0,  # Horse
    1.0,  # Sword
    1.0,  # CamelLancer
    1.0,  # BedouinSkirmisher
    0.0,  # Sapper
    0.0,  # BedouinDemolisher
    1.0,  # Assassin
)

_CURVE_LABELS = (
    ("Hold.TreasuryTight", "Hold.CalmArmy", "Hold.SafeHome"),
    ("Crossbowman.StockedRanged", "Crossbowman.EnemyHeavy", "Crossbowman.RangedHeadroom"),
    ("Archer.StockedRanged", "Archer.TreasuryTight", "Archer.GuardDeficit"),
    ("Bow.FundsLevel", "Bow.RangedHeadroom", "Bow.HomeThreat"),
    ("Sling.TreasuryTightSq", "Sling.GuardDeficit", "Sling.LightEnemies"),
    ("Horse.FundsLevel", "Horse.MobileAndFood", "Horse.PostureAggression"),
    ("Sword.FundsLevel", "Sword.MeleeHeadroom", "Sword.EnemyHeavy"),
    ("CamelLancer.MobileHeadroom", "CamelLancer.EnemyHeavy", "CamelLancer.PostureAggression"),
    ("BedouinSkirmisher.TreasuryTight", "BedouinSkirmisher.EnemyRanged", "BedouinSkirmisher.RangedHeadroom"),
    ("Sapper.EnemyFortPressure", "Sapper.SiegeOpportunity", "Sapper.ArmyTempo"),
    ("BedouinDemolisher.EnemyFortPressureSq", "BedouinDemolisher.FundsLevel", "BedouinDemolisher.SiegeArmy"),
    ("Assassin.SiegeOpportunity", "Assassin.PostureAggression", "Assassin.FundsLevel"),
)

WEIGHT_LABELS = (
    tuple(f"Bias:{name}" for name in ACTION_NAMES)
    + tuple(label for triple in _CURVE_LABELS for label in triple)
    + (
        "Global:SpecialtyAffinityScale",
        "Global:FocusAffinityScale",
        "Global:CostEfficiencyScale",
        "Global:ThreatDefenseScale",
        "Global:ReserveScale",
        "Global:SiegeReserveBias",
        "Global:TowerGarrisonUrgency",
        "Global:MeleeScreenUrgency",
    )
)

_DEFAULT_WEIGHTS_RAW = [
    # [0..11] Action biases
    0.05, 0.55, 0.35, 0.30, 0.05, 0.25, 0.30, 0.28, 0.22, 0.10, 0.08, 0.15,
    # [12..47] Per-action curved consideration weights (3 per action)
    0.55, 0.70, 0.35,  # 0: Hold
    0.70, 0.55, 0.45,  # 1: Crossbowman
    0.55, 0.45, 0.50,  # 2: Archer
    0.45, 0.50, 0.55,  # 3: Bow
    0.50, 0.45, 0.30,  # 4: Sling
    0.50, 0.55, 0.55,  # 5: Horse
    0.45, 0.65, 0.55,  # 6: Sword
    0.50, 0.55, 0.45,  # 7: CamelLancer
    0.45, 0.55, 0.40,  # 8: BedouinSkirmisher
    0.65, 0.60, 0.45,  # 9: Sapper
    0.65, 0.45, 0.55,  # 10: BedouinDemolisher
    0.75, 0.55, 0.35,  # 11: Assassin
    # [48..55] Global scales, reserve modulation & urgency weights
    1.00, 1.00, 0.40, 0.65,
    0.00, 0.00, 0.40, 0.35,
]

_SPECIALTY_AFFINITY = {
    "General": {},
    "Armour": {1: 0.35, 6: 0.25, 7: 0.15, 4: -0.15},
    "Cavalry": {5: 0.40, 7: 0.25, 1: 0.15, 4: -0.10},
    "Siege": {9: 0.35, 10: 0.30, 1: 0.20, 6: 0.15},
    "Food": {3: 0.25, 2: 0.25, 8: 0.20, 0: 0.15},
}

_FOCUS_AFFINITY = {
    "balanced": {},
    "economy": {0: 0.45, 1: 0.20, 2: 0.20, 3: -0.15, 5: -0.20, 6: -0.20, 10: -0.30},
    "fortify": {1: 0.35, 2: 0.25, 3: 0.20, 6: 0.15, 8: 0.15, 9: -0.40, 10: -0.40, 11: -0.40},
    "army": {1: 0.25, 6: 0.25, 7: 0.20, 3: 0.15, 0: -0.25},
    "siege": {9: 0.40, 10: 0.35, 6: 0.15, 0: -0.20},
    "mobile": {5: 0.45, 7: 0.35, 0: -0.15},
    "ranged": {1: 0.35, 3: 0.35, 2: 0.25, 8: 0.20, 0: -0.15},
    "heavy": {6: 0.40, 7: 0.35, 1: 0.20, 4: -0.20, 0: -0.15},
}


class BudgetExceededError(ValueError):
    """Raised when a sweep would exceed the hard launch budget cap."""


# ---------------------------------------------------------------------------
# Reference Python implementation of FrontierRecruitPolicy (C# parity mirror)
# ---------------------------------------------------------------------------

def default_weights():
    return snapshot.canonicalize_policy_weights(list(_DEFAULT_WEIGHTS_RAW))


def canonicalize_weights(weights):
    return snapshot.canonicalize_policy_weights(list(weights))


def policy_weights_sha256(weights):
    return snapshot.policy_weights_sha256(list(weights))


def clamp(x, lo, hi):
    if x <= lo:
        return float(lo)
    if x >= hi:
        return float(hi)
    return float(x)


def clamp01(x):
    if x <= 0.0:
        return 0.0
    if x >= 1.0:
        return 1.0
    return float(x)


def compute_reserve_scale(weights):
    if weights is None:
        return 1.0
    w = canonicalize_weights(weights)
    return clamp(1.0 + 0.5 * math.tanh(w[WEIGHT_RESERVE_SCALE_INDEX]), 0.35, 1.40)


def compute_siege_reserve_bias(weights):
    if weights is None:
        return 1.0
    w = canonicalize_weights(weights)
    return clamp(1.0 + 0.5 * math.tanh(w[WEIGHT_SIEGE_RESERVE_BIAS_INDEX]), 0.0, 1.25)


def modulate_reserve(base_reserve, need_siege_reserve, food, weights):
    siege_add = 240 if need_siege_reserve else 0
    if weights is None:
        return int(base_reserve) + siege_add
    reserve_scale = compute_reserve_scale(weights)
    siege_bias = compute_siege_reserve_bias(weights)
    modulated = int(round(base_reserve * reserve_scale)) + (
        int(round(240.0 * siege_bias)) if need_siege_reserve else 0
    )
    floor = 150 if food < 20 else 35
    return floor if modulated < floor else modulated


def smoothstep(t):
    t = clamp01(t)
    return t * t * (3.0 - 2.0 * t)


def quadratic(t):
    t = clamp01(t)
    return t * t


def inverse_quadratic(t):
    t = clamp01(t)
    u = 1.0 - t
    return 1.0 - u * u


def compensate2(a, b):
    p = clamp01(a) * clamp01(b)
    return clamp01(p + (1.0 - p) * 0.5 * p)


def parse_focus(focus):
    if focus in FOCUSES:
        return focus
    return "balanced"


def parse_specialty(specialty):
    if isinstance(specialty, int):
        if 0 <= specialty < len(SPECIALTIES):
            return SPECIALTIES[specialty]
        return "General"
    if specialty in SPECIALTIES:
        return specialty
    return "General"


@dataclass(frozen=True)
class RecruitFeatures:
    funds_level: float
    food_security: float
    stocked_ranged: float
    treasury_tight: float
    guard_deficit: float
    army_size: float
    ranged_share: float
    melee_share: float
    mobile_share: float
    home_threat: float
    enemy_heavy_share: float
    enemy_ranged_share: float
    enemy_fort_pressure: float
    posture_aggression: float
    siege_opportunity: float
    match_tempo: float
    tower_garrison_deficit: float = 0.0
    heavy_screen_deficit: float = 0.0


def extract_features(
    *,
    funds,
    food,
    stocked_crossbow_pairs,
    stocked_bows,
    fighters,
    guard,
    shooters,
    melee,
    horses,
    camel_lancers,
    active_home_threat,
    enemy_count,
    heavy_enemies,
    ranged_enemies,
    enemy_siege_engines,
    enemy_forts,
    posture_aggression,
    focus,
    assassin_opening,
    peace_active,
    tick,
    tower_garrison_slots=0,
):
    focus_norm = parse_focus(focus)
    siege_opp = (
        1.0 if focus_norm == "siege"
        else (0.85 if assassin_opening else (0.5 if focus_norm == "army" else 0.0))
    )
    tower_garrison_deficit = (
        clamp01((tower_garrison_slots - shooters) / float(tower_garrison_slots))
        if tower_garrison_slots > 0
        else 0.0
    )
    heavy_screen_target = min(heavy_enemies, max(0, fighters) // 3)
    heavy_screen_deficit = (
        clamp01((heavy_screen_target - melee) / float(heavy_screen_target))
        if (heavy_enemies >= 6 and heavy_screen_target > 0 and melee < heavy_screen_target)
        else 0.0
    )
    return RecruitFeatures(
        funds_level=clamp01(funds / 400.0),
        food_security=clamp01(food / 80.0),
        stocked_ranged=clamp01((stocked_crossbow_pairs + stocked_bows * 0.5) / 8.0),
        treasury_tight=1.0 - clamp01(funds / 120.0),
        guard_deficit=clamp01((guard - shooters) / float(guard)) if guard > 0 else 0.0,
        army_size=clamp01(fighters / 80.0),
        ranged_share=clamp01(shooters / float(fighters)) if fighters > 0 else 0.0,
        melee_share=clamp01(melee / float(fighters)) if fighters > 0 else 0.0,
        mobile_share=clamp01((horses + camel_lancers) / float(fighters)) if fighters > 0 else 0.0,
        home_threat=clamp01(active_home_threat / 20.0),
        enemy_heavy_share=clamp01(heavy_enemies / float(enemy_count)) if enemy_count > 0 else 0.0,
        enemy_ranged_share=clamp01(ranged_enemies / float(enemy_count)) if enemy_count > 0 else 0.0,
        enemy_fort_pressure=clamp01((enemy_siege_engines * 2.0 + enemy_forts) / 10.0),
        posture_aggression=clamp01(posture_aggression),
        siege_opportunity=siege_opp,
        match_tempo=0.0 if peace_active else clamp01(tick / 60000.0),
        tower_garrison_deficit=tower_garrison_deficit,
        heavy_screen_deficit=heavy_screen_deficit,
    )


def build_legal_mask(
    *,
    funds,
    total_gold,
    paid_supply_reserve,
    shooters,
    guard,
    active_home_threat,
    has_crossbows,
    has_bows,
    has_mercenary_post,
    has_bedouin_stockade,
    allow_field_siege_prep,
    assassin_opening,
    specialty,
    horses,
    sapper_count,
    demolisher_count,
    assassin_count,
    cost_crossbow=20,
    cost_archer=12,
    cost_bow=75,
    cost_sling=12,
    cost_horse=80,
    cost_sword=80,
    cost_camel_lancer=40,
    cost_skirmisher=25,
    cost_sapper=50,
    cost_demolisher=80,
    cost_assassin=60,
):
    spec = parse_specialty(specialty)
    mask = 0
    if shooters >= guard and active_home_threat < 5:
        mask |= 1 << 0
    if has_crossbows and total_gold >= cost_crossbow and (paid_supply_reserve == 0 or funds >= cost_crossbow):
        mask |= 1 << 1
    if has_bows and funds >= cost_archer and total_gold >= cost_archer:
        mask |= 1 << 2
    if has_mercenary_post and funds >= cost_bow and total_gold >= cost_bow:
        mask |= 1 << 3
    if has_mercenary_post and funds >= cost_sling and total_gold >= cost_sling:
        mask |= 1 << 4
    horse_cap = HORSE_CAP_CAVALRY if spec == "Cavalry" else HORSE_CAP_OTHER
    if has_mercenary_post and funds >= cost_horse and total_gold >= cost_horse and horses < horse_cap:
        mask |= 1 << 5
    if has_mercenary_post and funds >= cost_sword and total_gold >= cost_sword:
        mask |= 1 << 6
    if has_bedouin_stockade and funds >= cost_camel_lancer and total_gold >= cost_camel_lancer:
        mask |= 1 << 7
    if has_bedouin_stockade and funds >= cost_skirmisher and total_gold >= cost_skirmisher:
        mask |= 1 << 8
    if (allow_field_siege_prep and has_bedouin_stockade and funds >= cost_sapper
            and total_gold >= cost_sapper and sapper_count < SAPPER_CAP):
        mask |= 1 << 9
    if (allow_field_siege_prep and has_bedouin_stockade and funds >= cost_demolisher
            and total_gold >= cost_demolisher and demolisher_count < DEMOLISHER_CAP):
        mask |= 1 << 10
    if (allow_field_siege_prep and assassin_opening and has_mercenary_post and funds >= cost_assassin
            and total_gold >= cost_assassin and assassin_count < ASSASSIN_CAP):
        mask |= 1 << 11
    if mask == 0:
        mask = 1 << 0
    return mask


def static_specialty_affinity(specialty, action):
    return _SPECIALTY_AFFINITY.get(parse_specialty(specialty), {}).get(action, 0.0)


def static_focus_affinity(focus, action):
    return _FOCUS_AFFINITY.get(parse_focus(focus), {}).get(action, 0.0)


def action_curves(action, f):
    if action == 0:
        return (
            smoothstep(f.treasury_tight),
            compensate2(1.0 - f.posture_aggression, smoothstep(f.army_size)),
            compensate2(inverse_quadratic(1.0 - f.home_threat), 1.0 - f.guard_deficit),
        )
    if action == 1:
        return (
            smoothstep(f.stocked_ranged),
            smoothstep(f.enemy_heavy_share),
            inverse_quadratic(1.0 - f.ranged_share),
        )
    if action == 2:
        return (
            smoothstep(f.stocked_ranged),
            smoothstep(f.treasury_tight),
            smoothstep(f.guard_deficit),
        )
    if action == 3:
        return (
            smoothstep(f.funds_level),
            inverse_quadratic(1.0 - f.ranged_share),
            smoothstep(f.home_threat),
        )
    if action == 4:
        return (
            quadratic(f.treasury_tight),
            smoothstep(f.guard_deficit),
            1.0 - smoothstep(f.enemy_heavy_share),
        )
    if action == 5:
        return (
            smoothstep(f.funds_level),
            compensate2(1.0 - f.mobile_share, f.food_security),
            smoothstep(f.posture_aggression),
        )
    if action == 6:
        return (
            smoothstep(f.funds_level),
            inverse_quadratic(1.0 - f.melee_share),
            smoothstep(f.enemy_heavy_share),
        )
    if action == 7:
        return (
            inverse_quadratic(1.0 - f.mobile_share),
            smoothstep(f.enemy_heavy_share),
            smoothstep(f.posture_aggression),
        )
    if action == 8:
        return (
            smoothstep(f.treasury_tight),
            smoothstep(f.enemy_ranged_share),
            inverse_quadratic(1.0 - f.ranged_share),
        )
    if action == 9:
        return (
            smoothstep(f.enemy_fort_pressure),
            smoothstep(f.siege_opportunity),
            compensate2(smoothstep(f.army_size), f.match_tempo),
        )
    if action == 10:
        return (
            quadratic(f.enemy_fort_pressure),
            smoothstep(f.funds_level),
            compensate2(smoothstep(f.siege_opportunity), smoothstep(f.army_size)),
        )
    if action == 11:
        return (
            smoothstep(f.siege_opportunity),
            smoothstep(f.posture_aggression),
            smoothstep(f.funds_level),
        )
    return (0.0, 0.0, 0.0)


def score_action(action, features, specialty, focus, weights):
    w = canonicalize_weights(weights)
    return _score_action_canonical(action, features, specialty, focus, w)


def _score_action_canonical(action, features, specialty, focus, w):
    c0, c1, c2 = action_curves(action, features)
    spec_aff = static_specialty_affinity(specialty, action)
    focus_aff = static_focus_affinity(focus, action)
    cost_term = _NOMINAL_COST_EFFICIENCY[action] * smoothstep(features.treasury_tight)
    threat_term = _DEFENSE_ROLE_TAG[action] * smoothstep(features.home_threat)
    tower_garrison_term = _TOWER_GARRISON_ROLE_TAG[action] * features.tower_garrison_deficit
    melee_screen_term = _MELEE_SCREEN_ROLE_TAG[action] * features.heavy_screen_deficit
    base_idx = ACTION_COUNT + action * CURVES_PER_ACTION
    return (
        w[action]
        + w[base_idx] * c0
        + w[base_idx + 1] * c1
        + w[base_idx + 2] * c2
        + w[WEIGHT_SPECIALTY_SCALE_INDEX] * spec_aff
        + w[WEIGHT_FOCUS_SCALE_INDEX] * focus_aff
        + w[WEIGHT_COST_SCALE_INDEX] * cost_term
        + w[WEIGHT_THREAT_SCALE_INDEX] * threat_term
        + w[WEIGHT_TOWER_GARRISON_URGENCY_INDEX] * tower_garrison_term
        + w[WEIGHT_MELEE_SCREEN_URGENCY_INDEX] * melee_screen_term
    )


def score_all(features, specialty, focus, legal_mask, weights):
    w = canonicalize_weights(weights)
    scores = []
    for a in range(ACTION_COUNT):
        if (legal_mask & (1 << a)) == 0:
            scores.append(float("-inf"))
        else:
            scores.append(_score_action_canonical(a, features, specialty, focus, w))
    return scores


def select_action(features, specialty, focus, legal_mask, weights):
    w = canonicalize_weights(weights)
    best_action = -1
    best_score = float("-inf")
    for a in range(ACTION_COUNT):
        if (legal_mask & (1 << a)) == 0:
            continue
        score = _score_action_canonical(a, features, specialty, focus, w)
        if score > best_score:
            best_score = score
            best_action = a
    return best_action if best_action >= 0 else 0


# ---------------------------------------------------------------------------
# 0ad1d913 Fitness Function
# ---------------------------------------------------------------------------

def detect_eco_collapse(row):
    """Return 1 if the diagnostic iteration ended in economic collapse, else 0."""
    if "ecoCollapse" in row and row["ecoCollapse"] is not None:
        return 1 if bool(row["ecoCollapse"]) else 0
    econ = row.get("economy") or {}
    food = econ.get("food")
    gold = econ.get("gold")
    pop = econ.get("population")
    popularity = econ.get("popularity")
    if food is not None and food <= 0 and gold is not None and gold < 40:
        return 1
    if pop is not None and pop <= 4:
        return 1
    if popularity is not None and popularity < 25 and food is not None and food <= 0:
        return 1
    return 0


def compute_fitness(row):
    """Compute the 0ad1d913 scalar objective J for one diagnostic snapshot iteration."""
    seats = row.get("seats")
    if not isinstance(seats, list) or not seats:
        raise ValueError("Iteration row missing non-empty seats list")
    own = seats[0]
    opps = seats[1:]
    self_elim = 0 if own.get("alive", True) else 1
    opp_elim = 1 if (opps and not any(s.get("alive", False) for s in opps)) else 0
    own_troops = int(own.get("troops", 0))
    opp_troops = sum(int(s.get("troops", 0)) for s in opps)
    own_bld_lost = int(own.get("buildingsLost", 0))
    opp_bld_lost = sum(int(s.get("buildingsLost", 0)) for s in opps)
    econ = row.get("economy") or {}
    gold = float(econ.get("gold", 0.0))
    food = float(econ.get("food", 0.0))
    eco_collapse = detect_eco_collapse(row)
    return (
        1000.0 * (opp_elim - self_elim)
        + 12.0 * (own_troops - opp_troops)
        - 8.0 * own_bld_lost
        + 6.0 * opp_bld_lost
        + 0.05 * min(gold, 2000.0)
        + 0.5 * min(food, 200.0)
        - 500.0 * eco_collapse
    )


# ---------------------------------------------------------------------------
# Pure-Python Sep-CMA-ES (Ros & Hansen 2008, linear O(D) space & time)
# ---------------------------------------------------------------------------

def _rng_state_to_json(state):
    version, internal, gauss_next = state
    return [version, list(internal), gauss_next]


def _rng_state_from_json(raw):
    version, internal, gauss_next = raw
    return (int(version), tuple(int(x) for x in internal), gauss_next)


class SepCmaEs:
    """Separable CMA-ES maximizer using only Python stdlib with exact JSON checkpointing."""

    def __init__(
        self,
        mean,
        sigma=DEFAULT_SIGMA,
        popsize=DEFAULT_POPSIZE,
        seed=1234,
        weight_bound=DEFAULT_WEIGHT_BOUND,
    ):
        self.mean = [float(x) for x in mean]
        self.dim = len(self.mean)
        if self.dim < 2:
            raise ValueError("SepCmaEs requires dimension >= 2")
        if sigma <= 0.0 or not math.isfinite(sigma):
            raise ValueError("sigma must be positive and finite")
        if popsize < 4:
            raise ValueError("popsize must be >= 4")
        self.sigma = float(sigma)
        self.popsize = int(popsize)
        self.seed = int(seed)
        self.weight_bound = float(weight_bound)
        self.rng = random.Random(self.seed)
        self.generation = 0

        # Recombination weights
        self.mu = self.popsize // 2
        raw_w = [math.log(self.mu + 0.5) - math.log(i + 1.0) for i in range(self.mu)]
        total_w = sum(raw_w)
        self.weights = [w / total_w for w in raw_w]
        self.mu_eff = 1.0 / sum(w * w for w in self.weights)

        # Adaptation rates (Ros & Hansen 2008)
        n = float(self.dim)
        self.c_sigma = (self.mu_eff + 2.0) / (n + self.mu_eff + 3.0)
        self.d_sigma = (
            1.0
            + 2.0 * max(0.0, math.sqrt((self.mu_eff - 1.0) / (n + 1.0)) - 1.0)
            + self.c_sigma
        )
        self.c_c = 4.0 / (n + 4.0)
        c1_base = 2.0 / ((n + 1.3) ** 2 + self.mu_eff)
        cmu_base = min(
            1.0 - c1_base,
            2.0 * (self.mu_eff - 2.0 + 1.0 / self.mu_eff) / ((n + 2.0) ** 2 + self.mu_eff),
        )
        sep_boost = (n + 2.0) / 3.0
        self.c_1 = min(1.0, c1_base * sep_boost)
        self.c_mu = min(1.0 - self.c_1, cmu_base * sep_boost)
        self.chi_n = math.sqrt(n) * (1.0 - 1.0 / (4.0 * n) + 1.0 / (21.0 * n * n))

        # Dynamic state
        self.diag_c = [1.0] * self.dim
        self.diag_d = [1.0] * self.dim
        self.p_sigma = [0.0] * self.dim
        self.p_c = [0.0] * self.dim

    def _clip_and_quantize(self, vector):
        bound = self.weight_bound
        clipped = [max(-bound, min(bound, float(v))) for v in vector]
        if self.dim == WEIGHT_COUNT:
            return canonicalize_weights(clipped)
        out = []
        for v in clipped:
            f32 = struct.unpack("<f", struct.pack("<f", v))[0]
            out.append(0.0 if f32 == 0.0 else f32)
        return out

    def ask(self):
        candidates = []
        for _ in range(self.popsize):
            vec = [
                self.mean[j] + self.sigma * self.diag_d[j] * self.rng.gauss(0.0, 1.0)
                for j in range(self.dim)
            ]
            candidates.append(self._clip_and_quantize(vec))
        return candidates

    def tell(self, candidates, fitnesses):
        if len(candidates) != self.popsize or len(fitnesses) != self.popsize:
            raise ValueError("candidates and fitnesses must have length popsize")
        # Maximize fitness; break ties deterministically by index
        order = sorted(range(self.popsize), key=lambda i: (-float(fitnesses[i]), i))
        old_mean = list(self.mean)
        new_mean = [0.0] * self.dim
        for rank in range(self.mu):
            w = self.weights[rank]
            cand = candidates[order[rank]]
            for j in range(self.dim):
                new_mean[j] += w * cand[j]

        inv_sigma = 1.0 / self.sigma
        y_w = [(new_mean[j] - old_mean[j]) * inv_sigma for j in range(self.dim)]

        # Update conjugate evolution path p_sigma
        cs_factor = math.sqrt(self.c_sigma * (2.0 - self.c_sigma) * self.mu_eff)
        for j in range(self.dim):
            self.p_sigma[j] = (
                (1.0 - self.c_sigma) * self.p_sigma[j]
                + cs_factor * (y_w[j] / self.diag_d[j])
            )

        norm_ps = math.sqrt(sum(v * v for v in self.p_sigma))
        self.generation += 1
        denom = math.sqrt(max(1e-12, 1.0 - (1.0 - self.c_sigma) ** (2 * self.generation)))
        h_sigma = 1.0 if (norm_ps / denom) < (1.4 + 2.0 / (self.dim + 1.0)) * self.chi_n else 0.0

        # Update covariance evolution path p_c
        cc_factor = math.sqrt(self.c_c * (2.0 - self.c_c) * self.mu_eff)
        for j in range(self.dim):
            self.p_c[j] = (1.0 - self.c_c) * self.p_c[j] + h_sigma * cc_factor * y_w[j]

        # Update diagonal covariance C_jj
        delta_h = (1.0 - h_sigma) * self.c_c * (2.0 - self.c_c)
        decay = max(0.0, 1.0 - self.c_1 - self.c_mu)
        for j in range(self.dim):
            rank_mu_sum = 0.0
            for rank in range(self.mu):
                diff = (candidates[order[rank]][j] - old_mean[j]) * inv_sigma
                rank_mu_sum += self.weights[rank] * diff * diff
            c_new = (
                decay * self.diag_c[j]
                + self.c_1 * (self.p_c[j] * self.p_c[j] + delta_h * self.diag_c[j])
                + self.c_mu * rank_mu_sum
            )
            c_clamped = max(1e-12, min(1e6, c_new))
            self.diag_c[j] = c_clamped
            self.diag_d[j] = math.sqrt(c_clamped)

        # Update step size sigma
        exponent = (self.c_sigma / self.d_sigma) * (norm_ps / self.chi_n - 1.0)
        exponent = max(-2.0, min(2.0, exponent))
        self.sigma = max(1e-5, min(10.0, self.sigma * math.exp(exponent)))
        self.mean = [max(-self.weight_bound, min(self.weight_bound, v)) for v in new_mean]

    def to_dict(self):
        return {
            "dim": self.dim,
            "mean": list(self.mean),
            "sigma": self.sigma,
            "popsize": self.popsize,
            "seed": self.seed,
            "weight_bound": self.weight_bound,
            "generation": self.generation,
            "diag_c": list(self.diag_c),
            "diag_d": list(self.diag_d),
            "p_sigma": list(self.p_sigma),
            "p_c": list(self.p_c),
            "rng_state": _rng_state_to_json(self.rng.getstate()),
        }

    @classmethod
    def from_dict(cls, payload):
        obj = cls(
            mean=payload["mean"],
            sigma=payload["sigma"],
            popsize=payload["popsize"],
            seed=payload["seed"],
            weight_bound=payload["weight_bound"],
        )
        obj.generation = int(payload["generation"])
        obj.diag_c = [float(x) for x in payload["diag_c"]]
        obj.diag_d = [float(x) for x in payload["diag_d"]]
        obj.p_sigma = [float(x) for x in payload["p_sigma"]]
        obj.p_c = [float(x) for x in payload["p_c"]]
        obj.rng.setstate(_rng_state_from_json(payload["rng_state"]))
        return obj


# ---------------------------------------------------------------------------
# C# 5 Static Weight-Table Exporter
# ---------------------------------------------------------------------------

def _format_csharp_float32(val):
    """Format an exact float32 value as a C# 5 float literal that round-trips bit-for-bit."""
    f32 = struct.unpack("<f", struct.pack("<f", float(val)))[0]
    if f32 == 0.0:
        return "0.0f"
    text = f"{f32:.9g}"
    if "." not in text and "e" not in text and "E" not in text:
        text += ".0"
    return text + "f"


def export_csharp_weight_table(
    weights,
    *,
    class_name="FrontierRecruitPolicy",
    field_name="CandidateWeights",
    namespace=None,
    metadata=None,
):
    """Export a 56-float weight vector as pure C# 5 static readonly float[] source."""
    ident_re = re.compile(r"^[A-Za-z_][A-Za-z0-9_]*$")
    if not ident_re.match(class_name):
        raise ValueError(f"Invalid C# class name: {class_name!r}")
    if not ident_re.match(field_name):
        raise ValueError(f"Invalid C# field name: {field_name!r}")
    if namespace is not None and not re.match(r"^[A-Za-z_][A-Za-z0-9_.]*$", namespace):
        raise ValueError(f"Invalid C# namespace: {namespace!r}")

    canon = canonicalize_weights(weights)
    sha_hex = policy_weights_sha256(canon)

    lines = [
        "// Auto-generated by Tools/FrontierSnapshots/tune_recruit_policy.py (pure C# 5).",
        f"// Policy weights SHA-256 (IEEE-754 LE float32): {sha_hex}",
    ]
    if metadata:
        for key in sorted(metadata):
            val = str(metadata[key]).replace("\r", " ").replace("\n", " ")
            lines.append(f"// {key}: {val}")
    lines.append("")

    indent = ""
    if namespace:
        lines.append(f"namespace {namespace}")
        lines.append("{")
        indent = "    "

    lines.append(f"{indent}public static partial class {class_name}")
    lines.append(f"{indent}{{")
    lines.append(f'{indent}    public const string {field_name}Sha256 = "{sha_hex}";')
    lines.append(f"{indent}    public static readonly float[] {field_name} = new float[{WEIGHT_COUNT}]")
    lines.append(f"{indent}    {{")
    for idx, val in enumerate(canon):
        comma = "," if idx < WEIGHT_COUNT - 1 else " "
        literal = _format_csharp_float32(val)
        label = WEIGHT_LABELS[idx]
        lines.append(f"{indent}        {literal}{comma} // [{idx:02d}] {label}")
    lines.append(f"{indent}    }};")
    lines.append(f"{indent}}}")
    if namespace:
        lines.append("}")
    lines.append("")
    return "\n".join(lines)


# ---------------------------------------------------------------------------
# Staged f0942a88 Schedule Driver with Checkpoint/Resume & Budget Guard
# ---------------------------------------------------------------------------

@dataclass(frozen=True)
class SnapshotSaveSpec:
    save_id: str
    snapshot_dir: str
    sha256: str
    ticks: int
    posture: str = "balanced"
    focus: str = "balanced"
    milestone: str = "automatic"

    def to_dict(self):
        return {
            "save_id": self.save_id,
            "snapshot_dir": self.snapshot_dir,
            "sha256": self.sha256,
            "ticks": self.ticks,
            "posture": self.posture,
            "focus": self.focus,
            "milestone": self.milestone,
        }

    @classmethod
    def from_dict(cls, raw):
        return cls(
            save_id=str(raw["save_id"]),
            snapshot_dir=str(raw["snapshot_dir"]),
            sha256=str(raw["sha256"]),
            ticks=int(raw["ticks"]),
            posture=str(raw.get("posture", "balanced")),
            focus=str(raw.get("focus", "balanced")),
            milestone=str(raw.get("milestone", "automatic")),
        )


@dataclass(frozen=True)
class TuningConfig:
    train_saves: tuple
    unseen_saves: tuple
    screen_save_ids: tuple = ()
    popsize: int = DEFAULT_POPSIZE
    screen_gens: int = DEFAULT_SCREEN_GENS
    confirm_top_k: int = DEFAULT_CONFIRM_TOP_K
    max_launches: int = MAX_LAUNCH_BUDGET
    seed: int = 1234
    sigma: float = DEFAULT_SIGMA
    weight_bound: float = DEFAULT_WEIGHT_BOUND
    initial_weights: tuple = ()
    strict_f0942a88: bool = True

    def resolved_screen_saves(self):
        if self.screen_save_ids:
            by_id = {s.save_id: s for s in self.train_saves}
            missing = [sid for sid in self.screen_save_ids if sid not in by_id]
            if missing:
                raise ValueError(f"Unknown screen_save_ids not in train_saves: {missing}")
            return tuple(by_id[sid] for sid in self.screen_save_ids)
        return tuple(self.train_saves[:2])

    def validate(self):
        if not self.train_saves:
            raise ValueError("train_saves must not be empty")
        if not self.unseen_saves:
            raise ValueError("unseen_saves must not be empty")
        train_ids = [s.save_id for s in self.train_saves]
        unseen_ids = [s.save_id for s in self.unseen_saves]
        if len(train_ids) != len(set(train_ids)):
            raise ValueError("Duplicate save_id in train_saves")
        if len(unseen_ids) != len(set(unseen_ids)):
            raise ValueError("Duplicate save_id in unseen_saves")
        overlap = set(train_ids) & set(unseen_ids)
        if overlap:
            raise ValueError(f"Held-out unseen_saves must be disjoint from train_saves: {sorted(overlap)}")
        if self.max_launches < 1 or self.max_launches > MAX_LAUNCH_BUDGET:
            raise BudgetExceededError(
                f"max_launches must be in 1..{MAX_LAUNCH_BUDGET}, got {self.max_launches}"
            )
        if self.popsize < 4:
            raise ValueError("popsize must be >= 4")
        if self.screen_gens < 1:
            raise ValueError("screen_gens must be >= 1")
        if self.confirm_top_k < 1:
            raise ValueError("confirm_top_k must be >= 1")
        screen_saves = self.resolved_screen_saves()
        if not screen_saves:
            raise ValueError("At least one screen save is required")
        if self.strict_f0942a88:
            if len(screen_saves) != 2:
                raise ValueError(f"f0942a88 schedule requires 2 screen saves, got {len(screen_saves)}")
            if len(self.train_saves) != 6:
                raise ValueError(f"f0942a88 schedule requires 6 train saves, got {len(self.train_saves)}")
            if len(self.unseen_saves) != 4:
                raise ValueError(f"f0942a88 schedule requires 4 unseen saves, got {len(self.unseen_saves)}")
            if self.popsize != 12:
                raise ValueError(f"f0942a88 schedule requires popsize=12, got {self.popsize}")
            if not (7 <= self.screen_gens <= 10):
                raise ValueError(f"f0942a88 schedule requires 7 <= screen_gens <= 10, got {self.screen_gens}")
            if not (16 <= self.confirm_top_k <= 24):
                raise ValueError(f"f0942a88 schedule requires 16 <= confirm_top_k <= 24, got {self.confirm_top_k}")
        if self.initial_weights:
            canonicalize_weights(list(self.initial_weights))

    def fingerprint(self):
        payload = {
            "train_saves": [s.to_dict() for s in self.train_saves],
            "unseen_saves": [s.to_dict() for s in self.unseen_saves],
            "screen_save_ids": [s.save_id for s in self.resolved_screen_saves()],
            "popsize": self.popsize,
            "screen_gens": self.screen_gens,
            "confirm_top_k": self.confirm_top_k,
            "seed": self.seed,
            "sigma": self.sigma,
            "weight_bound": self.weight_bound,
            "initial_weights_sha256": policy_weights_sha256(
                list(self.initial_weights) if self.initial_weights else default_weights()
            ),
        }
        raw = json.dumps(payload, sort_keys=True, separators=(",", ":")).encode("utf-8")
        return hashlib.sha256(raw).hexdigest()


def estimate_launch_plan(config):
    """Return exact worst-case launch counts by stage before running."""
    screen_saves = config.resolved_screen_saves()
    n_screen = len(screen_saves)
    n_train = len(config.train_saves)
    n_unseen = len(config.unseen_saves)
    probe = 2 * n_screen
    screen = config.popsize * config.screen_gens * n_screen
    max_screen_candidates = 1 + config.popsize * config.screen_gens
    confirm_candidates = min(config.confirm_top_k, max_screen_candidates)
    confirm = confirm_candidates * n_train
    heldout = 2 * (n_train + n_unseen)
    total = probe + screen + confirm + heldout
    return {
        "probe": probe,
        "screen": screen,
        "confirm": confirm,
        "heldout": heldout,
        "total": total,
        "max_launches": config.max_launches,
        "within_budget": total <= config.max_launches,
    }


def _assert_safe_work_dir(work_dir):
    resolved = Path(work_dir).resolve()
    if os.name == "nt":
        if resolved.drive.upper() != "D:":
            raise ValueError(f"Work and checkpoint directory must live on D: on Windows, got {resolved}")
    return resolved


def _atomic_write_json(path, payload):
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_name(path.name + ".tmp")
    tmp.write_text(json.dumps(payload, sort_keys=True, indent=2, allow_nan=False) + "\n", encoding="utf-8")
    os.replace(tmp, path)


class SnapshotSweepRunner:
    """Real snapshot.py sweep adapter that compiles controller.exe once per tuning run."""

    def __init__(self, *, data_dir, reservation_path, work_dir, build_dir=None, build_sha256=None):
        self.data_dir = Path(data_dir).resolve()
        self.reservation_path = Path(reservation_path).resolve()
        self.work_dir = _assert_safe_work_dir(work_dir)
        self.build_dir = Path(build_dir).resolve() if build_dir is not None else None
        self.build_sha256 = build_sha256
        if bool(self.build_dir) != bool(self.build_sha256):
            raise ValueError("Specify both build_dir and build_sha256 together, or neither")

    def ensure_build(self):
        if self.build_dir is not None and self.build_sha256 is not None:
            snapshot.controller(self.build_dir, self.build_sha256)
            return self.build_dir, self.build_sha256
        build_dir = self.work_dir / "controller-build"
        manifest_path = build_dir / "controller.json"
        if not manifest_path.is_file():
            snapshot.build(self.data_dir, build_dir)
        pin = snapshot.digest(manifest_path)
        snapshot.controller(build_dir, pin)
        self.build_dir = build_dir
        self.build_sha256 = pin
        return build_dir, pin

    def __call__(self, sweep_key, save_spec, variant_specs, out_dir):
        out_path = Path(out_dir).resolve()
        comparison_path = out_path / "comparison.json"
        if comparison_path.is_file():
            return snapshot.read(comparison_path)
        build_dir, build_pin = self.ensure_build()
        out_path.parent.mkdir(parents=True, exist_ok=True)
        variants_file = out_path.parent / (out_path.name + ".variants.json")
        variants_file.write_text(
            json.dumps(variant_specs, sort_keys=True, indent=2, allow_nan=False) + "\n",
            encoding="utf-8",
        )
        snapshot.main([
            "sweep",
            "--data", str(self.data_dir),
            "--reservation", str(self.reservation_path),
            "--snapshot", str(Path(save_spec.snapshot_dir).resolve()),
            "--sha256", str(save_spec.sha256),
            "--build", str(build_dir),
            "--build-sha256", str(build_pin),
            "--ticks", str(save_spec.ticks),
            "--variants", str(variants_file),
            "--out", str(out_path),
        ])
        return snapshot.read(comparison_path)


class RecruitPolicyTuner:
    """Deterministic staged Sep-CMA-ES driver with atomic checkpoint/resume on D:."""

    CHECKPOINT_VERSION = 1

    def __init__(self, config, work_dir, sweep_runner):
        self.config = config
        self.config.validate()
        self.work_dir = _assert_safe_work_dir(work_dir)
        self.work_dir.mkdir(parents=True, exist_ok=True)
        self.checkpoint_path = self.work_dir / "checkpoint.json"
        self.summary_path = self.work_dir / "summary.json"
        self.export_path = self.work_dir / "FrontierRecruitPolicyWeights.cs"
        self.sweep_runner = sweep_runner
        self.state = None

    def _init_state(self):
        init_w = (
            canonicalize_weights(list(self.config.initial_weights))
            if self.config.initial_weights
            else default_weights()
        )
        cma = SepCmaEs(
            mean=init_w,
            sigma=self.config.sigma,
            popsize=self.config.popsize,
            seed=self.config.seed,
            weight_bound=self.config.weight_bound,
        )
        return {
            "version": self.CHECKPOINT_VERSION,
            "config_fingerprint": self.config.fingerprint(),
            "max_launches": self.config.max_launches,
            "launches_used": 0,
            "stage": "probe",
            "initial_weights": init_w,
            "initial_weights_sha256": policy_weights_sha256(init_w),
            "cma": cma.to_dict(),
            "screen_gen_completed": 0,
            "pending_generation": None,
            "completed_sweeps": {},
            "archive": {},
            "probe_results": {},
            "confirm_queue": [],
            "confirm_results": {},
            "best_candidate": None,
            "heldout_results": {},
        }

    def _save_checkpoint(self):
        _atomic_write_json(self.checkpoint_path, self.state)

    def _load_or_init(self, resume):
        if resume and self.checkpoint_path.is_file():
            loaded = json.loads(self.checkpoint_path.read_text(encoding="utf-8"))
            if loaded.get("version") != self.CHECKPOINT_VERSION:
                raise ValueError("Unsupported checkpoint version")
            if loaded.get("config_fingerprint") != self.config.fingerprint():
                raise ValueError("Checkpoint configuration does not match current TuningConfig")
            if loaded.get("launches_used", 0) > self.config.max_launches:
                raise BudgetExceededError("Checkpoint launches_used exceeds configured max_launches")
            loaded["max_launches"] = self.config.max_launches
            self.state = loaded
            return
        if not resume and self.checkpoint_path.is_file():
            raise ValueError(f"Checkpoint already exists at {self.checkpoint_path}; pass resume=True to continue")
        self.state = self._init_state()
        self._save_checkpoint()

    def _run_sweep_batch(self, sweep_key, save_spec, variant_specs):
        completed = self.state["completed_sweeps"]
        if sweep_key in completed:
            return completed[sweep_key]
        batch_cost = len(variant_specs)
        if self.state["launches_used"] + batch_cost > self.config.max_launches:
            self._save_checkpoint()
            raise BudgetExceededError(
                f"Sweep '{sweep_key}' requires {batch_cost} launches, which would exceed "
                f"budget cap {self.config.max_launches} (already used {self.state['launches_used']})"
            )
        safe_key = re.sub(r"[^A-Za-z0-9_.-]+", "_", sweep_key)
        out_dir = self.work_dir / "sweeps" / safe_key
        comparison = self.sweep_runner(sweep_key, save_spec, variant_specs, out_dir)
        iterations = comparison.get("iterations")
        if not isinstance(iterations, list) or len(iterations) != batch_cost:
            raise ValueError(
                f"Sweep '{sweep_key}' returned {0 if not isinstance(iterations, list) else len(iterations)} "
                f"iterations, expected {batch_cost}"
            )
        parsed = {}
        for variant, row in zip(variant_specs, iterations):
            name = variant["name"]
            expected_sha = (
                policy_weights_sha256(variant["policyWeights"])
                if variant.get("policyWeights") is not None
                else None
            )
            actual_sha = row.get("policyWeightsSha256")
            if expected_sha != actual_sha:
                raise ValueError(
                    f"Sweep '{sweep_key}' variant '{name}' policyWeightsSha256 mismatch: "
                    f"expected {expected_sha}, got {actual_sha}"
                )
            fitness = compute_fitness(row)
            parsed[name] = {
                "fitness": fitness,
                "outcome": row.get("outcome", "unresolved"),
                "policyWeightsSha256": actual_sha,
                "ecoCollapse": detect_eco_collapse(row),
            }
        self.state["launches_used"] += batch_cost
        completed[sweep_key] = parsed
        self._save_checkpoint()
        return parsed

    @staticmethod
    def _make_variant(name, save_spec, weights=None):
        row = {
            "name": name,
            "posture": save_spec.posture,
            "focus": save_spec.focus,
            "milestone": save_spec.milestone,
        }
        if weights is not None:
            row["policyWeights"] = canonicalize_weights(weights)
        return row

    def _record_archive(self, weights, screen_scores_by_save):
        canon = canonicalize_weights(weights)
        sha_hex = policy_weights_sha256(canon)
        mean_score = sum(screen_scores_by_save.values()) / float(len(screen_scores_by_save))
        existing = self.state["archive"].get(sha_hex)
        if existing is None or mean_score > existing["screen_mean"]:
            self.state["archive"][sha_hex] = {
                "weights_sha256": sha_hex,
                "weights": canon,
                "screen_scores": dict(screen_scores_by_save),
                "screen_mean": mean_score,
            }
        return sha_hex

    def _run_probe(self):
        screen_saves = self.config.resolved_screen_saves()
        init_w = self.state["initial_weights"]
        baseline_scores = {}
        prior_scores = {}
        for save in screen_saves:
            variants = [
                self._make_variant("baseline", save, None),
                self._make_variant("prior", save, init_w),
            ]
            res = self._run_sweep_batch(f"probe__{save.save_id}", save, variants)
            baseline_scores[save.save_id] = res["baseline"]["fitness"]
            prior_scores[save.save_id] = res["prior"]["fitness"]
        self._record_archive(init_w, prior_scores)
        self.state["probe_results"] = {
            "baseline": baseline_scores,
            "baseline_mean": sum(baseline_scores.values()) / float(len(baseline_scores)),
            "prior": prior_scores,
            "prior_mean": sum(prior_scores.values()) / float(len(prior_scores)),
        }
        self.state["stage"] = "screen"
        self._save_checkpoint()

    def _run_screen(self):
        screen_saves = self.config.resolved_screen_saves()
        cma = SepCmaEs.from_dict(self.state["cma"])
        while self.state["screen_gen_completed"] < self.config.screen_gens:
            gen_idx = self.state["screen_gen_completed"] + 1
            pending = self.state.get("pending_generation")
            if pending is None or pending.get("gen") != gen_idx:
                candidates = cma.ask()
                pending = {
                    "gen": gen_idx,
                    "candidates": candidates,
                    "cma_after_ask": cma.to_dict(),
                }
                self.state["pending_generation"] = pending
                self._save_checkpoint()
            else:
                candidates = pending["candidates"]
                cma = SepCmaEs.from_dict(pending["cma_after_ask"])

            per_cand_scores = [{} for _ in range(len(candidates))]
            for save in screen_saves:
                variants = [
                    self._make_variant(f"g{gen_idx:02d}_c{idx:02d}", save, cand)
                    for idx, cand in enumerate(candidates)
                ]
                res = self._run_sweep_batch(f"screen_g{gen_idx:02d}__{save.save_id}", save, variants)
                for idx in range(len(candidates)):
                    per_cand_scores[idx][save.save_id] = res[f"g{gen_idx:02d}_c{idx:02d}"]["fitness"]

            mean_fitnesses = []
            for idx, cand in enumerate(candidates):
                scores_map = per_cand_scores[idx]
                self._record_archive(cand, scores_map)
                mean_fitnesses.append(sum(scores_map.values()) / float(len(scores_map)))

            cma.tell(candidates, mean_fitnesses)
            self.state["cma"] = cma.to_dict()
            self.state["screen_gen_completed"] = gen_idx
            self.state["pending_generation"] = None
            self._save_checkpoint()

        # Rank archived unique candidates descending by screen_mean (deterministic tie-break by sha)
        ranked = sorted(
            self.state["archive"].values(),
            key=lambda item: (-item["screen_mean"], item["weights_sha256"]),
        )
        top_k = ranked[: self.config.confirm_top_k]
        self.state["confirm_queue"] = [item["weights_sha256"] for item in top_k]
        self.state["stage"] = "confirm"
        self._save_checkpoint()

    def _run_confirm(self):
        queue = list(self.state["confirm_queue"])
        archive = self.state["archive"]
        per_sha_scores = {sha: {} for sha in queue}
        for save in self.config.train_saves:
            variants = [
                self._make_variant(f"cand_{idx:02d}_{sha[:8]}", save, archive[sha]["weights"])
                for idx, sha in enumerate(queue)
            ]
            res = self._run_sweep_batch(f"confirm__{save.save_id}", save, variants)
            for idx, sha in enumerate(queue):
                per_sha_scores[sha][save.save_id] = res[f"cand_{idx:02d}_{sha[:8]}"]["fitness"]

        confirm_results = {}
        for sha in queue:
            scores_map = per_sha_scores[sha]
            confirm_results[sha] = {
                "weights_sha256": sha,
                "train_scores": scores_map,
                "train_mean": sum(scores_map.values()) / float(len(scores_map)),
                "screen_mean": archive[sha]["screen_mean"],
            }
        ranked = sorted(
            confirm_results.values(),
            key=lambda item: (-item["train_mean"], -item["screen_mean"], item["weights_sha256"]),
        )
        winner = ranked[0]
        winner_sha = winner["weights_sha256"]
        self.state["confirm_results"] = confirm_results
        self.state["best_candidate"] = {
            "weights_sha256": winner_sha,
            "weights": archive[winner_sha]["weights"],
            "screen_mean": winner["screen_mean"],
            "confirm_train_mean": winner["train_mean"],
        }
        self.state["stage"] = "heldout"
        self._save_checkpoint()

    @staticmethod
    def _summarize_paired(pairs):
        deltas = [row["delta"] for row in pairs]
        wins = sum(1 for d in deltas if d > 0.0)
        ties = sum(1 for d in deltas if d == 0.0)
        losses = sum(1 for d in deltas if d < 0.0)
        return {
            "count": len(pairs),
            "baseline_mean": sum(row["baseline"] for row in pairs) / float(len(pairs)),
            "candidate_mean": sum(row["candidate"] for row in pairs) / float(len(pairs)),
            "delta_mean": sum(deltas) / float(len(deltas)),
            "delta_median": statistics.median(deltas),
            "wins": wins,
            "ties": ties,
            "losses": losses,
            "win_rate": wins / float(len(pairs)),
        }

    def _run_heldout(self):
        best = self.state["best_candidate"]
        best_weights = best["weights"]

        def evaluate_split(split_name, saves):
            rows = []
            for save in saves:
                variants = [
                    self._make_variant("baseline", save, None),
                    self._make_variant("candidate", save, best_weights),
                ]
                res = self._run_sweep_batch(f"heldout_{split_name}__{save.save_id}", save, variants)
                b_fit = res["baseline"]["fitness"]
                c_fit = res["candidate"]["fitness"]
                rows.append({
                    "save_id": save.save_id,
                    "baseline": b_fit,
                    "candidate": c_fit,
                    "delta": c_fit - b_fit,
                    "baseline_outcome": res["baseline"]["outcome"],
                    "candidate_outcome": res["candidate"]["outcome"],
                })
            return rows

        train_rows = evaluate_split("train", self.config.train_saves)
        unseen_rows = evaluate_split("unseen", self.config.unseen_saves)
        self.state["heldout_results"] = {
            "train": {"saves": train_rows, "summary": self._summarize_paired(train_rows)},
            "unseen": {"saves": unseen_rows, "summary": self._summarize_paired(unseen_rows)},
            "combined_summary": self._summarize_paired(train_rows + unseen_rows),
        }
        self.state["stage"] = "done"
        self._save_checkpoint()

    def _write_final_outputs(self):
        best = self.state["best_candidate"]
        heldout = self.state["heldout_results"]
        summary = {
            "version": 1,
            "stage": self.state["stage"],
            "launches_used": self.state["launches_used"],
            "max_launches": self.config.max_launches,
            "seed": self.config.seed,
            "popsize": self.config.popsize,
            "screen_gens": self.config.screen_gens,
            "confirm_top_k": len(self.state["confirm_queue"]),
            "probe": self.state["probe_results"],
            "best_candidate": best,
            "heldout": heldout,
            "exported_csharp": str(self.export_path),
        }
        _atomic_write_json(self.summary_path, summary)
        cs_source = export_csharp_weight_table(
            best["weights"],
            metadata={
                "seed": self.config.seed,
                "launches_used": self.state["launches_used"],
                "train_delta_mean": f"{heldout['train']['summary']['delta_mean']:.3f}",
                "unseen_delta_mean": f"{heldout['unseen']['summary']['delta_mean']:.3f}",
            },
        )
        self.export_path.write_text(cs_source, encoding="utf-8")
        return summary

    def run(self, *, resume=False):
        self._load_or_init(resume=resume)
        if self.state["stage"] == "probe":
            self._run_probe()
        if self.state["stage"] == "screen":
            self._run_screen()
        if self.state["stage"] == "confirm":
            self._run_confirm()
        if self.state["stage"] == "heldout":
            self._run_heldout()
        return self._write_final_outputs()


# ---------------------------------------------------------------------------
# CLI
# ---------------------------------------------------------------------------

def load_warm_start_weights(path):
    """Load a 56-float (or legacy 52-float, zero-padded) warm-start weight vector from JSON."""
    weights, _ = _extract_weights_from_json(path)
    return weights


def load_config(path, *, warm_start=None):
    config_path = Path(path)
    raw = json.loads(config_path.read_text(encoding="utf-8-sig"))
    train_saves = tuple(SnapshotSaveSpec.from_dict(item) for item in raw["train_saves"])
    unseen_saves = tuple(SnapshotSaveSpec.from_dict(item) for item in raw["unseen_saves"])
    if warm_start is not None:
        initial_weights = tuple(load_warm_start_weights(warm_start))
    elif raw.get("warm_start"):
        ws_path = Path(raw["warm_start"])
        if not ws_path.is_absolute():
            ws_path = config_path.parent / ws_path
        initial_weights = tuple(load_warm_start_weights(ws_path))
    elif raw.get("initial_weights"):
        initial_weights = tuple(canonicalize_weights(list(raw["initial_weights"])))
    else:
        initial_weights = ()
    return TuningConfig(
        train_saves=train_saves,
        unseen_saves=unseen_saves,
        screen_save_ids=tuple(raw.get("screen_save_ids", ())),
        popsize=int(raw.get("popsize", DEFAULT_POPSIZE)),
        screen_gens=int(raw.get("screen_gens", DEFAULT_SCREEN_GENS)),
        confirm_top_k=int(raw.get("confirm_top_k", DEFAULT_CONFIRM_TOP_K)),
        max_launches=int(raw.get("max_launches", MAX_LAUNCH_BUDGET)),
        seed=int(raw.get("seed", 1234)),
        sigma=float(raw.get("sigma", DEFAULT_SIGMA)),
        weight_bound=float(raw.get("weight_bound", DEFAULT_WEIGHT_BOUND)),
        initial_weights=initial_weights,
        strict_f0942a88=bool(raw.get("strict_f0942a88", True)),
    )


def _extract_weights_from_json(path):
    raw = json.loads(Path(path).read_text(encoding="utf-8-sig"))
    if isinstance(raw, list):
        return canonicalize_weights(raw), {}
    if isinstance(raw, dict):
        if "best_candidate" in raw and isinstance(raw["best_candidate"], dict) and raw["best_candidate"].get("weights") is not None:
            return canonicalize_weights(raw["best_candidate"]["weights"]), {
                "source": Path(path).name,
            }
        if "policyWeights" in raw:
            return canonicalize_weights(raw["policyWeights"]), {}
        if "weights" in raw:
            return canonicalize_weights(raw["weights"]), {}
        if "cma" in raw and isinstance(raw["cma"], dict) and raw["cma"].get("mean") is not None:
            return canonicalize_weights(raw["cma"]["mean"]), {
                "source": Path(path).name,
            }
    raise ValueError(
        f"Could not find a {WEIGHT_COUNT}-float (or legacy {LEGACY_WEIGHT_COUNT}-float) weight vector in {path}"
    )


def main(argv=None):
    cli = argparse.ArgumentParser(description=__doc__)
    sub = cli.add_subparsers(dest="command", required=True)

    p_plan = sub.add_parser("plan", help="Validate config and print launch budget breakdown")
    p_plan.add_argument("--config", type=Path, required=True)
    p_plan.add_argument("--warm-start", type=Path, default=None,
                        help="Optional weights JSON (56 or legacy 52 floats, summary.json, or checkpoint.json)")

    p_run = sub.add_parser("run", help="Run or resume the staged Sep-CMA-ES tuning schedule")
    p_run.add_argument("--config", type=Path, required=True)
    p_run.add_argument("--work", type=Path, required=True, help="Work & checkpoint folder on D:")
    p_run.add_argument("--data", type=Path, required=True, help="Absolute game _Data directory")
    p_run.add_argument("--reservation", type=Path, required=True, help="Active native slot receipt JSON")
    p_run.add_argument("--build", type=Path, default=None, help="Optional pre-compiled controller build dir")
    p_run.add_argument("--build-sha256", default=None, help="Pinned controller.json SHA-256")
    p_run.add_argument("--warm-start", type=Path, default=None,
                       help="Optional weights JSON (56 or legacy 52 floats, summary.json, or checkpoint.json) to seed CMA-ES mean")
    p_run.add_argument("--resume", action="store_true", help="Resume from existing checkpoint.json")

    p_exp = sub.add_parser("export", help="Export a 56-float (or legacy 52-float) weight vector to a C# 5 static table")
    p_exp.add_argument("--input", type=Path, required=True, help="JSON file (list, summary.json, or checkpoint.json)")
    p_exp.add_argument("--out", type=Path, required=True, help="Destination .cs file")
    p_exp.add_argument("--class-name", default="FrontierRecruitPolicy")
    p_exp.add_argument("--field-name", default="CandidateWeights")
    p_exp.add_argument("--namespace", default=None)

    args = cli.parse_args(argv)
    if args.command == "plan":
        cfg = load_config(args.config, warm_start=args.warm_start)
        cfg.validate()
        plan = estimate_launch_plan(cfg)
        plan["weight_count"] = WEIGHT_COUNT
        plan["initial_weights_sha256"] = policy_weights_sha256(
            list(cfg.initial_weights) if cfg.initial_weights else default_weights()
        )
        print(json.dumps(plan, indent=2, sort_keys=True))
        return 0
    if args.command == "export":
        weights, meta = _extract_weights_from_json(args.input)
        source = export_csharp_weight_table(
            weights,
            class_name=args.class_name,
            field_name=args.field_name,
            namespace=args.namespace,
            metadata=meta,
        )
        args.out.parent.mkdir(parents=True, exist_ok=True)
        args.out.write_text(source, encoding="utf-8")
        print("Exported", args.out, "SHA-256", policy_weights_sha256(weights))
        return 0

    cfg = load_config(args.config, warm_start=args.warm_start)
    runner = SnapshotSweepRunner(
        data_dir=args.data,
        reservation_path=args.reservation,
        work_dir=args.work,
        build_dir=args.build,
        build_sha256=args.build_sha256,
    )
    tuner = RecruitPolicyTuner(cfg, args.work, runner)
    summary = tuner.run(resume=args.resume)
    print(json.dumps({
        "launches_used": summary["launches_used"],
        "best_weights_sha256": summary["best_candidate"]["weights_sha256"],
        "train_delta_mean": summary["heldout"]["train"]["summary"]["delta_mean"],
        "unseen_delta_mean": summary["heldout"]["unseen"]["summary"]["delta_mean"],
        "exported_csharp": summary["exported_csharp"],
    }, indent=2, sort_keys=True))
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, ValueError, TypeError, KeyError) as error:
        sys.exit(f"Tune error: {error}")
