"""Enable, park and restore Crusader mods in their native game locations."""
from contextlib import contextmanager, ExitStack
import configparser
import ctypes
from ctypes import wintypes
import hashlib
import io
import json
import os
from pathlib import Path
import re
import shutil
import stat
import struct
import subprocess
import tempfile
import uuid
import zipfile

from packages import LIBRARY, RETIRED_LORDS, frontier_lords, check_overlap, library, lord_folder, package

from Mods.CaptainDuel import setup as captain
from Mods.LargeMaps import editor_plugin
from Mods.LargeMaps.editor_plugin import compile_plugin
from Shared.bepinex import get_loader
from Shared.game import GAME_NAME, NATIVE_SHA256, default_profile, find_game, find_game_matches


STORE = captain.LOADER_STORE
LOBBY_SESSION_FILE = captain.LOBBY_SESSION_FILE
GAME_EXE = GAME_NAME + ".exe"
DATA = GAME_NAME + "_Data"
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
LOADER_EXTRA_MANAGED = tuple(dict.fromkeys((*captain.EXTRA_MANAGED, *editor_plugin.EXTRA_MANAGED)))
FRONTIER_MARKER_FILES = captain.FRONTIER_MARKER_FILES
MAX_MIGRATION_BACKUPS = 5
MIGRATION_COMPLETED = ".completed"
MAX_VERIFIED_FILE_BYTES = 64 * 1024 * 1024
MAX_CONTROLLER_BINARY_BYTES = 16 * 1024 * 1024
MIGRATION_ID_RE = re.compile(r"^[0-9a-f]{32}$")
SHA256_RE = re.compile(r"^[0-9a-f]{64}$")
ACTIVE_CONTROLLER_PREFIX = ("bepinex", "plugins", "captainduel")
PARKED_CONTROLLER_PREFIX = (STORE.casefold(), "disabled", "captain", "bepinex", "plugins", "captainduel")
# Immutable release digests for static Frontier controller assets (both clean LF
# Git blobs and clean CRLF Windows checkouts as archived by build_releases.py).
VERIFIED_STOCK_CONTROLLER_HASHES = {
    "adviser.py": frozenset({
        "1f62facba36156cf412f81c5d044cefd9e39b0c31e8b278ea1dca09032de4ece",  # prior LF
        "476281e15b3d48c6c492941b74e92c3cbd9dc287d8d95c6d4eac8e558e5ad037",  # prior CRLF
        "e0adc894a7dd772c729d91c408db6c9695a5326175b600cc237e0c497d733132",  # LF
        "7b217a273dff092e54ed5c3669d60e744aab06d629b5ef3b8547f1df52e5e753",  # CRLF
    }),
    "replay.html": frozenset({
        "b00b80fd0a5012d21faa6a805a77c7f444637b48f091e0c40046f86ea349ede3",  # prior LF
        "bca080717cb647e56922de1508054cc0bbd0446dc5fba932d078bc0cbff9426e",  # prior CRLF
        "7aeaae1bb87e24e81dbd068ef7cb830e4a1e275513ac613c84302378d25f3511",  # replay-theater LF
        "e3d9c478764bc964886f1c934a25f5e992ae5cfaf7dc8e49fba5a5405600863d",  # replay-theater CRLF
        "908f0d78253fa9c3f373a42cda3d78f9bc7e8663e013196fc26ce8789ec9b41b",  # replay-theater hover tooltip LF
        "6c42195cc00b35e7ecd3334967870091cffa611e0678bce80c2599da9bc27830",  # replay-theater hover tooltip CRLF
        "ff730b019141568ef2f25268da5384548e35ff6a99cbce5e50749b405f671cbb",  # replay-theater footprint centering LF
        "5fe995bf858e0ff246b8186f29fcf99f1d333cf6ec32f218e468156794eb54f6",  # replay-theater footprint centering CRLF
        "b53f71749ffb9e83abf8a14ea0cd4f19819042ee1e956a3a89a5a1ba2248831f",  # replay-theater rich terrain & building icons LF
        "f1b982dff0cf55dd3301105b28c3f215c0d5c864d5131e5d28db392376cb47dc",  # replay-theater rich terrain & building icons CRLF
        "552feb5bbb8f129fae719b98e23f582110e827a67944f3ecafad2d35d4a7ab80",  # replay-theater visual debugger overlays LF
        "3ddd8e10c3b9f5b289eba79e461e333d38a1ee8142a390777d7969db27fcda74",  # replay-theater visual debugger overlays CRLF
        "56062a3916f2d6e5de8d7a429963214055425b19d2b5a014b02e0945daae729e",  # replay-theater hotspot fade & resolved auto-clear LF
        "b148cfcc375feee2f8613b8cc462e428076e2460906c9a7a745ea8746d1535c7",  # replay-theater hotspot fade & resolved auto-clear CRLF
    }),
}
# Independently verified immutable PE/CLI normalized release output digests for
# Frontier controller binaries compiled from clean LF or CRLF checkouts against
# Windows Crusader DE 2.8.2 + BepInEx 5.4.23.4 (zeroing only COFF TimeDateStamp,
# #GUID MVID, and its matching <PrivateImplementationDetails>{MVID} string).
VERIFIED_STOCK_COMPILED_CONTROLLER_HASHES = {
    "captainduel.dll": frozenset({
        "eb227a944cccdcaeba0325e180551be4d8ca40a2d9b86ea3785251b602f9c28e",  # prior 2.8.2 release
        "53ac8207f66704e78ef93e4544754731f1018b44caa2fa6c115c999a0b7cc345",  # authenticated-lobby release
        "fdd0837e023093b1059fe7bc482b622fbba1370d4e002251fe8acff1383551ae",  # combined copper/adviser release
        "1b074c41848783af3c93355702b3e7953597c7ef254eb75ea1208d0ea7813410",  # replay-theater/snapshots/player-skirmish release
        "0eaf143c10d4a981201890cbcbb0d52ab94a616673b13b76c85079b7ad9a377d",  # tier2-walls-gates/stockpile2-reservation release
        "50197bc258b8309e49a075527fce5ab29493338ca04ccf229c5d78c6cf66333c",  # iron-mine mineral survey/corridor release
        "9562de88b03089f0d8fd39ee57df8e66f8421d436ffe583d495fe50af9324aae",  # inner-layer service fallback/opening freeze/early quarry release
        "dbc6865b4fb2c232dffb7e4d486541ba901ada6938b74b3a8334d470ede4f878",  # cliff-ramp iron margin/wood deadband/pre-survey stone/tier2 orchard wall exclusion release
        "419dcedfcef29cfb279cbc42ae9a82377af707be58bd6c81b30a39c97b50ae31",  # O(1) EconomyPolicy/hunting/Inns/variety/GoodBuyQuote/Bread-backbone release
        "dd2c339c0c6a96b1190838b8ed8c17d0268519bc4eda0b92785ee6e629491a92",  # Policy 4A EvaluateWeaponOrder/iron-cash-crop/Dairy+Tanner-leather/low-grass-archers release
        "d44098d6f444915e387904f1d70833286a6c16d3946bf03c52e5b9cd477b5490",  # ee3bfbb6 fixes: sloped QuarryFootprint + CastleServicePolicy overloads release
        "2770a53f3a0c54d691d2c6cb42c69924bbb4a8ac97b3fcfc9a600bed79319b91",  # EconomyPolicy.Manufacturing lot-5 models (3-way Fear, Religion, Ale, 9 chains) release
        "6329d2322778c84c9c7727cb48fd42592ccc07d1f890aaf0288da3214e486cec",  # Hybrid lot-5 raw top-ups, 4-way Ale/Brewery switcher, arid Bread ladder & Double Rations wiring release
        "5aa26bca83a031907b16bb74555db6f51d4321bfc6cbb002b63ab816e9233d3f",  # 1e52c339 fixes: bread hysteresis, stockpile/iron relief, quarry slope 0x0008, reachable oasis & peace leather release
        "76843e4c4670890e38addbc2c9774c63e6f6a041679a781bb8ef6e458f27ab3e",  # 30b166e0 PR-3: 3-way dynamic Fear (-5/0/+5, combat neutralize) & Manhattan<=40 reach-gated Religion release
        "b45646c12a610bc6b7f124f2d48b50011d24606445dfcc8796a2458004129508",  # 9cbec5dc fixes: Leather ping-pong, saturated-stockpile stone & pre-seal protection, Bow Ridge Quarry scan & state-3 Woodcutter cap release
        "4117ba7e9868f9ce8197c7105c647105cd1143dad1055c3e90293dadff4fd2a6",  # 02b3b13b fixes: post-peace Negative Fear hard-block, Fear dwell hysteresis, Dancing Bear (103) delete tile & bounded retries, raw hops buy/sell ping-pong guard release
        "90515ee2ed23d6a6b8e94a14dd9a4efc58fe52d5f1f300296566b55741e73372",  # frontier-2.5.0 release (PackageVersion 2.5.0 / FileVersion 2.5.0.0)
        "2f9478af201822ae5e5259fe1bb76877a05bb2fe6a45b9abd69f1b5f3b7e7be3",  # 5e705480: Castle Planning Phase 1 (All-A, PackageVersion 2.5.0) NaturalBarrierEx, PlanRing1, flushMoatBelt, PeacePhasePolicy, ClearancePolicy release
        "81ce980ba408c8fc8e500f96dc2e88b94418f4aa43a38e875ba0ff7e84b417c7",  # 54be5049: Castle Planning Phase 2 (All-A, PackageVersion 2.5.0) CastlePlanScratch, PlanRing2/PlanRing3, 28-cycle overflow, 2-3 wall courses + CRENAL=26 release
        "b4fb14808336bbd3223cbf111d2e4a683d3e6e6cce371b8b1da2183e4c8d628b",  # a69ce015: P1 20t cadence + dynamic lead, unbuilt-tower curtain deadlock release & priority, stair fallback + pad protection, peace Clearance unblock, post-peace Positive Fear, Archer+Bow & Outnumbered guard release
        "89cbf12e78931a419a36d2a5e088049ffb65a615f7f4c645ea4df066420a58e5",  # a69ce015-r2: QA rework (in-flight 80t tower settlement + Try #1/#2 retry protection, buildable outside-wall check, stair/access collision guard, TryShiftBlockedGate OutX/OutY) release
        "e583fd295ee1dcd1655ca0c22154d26b934124d030b85c9f409e91ebcadcdcee",  # 8572b8ae-r2: Castle Planning Phase 3 (2A Allied Union R2+R3, standing Stage 2 divider preservation, follower solo fallback, wide-gate guards) release
        "57b923c5af3b714f6eaa6bc8ec124a2a04013a8d1ba5c0167595cc4da0e3dd11",  # 3ac5e3a2 fixes: breach ground path & 2100t stall watchdog, 0-gold C2/C3/CRENAL & PlanRing3/BypassCurtain, sector Clearance, terraced Barracks, MP-Two Falls S1 estate, wartime PosFear & Fletcher scaling release
        "8da97ae2d1206954b829a7b6d3bd8e63f6bc75d619ecb34385dda48d067c3d89",  # 62f675fe: Castle Planning Phase 4 (1A+5A) Adaptive Lush >=35% 240-tile farm reserve, atomic 3x3 zero-gap flush moats across 3 rings, dry R1 crossings, DRAWBRIDGE=105 & SetDrawbridgeRaised(1008) release
        "5b078fe58b71dd2e20b38c50f49993abf82f825b9dbf3a7db02a798494eb2804",  # 101bdb9f: Castle Planning Phase 5 (4A) Tier A 1:1 Horse+Shield paced patrol (4 pairs, cap 6, 4-state FSM) graduating to Tier B fortified resource outpost (4-5 Lookouts + 1 Square/Ballista + haul gates, TowerBattery 120 cap) release
        "29fb3ff1818983e9b3b35c4c248f5f6633b58423272871cec8cb50e924094205",  # 35c9097a: Wave 2 polish (wartime C2/C3/CRENAL=26 parity throttle + unsealed-ring guard, Ring 2 straddling CoreAccessReady + Border Patrol contour seal -> Ring 3, MP-Two Falls allied Ring 1 & Union Ring 2 unblock, Bow Ridge StoneBarracks/BypassCurtain/PosFear +1) release
        "20e5f6e9ca28b252b53e9239705a876f9ca21429852ac7662c19ac017d6bad19",  # 35c9097a-r2: QA rework (PlanRing1 ally-halo trim latches + iteration/keep-core caps, ReplaceWalls Ring 1 boundary guard, OutX/OutY & TryShiftBlockedGate outline guard) release
        "e55898bd77609599a0732f27ddb6f31df32ab4cc318c3716246091a26abd13bd",  # e2b4d215: Wave 2.1 fixes (MP-Two Falls PlanRing1 relaxed ally halo & follower-triggered Shared Union, Bow Ridge StoneBarracks true 10x10 [-2..+7] & 4-fail BypassCurtain, Tier B >=2 tower threshold) release
        "196561fecf9996670e4da0d52a9420a69244377b71edf28f63cde6310ee0cef3",  # c428c277: P0 Captain.RefreshCurtain duplicate-key ArgumentException fix & TeamEnclosure/Castle site deduplication release
        "24b2d042a6c52aa512c1452674f5fbdbbb638ae54ad32026cf6a787e2c6c2e89",  # da7dc59c: FrontierSettlement universal lockstep async confirmation, in-flight pad protection & DE 2.8.2 Mercenary Post (86) 10x10 footprint release
        "e0a8529605ac07b963c10c4d0a613fb1b45bdf7221c54ab627e49877c75ce18b",  # 30b3737f: Wave 2.2 fixes (Ring 2 compact sizing & 0-try stall, rubble & multi-tile BypassCurtain, cross-ally Ring 1 exclusion, Bow Ridge Barracks valley fallback, Tier B 900g gate) release
        "d684bbfd3b536ed12d00a8a6c116997b165a8af24f04e8aedde463485ebd7349",  # 9d2a54dc: Wave 2.3 Eco & Sealing Polish (River Crossing 11-wood Market auto-buy + farm reserve + same-bank woodcutters, Open Desert Fletcher #1, Bow Ridge emergency food, MP-Two Falls 2-tile bypass & Clearance isolation, Tier B post-R2 500g gate) release
        "aef774d47f065a697950f092378e3d2d7d98174a1c9c706ff74c94037c1c44d4",  # b00655d9: Wave 2.4 Fix (BedouinStockade mapper 79 exact 10x10 [-2..+7] footprint & ally Ring 1 exclusion, Bow Ridge wartime 55g Bread floor at food<=20, post-R2 Tier B 150g/100g stone-only outpost gate) release
        "0bbb8b828bccf2066da5d27e2612588f157a1c52c691df73a4270e46c9e3abf0",  # ee514a01: Wave 2.5 Fix (Ring 2 0-attempt stall elimination, Bow Ridge food<=30 floor + surplus wood sale + wartime tax, rear-safe 10x10 Stockade fallback & 2v2 shared-union wartime throttle) release
        "946616fadfa674092a9ee954c043a38daae60147736508ec82bb660924fc8f80",  # fc25f67b: Wave 2.6 Fix (allied standing wall exists check, quarry/iron ox-lane clearance & Ring 2/3 haul gates, BypassCurtain cooldown/per-tick cap & Ring 3 wartime army throttle + wall cap) release
        "8cf69f5f53a5cf1198939b3c25ab37e141c1246679dda0952cbcf3012fdf558c",  # cb01a65a: Wave 2.7 Fix (wartime Ring 2 rush throttle, quarry+OxTether same-side Ring 2 co-enclosure & stockpile-side placement, sealed Ring 2 CRENAL=26 window) release
    }),
    "captainpeer.exe": frozenset({
        "a62b37298b517a61748d34c75e5622f949d036eb5520a63141df8edfb487110c",  # prior 2.8.2 release
        "affb6850e7c909e154df019a8625b37bf9bdaee6f30a747d085a074a04eb3bd6",  # authenticated-lobby release
        "4f728a3d6999fbccdcfd446049bb5e37ae9966f8be87272af534e16659e31700",  # combined copper/adviser release
        "086647efcb4122f32fe3d074b27fa8d3f589e44c7dbf5d9a3ab17414821caa0b",  # replay-theater/snapshots/player-skirmish release
        "0605ebf692c9ca39b6a1037c71537eaa656d2f3efaf650e2b8e7a603e3672b5c",  # copper post-peace recruit/stone/lord-withdrawal release
        "a35c68dd7fe4c4cbd64c18e08d36d861bdb3f001fa501c4475c24dd351016e40",  # tier2-walls-gates/stockpile2-reservation release
        "bbf42f78d46f85646461ec73ea0c981eef3472eae8be8c49d749ef878be25f3f",  # quarry-aware pre-quarry stone-import cap release
        "68e96ac87fad0e0af43569a9ef790c6ef4a396fbe977bed76697c736e163420a",  # iron-mine mineral survey/corridor release
        "8f251412a1cfa3d6ea36c1bc85e7aee14aedb24430b38fd96e4e9b2088812256",  # inner-layer service fallback/opening freeze/early quarry release
        "c0681da0b681b026e7dba52bcb48a1338bb3f41fd78236bcad744e899e19b432",  # farm refusal blacklist, widened fertile search, woodcutter/curtain stall release
        "e97a154becb6eb41a4aa90be5adef019db36d8e8b7d88c77fb2b832d558dfec1",  # cliff-ramp iron margin/wood deadband/pre-survey stone/tier2 orchard wall exclusion release
        "ad4fe8f020fe056c21092ab31240be5d6277e25425ed4edd43a3f864b12b0825",  # O(1) EconomyPolicy/hunting/Inns/variety/GoodBuyQuote/Bread-backbone release
        "22870ae76cc2f730b0328a182530b6378c2671e71a94bf90afc8b45127adc435",  # Policy 4A EvaluateWeaponOrder/iron-cash-crop/Dairy+Tanner-leather/low-grass-archers release
        "d787ecb56f5a32f29eba29d43a83badc514a1ed9527e44511689df82b1157dbb",  # ee3bfbb6 fixes: wood=21 deadlock/enclosed lock/close orchards/desert cap/sloped quarry/StoneBarracks fallback release
        "a2806b03997c194729ef4e467e21672856c86e27f818937f2687dd2868459de4",  # EconomyPolicy.Manufacturing lot-5 models (3-way Fear, Religion, Ale, 9 chains) release
        "39e92346563ab8b7f5c9bfb2ccd33711cf4605db9d1274c97cca25fbec4fbaab",  # Hybrid lot-5 raw top-ups, 4-way Ale/Brewery switcher, arid Bread ladder & Double Rations wiring release
        "a34a651656128d591042c484a002757c5296e50108ed947d5927416046220fa2",  # 1e52c339 fixes: bread hysteresis, stockpile/iron relief, quarry slope 0x0008, reachable oasis & peace leather release
        "82341ad251163321990a72fab524edc9152b82b3568b1999819fe7335b6d5bce",  # 30b166e0 PR-3: 3-way dynamic Fear (-5/0/+5, combat neutralize) & Manhattan<=40 reach-gated Religion release
        "1fb7c85bfe68a3ee1fd42a66b37247c2b77d9d34b03d14232eac5d7bf9847141",  # 9cbec5dc fixes: Leather ping-pong, saturated-stockpile stone & pre-seal protection, Bow Ridge Quarry scan & state-3 Woodcutter cap release
        "5bfda038ff2f562aa7ef0e7ba75ddcdbc0841c54f18c57a81fb7a7b1c4a16c3f",  # 593ef555: Replay terrain trees (5), exact fertile farmland (2), stone (3), iron (4), natural water (9) & pitch (10) release
        "45f8daa9c56128bfcb6313e4d9b8dfddac5d14dfeee8ba6c61574d89f0caedb4",  # b453bf9d: Offensive siege conversion (FindGateRoute gate/ford exit, breach-kill assault, unsealed-keep guard, tower ballista crew backoff, keep-guard cap) release
        "bdc251a708100fce1bc9c311fd584b557eeefe1827a8b0b2b382bab9a1ed753e",  # 02b3b13b fixes: post-peace Negative Fear hard-block, Fear dwell hysteresis, Dancing Bear (103) delete tile & bounded retries, raw hops buy/sell ping-pong guard release
        "4450608ae200813f27d64431e521a118503acd9bad25e7e77097ac3b99cd7ea2",  # a756d9ad: siege-engine counter-sniping sorties, defensive tower ballista/mangonel mounts, and enemy-gated auto wall/gate breach repair release
        "bd9cb2a98500bd8d67d2b217a62082bd95fd27eda4b89f799b4c9d7db1b2b9e6",  # 754d79f8: deterministic local WarRoom posture/focus director wired into FrontierSiege, FrontierSupport, and Frontier release
        "1f2e3341fc6e2ce9e31e661969e0a0008b3ea02bf97f06a2633f320dea716952",  # frontier-2.5.0 release (PackageVersion 2.5.0 / FileVersion 2.5.0.0)
        "15569603d6662c0ab5779aadcd87e093cf0b669a7ed914ad08b5fe467e403f01",  # 5e705480: Castle Planning Phase 1 (All-A, PackageVersion 2.5.0) T0 Ring 1 lock, +2 projecting towers/stairs, Archers->Xbows, Peace P0/P1/P2, flush moat + inward walls, and 16x16 Clearance FSM release
        "545dc95077268fd379aaab065bab79fc7152e8b00d066b3e674b42f6aa77b438",  # 4928f48e: WarRoom 250v102 defend/1-catapult/Outnumbered/raid-vs-boom, replacements separate cooldown + open-breach Strike enemy lord, unsealed keep guard & wartime CombatSurge dwell release
        "983ca2c5ddb30d7d4daa61a0c2fde8a19d546a333ce222a74040493a6620ca2e",  # 54be5049: Castle Planning Phase 2 (All-A, PackageVersion 2.5.0) CastlePlanScratch, PlanRing2/PlanRing3, 28-cycle overflow, 2-3 wall courses + CRENAL=26 release
        "80fe5edccbd940b76d5ede4ac7ecd78c425e173cfb4d46f04a7def170a141279",  # a69ce015: P1 20t cadence + dynamic lead, unbuilt-tower curtain deadlock release & priority, stair fallback + pad protection, peace Clearance unblock, post-peace Positive Fear, Archer+Bow & Outnumbered guard release
        "175100b8951175ed8ceb518974e9eb0e36279788b12a940a39bef661084c4358",  # a69ce015-r2: QA rework (in-flight 80t tower settlement + Try #1/#2 retry protection, buildable outside-wall check, stair/access collision guard, TryShiftBlockedGate OutX/OutY) release
        "52f2bdde960273e71e4a0e3b28d6b52102e49208f6f3f941f97bf0d4207c834c",  # 8572b8ae-r2: Castle Planning Phase 3 (2A Allied Union R2+R3, standing Stage 2 divider preservation, follower solo fallback, wide-gate guards) release
        "3f2caaf79a9bc7c285097842919530a6f730bdd73cb29a230e1370582f6bf212",  # 3ac5e3a2 fixes: breach ground path & 2100t stall watchdog, 0-gold C2/C3/CRENAL & PlanRing3/BypassCurtain, sector Clearance, terraced Barracks, MP-Two Falls S1 estate, wartime PosFear & Fletcher scaling release
        "f19dfe6bd2a421522dc5310ac4c1446c7af7865fc5152a89f4b455ee5649ed30",  # 62f675fe: Castle Planning Phase 4 (1A+5A) Adaptive Lush >=35% 240-tile farm reserve, atomic 3x3 zero-gap flush moats across 3 rings, dry R1 crossings, DRAWBRIDGE=105 & SetDrawbridgeRaised(1008) release
        "ef34693d367197e4e845b40893da5c5b5d77820851f5de01d798476c2ad3fbe7",  # 101bdb9f: Castle Planning Phase 5 (4A) Tier A 1:1 Horse+Shield paced patrol (4 pairs, cap 6, 4-state FSM) graduating to Tier B fortified resource outpost (4-5 Lookouts + 1 Square/Ballista + haul gates, TowerBattery 120 cap) release
        "6e4836ef033e5380032c1332da4df61ab5d19b311c432188e9b7c53366e02c5f",  # 35c9097a: Wave 2 polish (wartime C2/C3/CRENAL=26 parity throttle + unsealed-ring guard, Ring 2 straddling CoreAccessReady + Border Patrol contour seal -> Ring 3, MP-Two Falls allied Ring 1 & Union Ring 2 unblock, Bow Ridge StoneBarracks/BypassCurtain/PosFear +1) release
        "6f32630530b3d4036f6f48d7b6adf6123e2eff9fbd5d0b78397a1dfa422de234",  # 35c9097a-r2: QA rework (PlanRing1 ally-halo trim latches + iteration/keep-core caps, ReplaceWalls Ring 1 boundary guard, OutX/OutY & TryShiftBlockedGate outline guard) release
        "f25b1e1d52c2f47ef88b937aeb4be6d0c3d2f2aa2bed0678d10de08957f8ee96",  # 7002474c: Option A Part 1 (FrontierRecruitPolicy pure-C# 5 zero-alloc discretionary recruitment seam in FrontierSiege, policy=off default) release
        "6bca575485a4bb15ead21f88b8e7317e21d8a882949df3586748c4293bf93ae1",  # e2b4d215: Wave 2.1 fixes (MP-Two Falls PlanRing1 relaxed ally halo & follower-triggered Shared Union, Bow Ridge StoneBarracks true 10x10 [-2..+7] & 4-fail BypassCurtain, Tier B >=2 tower threshold) release
        "9b2891575b70ccdc55e3dbfbe80ae8ec8d81ab8f8650c825a41c8928bf441a77",  # c428c277: P0 Captain.RefreshCurtain duplicate-key ArgumentException fix & TeamEnclosure/Castle site deduplication release
        "d395fc085bc5d0d4cd8a68540921bc79019c6e4ace15c7928281e657345c9066",  # da7dc59c: FrontierSettlement universal lockstep async confirmation, in-flight pad protection & DE 2.8.2 Mercenary Post (86) 10x10 footprint release
        "433c3589a82900936d247ec1fdef7a59cd7eb20e6767121e0f76eeb31baf6925",  # f1aaeade: Wave 3 CMA-ES v2 Part 1 (56-float FrontierRecruitPolicy seam over reserve, tower garrison, cavalry & guard ceilings, policy=off bit-identical) release
        "0ae6eaff3879afd4bac8cde0f1630873bc4873fe1b78ed006ede1a7ceb3d48e4",  # 30b3737f: Wave 2.2 fixes (Ring 2 compact sizing & 0-try stall, rubble & multi-tile BypassCurtain, cross-ally Ring 1 exclusion, Bow Ridge Barracks valley fallback, Tier B 900g gate) release
        "c52a8c6fad46f458d23346b8245669bd54645a66b85d78858291c4b62315e0c6",  # 9d2a54dc: Wave 2.3 Eco & Sealing Polish (River Crossing 11-wood Market auto-buy + farm reserve + same-bank woodcutters, Open Desert Fletcher #1, Bow Ridge emergency food, MP-Two Falls 2-tile bypass & Clearance isolation, Tier B post-R2 500g gate) release
        "b537164e68c8eb60cf114b47e5c724a5c13908cc87387c7636ee7f7a7634a727",  # b00655d9: Wave 2.4 Fix (BedouinStockade mapper 79 exact 10x10 [-2..+7] footprint & ally Ring 1 exclusion, Bow Ridge wartime 55g Bread floor at food<=20, post-R2 Tier B 150g/100g stone-only outpost gate) release
        "26ad37e2dcf5329a45a06490a0ad86d0484f59b70b1656883822ec6cc8b235cd",  # ee514a01: Wave 2.5 Fix (Ring 2 0-attempt stall elimination, Bow Ridge food<=30 floor + surplus wood sale + wartime tax, rear-safe 10x10 Stockade fallback & 2v2 shared-union wartime throttle) release
        "07066ade9ec991f74637e988e5df9ef859f4c7dcf3a8c13b3d2f4f8fc4de6c3d",  # fc25f67b: Wave 2.6 Fix (allied standing wall exists check, quarry/iron ox-lane clearance & Ring 2/3 haul gates, BypassCurtain cooldown/per-tick cap & Ring 3 wartime army throttle + wall cap) release
        "f4b5444af8d2ebcb7b59b3462b298f1a9c77386d9ffed800761da5f590b27043",  # cb01a65a: Wave 2.7 Fix (wartime Ring 2 rush throttle, quarry+OxTether same-side Ring 2 co-enclosure & stockpile-side placement, sealed Ring 2 CRENAL=26 window) release
    }),
}

TH32CS_SNAPPROCESS = 0x00000002
PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
STILL_ACTIVE = 259
ERROR_NO_MORE_FILES = 18
ERROR_HANDLE_EOF = 38
ERROR_INVALID_PARAMETER = 87
ERROR_INSUFFICIENT_BUFFER = 122
ERROR_MORE_DATA = 234
INVALID_HANDLE_VALUE = ctypes.c_void_p(-1).value
MAX_PROCESS_PATH = 32768
GENERIC_READ = 0x80000000
DELETE_ACCESS = 0x00010000
FILE_SHARE_READ = 0x00000001
OPEN_EXISTING = 3
FILE_ATTRIBUTE_DIRECTORY = 0x00000010
FILE_ATTRIBUTE_REPARSE_POINT = 0x00000400
FILE_FLAG_BACKUP_SEMANTICS = 0x02000000
FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000
FILE_DISPOSITION_INFO_CLASS = 4
FILE_STREAM_INFO_CLASS = 7
MAX_STREAM_INFO_BYTES = 65536
FILE_NOTIFY_CHANGE_NAMESPACE = 0x00000001 | 0x00000002  # FILE_NAME | DIR_NAME (synchronous NTFS namespace changes)
WAIT_TIMEOUT = 0x00000102


class PROCESSENTRY32W(ctypes.Structure):
    _fields_ = [
        ("dwSize", wintypes.DWORD),
        ("cntUsage", wintypes.DWORD),
        ("th32ProcessID", wintypes.DWORD),
        ("th32DefaultHeapID", ctypes.c_size_t),
        ("th32ModuleID", wintypes.DWORD),
        ("cntThreads", wintypes.DWORD),
        ("th32ParentProcessID", wintypes.DWORD),
        ("pcPriClassBase", wintypes.LONG),
        ("dwFlags", wintypes.DWORD),
        ("szExeFile", wintypes.WCHAR * 260),
    ]


class _BY_HANDLE_FILE_INFORMATION(ctypes.Structure):
    _fields_ = [
        ("dwFileAttributes", wintypes.DWORD),
        ("ftCreationTime", wintypes.FILETIME),
        ("ftLastAccessTime", wintypes.FILETIME),
        ("ftLastWriteTime", wintypes.FILETIME),
        ("dwVolumeSerialNumber", wintypes.DWORD),
        ("nFileSizeHigh", wintypes.DWORD),
        ("nFileSizeLow", wintypes.DWORD),
        ("nNumberOfLinks", wintypes.DWORD),
        ("nFileIndexHigh", wintypes.DWORD),
        ("nFileIndexLow", wintypes.DWORD),
    ]


class _FILE_DISPOSITION_INFO(ctypes.Structure):
    _fields_ = [("DeleteFile", wintypes.BOOLEAN)]


def detect_loader_game(profile=None):
    from lobby_sync import inspect_pending_sessions, session_blocking_issues
    state = inspect_pending_sessions(None, profile=profile)
    blocking = session_blocking_issues(state, unavailable_action="changing mods")
    if blocking:
        target = state.available[0] if state.available else find_game(extra_managed=LOADER_EXTRA_MANAGED)
        return target, blocking[0]
    if len(state.available) == 1:
        return state.available[0], None
    if len(state.available) > 1:
        paths = ", ".join(str(p) for p in state.available)
        issue = (
            "Multiple Crusader installations have a pending lobby sync session ("
            + paths
            + "). Click Restore my mods to recover them in safe order, or use Game folder to choose one."
        )
        return state.available[0], issue
    existing = find_game_matches(FRONTIER_MARKER_FILES)
    if len(existing) == 1:
        return existing[0], None
    if len(existing) > 1:
        paths = ", ".join(str(p) for p in existing)
        issue = (
            "Multiple Crusader installations contain Frontier Lords ("
            + paths
            + "). Use Game folder to select which installation to manage."
        )
        return existing[0], issue
    return find_game(extra_managed=LOADER_EXTRA_MANAGED), None


def file_version(path):
    """Read the Windows file version resource without loading the plugin."""
    api = ctypes.windll.version
    size = api.GetFileVersionInfoSizeW(str(path), None)
    if not size:
        return (0, 0, 0, 0)
    data = ctypes.create_string_buffer(size)
    block = ctypes.POINTER(ctypes.c_uint32)()
    length = ctypes.c_uint()
    if (not api.GetFileVersionInfoW(str(path), 0, size, data)
            or not api.VerQueryValueW(data, "\\", ctypes.byref(block), ctypes.byref(length))
            or length.value < 16 or block[0] != 0xFEEF04BD):
        return (0, 0, 0, 0)
    major_minor, build_revision = block[2], block[3]
    return major_minor >> 16, major_minor & 0xffff, build_revision >> 16, build_revision & 0xffff


@contextmanager
def exclusive(profile):
    """Serialize managers that share the same Windows player's custom lords."""
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    create = kernel.CreateMutexW
    create.argtypes = [ctypes.c_void_p, ctypes.c_bool, ctypes.c_wchar_p]
    create.restype = ctypes.c_void_p
    token = hashlib.sha256(str(profile).casefold().encode()).hexdigest()
    handle = create(None, False, "Local\\CrusaderModLoader-" + token)
    if not handle:
        raise ctypes.WinError(ctypes.get_last_error())
    exists = ctypes.get_last_error() == 183
    try:
        if exists:
            raise ValueError("Another mod operation is in progress. Try again when it finishes.")
        yield
    finally:
        kernel.CloseHandle(ctypes.c_void_p(handle))


def import_mod(source, folder=LIBRARY):
    source = Path(source).resolve(strict=True)
    folder.mkdir(parents=True, exist_ok=True)
    target = folder / source.name
    with tempfile.TemporaryDirectory(dir=folder) as tmp:
        staged = Path(tmp) / source.name
        shutil.copyfile(source, staged)
        mod = package(staged)
        others, _ = library(folder)
        if target.exists() and target.read_bytes() == staged.read_bytes():
            for item in others:
                if item.key == mod.key:
                    return item.key
        check_overlap(mod, others)
        if target.exists():
            raise FileExistsError("A package with this filename already exists in Mods.")
        staged.rename(target)
    return mod.key


def check_game(game):
    if not (game / GAME_EXE).is_file() or not (game / DATA / "Managed/Assembly-CSharp.dll").is_file():
        raise ValueError("Select the installation folder containing " + GAME_EXE + ".")


def _kernel32_process_api():
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.CreateToolhelp32Snapshot.argtypes = [wintypes.DWORD, wintypes.DWORD]
    kernel.CreateToolhelp32Snapshot.restype = wintypes.HANDLE
    kernel.Process32FirstW.argtypes = [wintypes.HANDLE, ctypes.POINTER(PROCESSENTRY32W)]
    kernel.Process32FirstW.restype = wintypes.BOOL
    kernel.Process32NextW.argtypes = [wintypes.HANDLE, ctypes.POINTER(PROCESSENTRY32W)]
    kernel.Process32NextW.restype = wintypes.BOOL
    kernel.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
    kernel.OpenProcess.restype = wintypes.HANDLE
    kernel.QueryFullProcessImageNameW.argtypes = [
        wintypes.HANDLE, wintypes.DWORD, wintypes.LPWSTR, ctypes.POINTER(wintypes.DWORD),
    ]
    kernel.QueryFullProcessImageNameW.restype = wintypes.BOOL
    kernel.GetExitCodeProcess.argtypes = [wintypes.HANDLE, ctypes.POINTER(wintypes.DWORD)]
    kernel.GetExitCodeProcess.restype = wintypes.BOOL
    kernel.CloseHandle.argtypes = [wintypes.HANDLE]
    kernel.CloseHandle.restype = wintypes.BOOL
    return kernel


def _normalize_win32_path(raw):
    if raw.startswith("\\\\?\\UNC\\"):
        return "\\\\" + raw[8:]
    if raw.startswith("\\\\?\\"):
        return raw[4:]
    return raw


def _query_process_image_path(kernel, pid):
    """Return Path for running PID, False if PID already exited, or None if path is inaccessible."""
    handle = kernel.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, pid)
    if not handle:
        if ctypes.get_last_error() == ERROR_INVALID_PARAMETER:
            return False
        return None
    try:
        size = 1024
        while True:
            buf = ctypes.create_unicode_buffer(size)
            length = wintypes.DWORD(size)
            if kernel.QueryFullProcessImageNameW(handle, 0, buf, ctypes.byref(length)):
                return Path(_normalize_win32_path(buf.value))
            err = ctypes.get_last_error()
            if err == ERROR_INSUFFICIENT_BUFFER and size < MAX_PROCESS_PATH:
                size = min(size * 2, MAX_PROCESS_PATH)
                continue
            exit_code = wintypes.DWORD(0)
            if kernel.GetExitCodeProcess(handle, ctypes.byref(exit_code)) and exit_code.value != STILL_ACTIVE:
                return False
            return None
    finally:
        kernel.CloseHandle(handle)


def running_process_paths(exe_name=GAME_EXE):
    """Enumerate running processes matching exe_name using native Win32 APIs (zero console flash)."""
    kernel = _kernel32_process_api()
    snapshot = kernel.CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0)
    if not snapshot or snapshot == INVALID_HANDLE_VALUE:
        raise ctypes.WinError(ctypes.get_last_error())
    paths = []
    target = exe_name.casefold()
    try:
        entry = PROCESSENTRY32W()
        entry.dwSize = ctypes.sizeof(PROCESSENTRY32W)
        if not kernel.Process32FirstW(snapshot, ctypes.byref(entry)):
            err = ctypes.get_last_error()
            if err == ERROR_NO_MORE_FILES:
                return paths
            raise ctypes.WinError(err)
        while True:
            if entry.szExeFile.casefold() == target:
                image = _query_process_image_path(kernel, entry.th32ProcessID)
                if image is not False:
                    paths.append(image)
            entry.dwSize = ctypes.sizeof(PROCESSENTRY32W)
            if not kernel.Process32NextW(snapshot, ctypes.byref(entry)):
                err = ctypes.get_last_error()
                if err == ERROR_NO_MORE_FILES:
                    break
                raise ctypes.WinError(err)
    finally:
        kernel.CloseHandle(snapshot)
    return paths


def _same_executable_path(first, second):
    try:
        left = os.path.normcase(os.path.realpath(first))
        right = os.path.normcase(os.path.realpath(second))
    except OSError:
        left = os.path.normcase(os.path.abspath(first))
        right = os.path.normcase(os.path.abspath(second))
    return left == right


def require_closed(game=None):
    # Filter by executable path when an isolated installation is specified, or match any
    # running Crusader process when game is None (shared default Windows player profile).
    target = None if game is None else Path(game) / GAME_EXE
    for image in running_process_paths(GAME_EXE):
        if target is None or image is None or _same_executable_path(image, target):
            raise ValueError("Close Crusader, then try again. The game loads mods at startup.")


def is_reparse_point(path):
    try:
        st = os.lstat(path)
    except OSError:
        return False
    return bool(getattr(st, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT) or os.path.islink(path)


def _win32_file_lock_api():
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.CreateFileW.argtypes = [
        wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p,
        wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE,
    ]
    kernel.CreateFileW.restype = wintypes.HANDLE
    kernel.CreateFileTransactedW.argtypes = [
        wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p,
        wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE, wintypes.HANDLE,
        ctypes.c_void_p, ctypes.c_void_p,
    ]
    kernel.CreateFileTransactedW.restype = wintypes.HANDLE
    kernel.GetFileInformationByHandle.argtypes = [wintypes.HANDLE, ctypes.POINTER(_BY_HANDLE_FILE_INFORMATION)]
    kernel.GetFileInformationByHandle.restype = wintypes.BOOL
    kernel.GetFileInformationByHandleEx.argtypes = [
        wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD,
    ]
    kernel.GetFileInformationByHandleEx.restype = wintypes.BOOL
    kernel.ReadFile.argtypes = [
        wintypes.HANDLE, ctypes.c_void_p, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD), ctypes.c_void_p,
    ]
    kernel.ReadFile.restype = wintypes.BOOL
    kernel.SetFileInformationByHandle.argtypes = [
        wintypes.HANDLE, wintypes.DWORD, ctypes.c_void_p, wintypes.DWORD,
    ]
    kernel.SetFileInformationByHandle.restype = wintypes.BOOL
    kernel.FindFirstChangeNotificationW.argtypes = [wintypes.LPCWSTR, wintypes.BOOL, wintypes.DWORD]
    kernel.FindFirstChangeNotificationW.restype = wintypes.HANDLE
    kernel.FindCloseChangeNotification.argtypes = [wintypes.HANDLE]
    kernel.FindCloseChangeNotification.restype = wintypes.BOOL
    kernel.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
    kernel.WaitForSingleObject.restype = wintypes.DWORD
    kernel.CloseHandle.argtypes = [wintypes.HANDLE]
    kernel.CloseHandle.restype = wintypes.BOOL
    return kernel


def _win32_ktm_api():
    ktm = ctypes.WinDLL("ktmw32", use_last_error=True)
    ktm.CreateTransaction.argtypes = [
        ctypes.c_void_p, ctypes.c_void_p, wintypes.DWORD, wintypes.DWORD,
        wintypes.DWORD, wintypes.DWORD, wintypes.LPCWSTR,
    ]
    ktm.CreateTransaction.restype = wintypes.HANDLE
    ktm.CommitTransaction.argtypes = [wintypes.HANDLE]
    ktm.CommitTransaction.restype = wintypes.BOOL
    ktm.RollbackTransaction.argtypes = [wintypes.HANDLE]
    ktm.RollbackTransaction.restype = wintypes.BOOL
    return ktm


def _has_only_default_data_stream(kernel, hf, info):
    """Return True iff the open regular-file handle has ONLY the unnamed ::$DATA stream."""
    expected_size = (info.nFileSizeHigh << 32) | info.nFileSizeLow
    size = 4096
    while True:
        buf = ctypes.create_string_buffer(size)
        if kernel.GetFileInformationByHandleEx(hf, FILE_STREAM_INFO_CLASS, buf, size):
            break
        err = ctypes.get_last_error()
        if err == ERROR_MORE_DATA and size < MAX_STREAM_INFO_BYTES:
            size = min(size * 2, MAX_STREAM_INFO_BYTES)
            continue
        return False
    raw = buf.raw
    next_off, name_len, stream_size, _ = struct.unpack_from("<IIqq", raw, 0)
    if next_off != 0 or name_len <= 0 or (name_len % 2) != 0 or 24 + name_len > size:
        return False
    try:
        stream_name = raw[24:24 + name_len].decode("utf-16-le", errors="strict")
    except UnicodeDecodeError:
        return False
    return stream_name == "::$DATA" and stream_size == expected_size


def _dir_has_no_data_streams(kernel, hd):
    """Return True iff the open directory handle has NO NTFS data streams (ERROR_HANDLE_EOF)."""
    buf = ctypes.create_string_buffer(256)
    if kernel.GetFileInformationByHandleEx(hd, FILE_STREAM_INFO_CLASS, buf, 256):
        return False
    return ctypes.get_last_error() == ERROR_HANDLE_EOF


def open_locked_readonly_handle(path, kernel=None):
    """Open a regular non-reparse file read-only on Windows with FILE_SHARE_READ only (blocks concurrent writes/deletes)."""
    if os.name != "nt":
        raise OSError("Windows file locking is unavailable.")
    if is_reparse_point(path):
        raise OSError("Refusing to open reparse point: " + str(path))
    if kernel is None:
        kernel = _win32_file_lock_api()
    hf = kernel.CreateFileW(
        str(path),
        GENERIC_READ,
        FILE_SHARE_READ,
        None,
        OPEN_EXISTING,
        FILE_FLAG_OPEN_REPARSE_POINT,
        None,
    )
    if not hf or hf == INVALID_HANDLE_VALUE:
        raise ctypes.WinError(ctypes.get_last_error())
    info = _BY_HANDLE_FILE_INFORMATION()
    if not kernel.GetFileInformationByHandle(hf, ctypes.byref(info)):
        err = ctypes.get_last_error()
        kernel.CloseHandle(hf)
        raise ctypes.WinError(err)
    if info.dwFileAttributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT):
        kernel.CloseHandle(hf)
        raise OSError("Path is not a regular file: " + str(path))
    return hf, info


class DeleteTransaction:
    """Windows KTM/NTFS transacted deletion guard: isolates files & dirs non-destructively until CommitTransaction."""

    def __init__(self, *, kernel=None, ktm=None):
        self.kernel = kernel
        self.ktm = ktm
        self.tx = None
        self._open_files = []
        self._open_dirs = []
        self._committed = False

    def __enter__(self):
        if os.name != "nt":
            raise OSError("Windows transactional deletion is unavailable.")
        if self.kernel is None:
            self.kernel = _win32_file_lock_api()
        if self.ktm is None:
            self.ktm = _win32_ktm_api()
        tx = self.ktm.CreateTransaction(None, None, 0, 0, 0, 0, "CrusaderModLoaderCleanup")
        if not tx or tx == INVALID_HANDLE_VALUE:
            raise ctypes.WinError(ctypes.get_last_error())
        self.tx = tx
        return self

    def _close_file_handle(self, hf):
        for i, (open_hf, _) in enumerate(self._open_files):
            if open_hf == hf:
                self._open_files.pop(i)
                break
        self.kernel.CloseHandle(hf)

    def _close_dir_handle(self, hd):
        for i, (_, open_hd) in enumerate(self._open_dirs):
            if open_hd == hd:
                self._open_dirs.pop(i)
                break
        self.kernel.CloseHandle(hd)

    def _close_all_handles(self):
        while self._open_files:
            hf, _ = self._open_files.pop()
            self.kernel.CloseHandle(hf)
        while self._open_dirs:
            _, hd = self._open_dirs.pop()
            self.kernel.CloseHandle(hd)

    def __exit__(self, *exc):
        self._close_all_handles()
        if self.tx is not None:
            tx = self.tx
            self.tx = None
            try:
                if not self._committed:
                    self.ktm.RollbackTransaction(tx)
            finally:
                self.kernel.CloseHandle(tx)

    def open_file(self, path):
        """Open a regular single-link default-stream-only file inside the transaction (blocks ADS/hardlinks/writes)."""
        if self.tx is None:
            raise OSError("DeleteTransaction is not active.")
        if is_reparse_point(path):
            raise OSError("Refusing to open reparse point: " + str(path))
        hf = self.kernel.CreateFileTransactedW(
            str(path),
            GENERIC_READ | DELETE_ACCESS,
            FILE_SHARE_READ,
            None,
            OPEN_EXISTING,
            FILE_FLAG_OPEN_REPARSE_POINT,
            None,
            self.tx,
            None,
            None,
        )
        if not hf or hf == INVALID_HANDLE_VALUE:
            raise ctypes.WinError(ctypes.get_last_error())
        info = _BY_HANDLE_FILE_INFORMATION()
        if not self.kernel.GetFileInformationByHandle(hf, ctypes.byref(info)):
            err = ctypes.get_last_error()
            self.kernel.CloseHandle(hf)
            raise ctypes.WinError(err)
        if info.dwFileAttributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT):
            self.kernel.CloseHandle(hf)
            raise OSError("Path is not a regular file: " + str(path))
        if info.nNumberOfLinks != 1:
            self.kernel.CloseHandle(hf)
            raise OSError("Refusing to delete hardlinked file: " + str(path))
        if not _has_only_default_data_stream(self.kernel, hf, info):
            self.kernel.CloseHandle(hf)
            raise OSError("Refusing to delete file with extra or unverifiable NTFS streams: " + str(path))
        entry = (hf, info)
        self._open_files.append(entry)
        return entry

    def open_dir(self, path):
        """Open a non-reparse stream-free directory inside the transaction (blocks concurrent dir ADS)."""
        if self.tx is None:
            raise OSError("DeleteTransaction is not active.")
        if is_reparse_point(path):
            raise OSError("Refusing to open reparse point: " + str(path))
        hd = self.kernel.CreateFileTransactedW(
            str(path),
            GENERIC_READ | DELETE_ACCESS,
            FILE_SHARE_READ,
            None,
            OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT,
            None,
            self.tx,
            None,
            None,
        )
        if not hd or hd == INVALID_HANDLE_VALUE:
            raise ctypes.WinError(ctypes.get_last_error())
        info = _BY_HANDLE_FILE_INFORMATION()
        if not self.kernel.GetFileInformationByHandle(hd, ctypes.byref(info)):
            err = ctypes.get_last_error()
            self.kernel.CloseHandle(hd)
            raise ctypes.WinError(err)
        if not (info.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) or (info.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT):
            self.kernel.CloseHandle(hd)
            raise OSError("Path is not a regular directory: " + str(path))
        if not _dir_has_no_data_streams(self.kernel, hd):
            self.kernel.CloseHandle(hd)
            raise OSError("Refusing to delete directory with extra or unverifiable NTFS streams: " + str(path))
        entry = (Path(path), hd)
        self._open_dirs.append(entry)
        return entry

    def _verify_file_in_transaction(self, hf, orig_info):
        fresh = _BY_HANDLE_FILE_INFORMATION()
        if not self.kernel.GetFileInformationByHandle(hf, ctypes.byref(fresh)):
            return False
        if fresh.dwFileAttributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT):
            return False
        if fresh.nNumberOfLinks != 1:
            return False
        if orig_info is not None and (
            fresh.nFileSizeHigh != orig_info.nFileSizeHigh or fresh.nFileSizeLow != orig_info.nFileSizeLow
        ):
            return False
        return _has_only_default_data_stream(self.kernel, hf, fresh)

    def commit_delete(self, *, files=(), dirs=(), watch=None):
        """Re-verify all preservation checks before marking dispositions inside tx, then CommitTransaction atomically."""
        if self.tx is None or self._committed:
            return False
        target_files = [item if isinstance(item, tuple) else (item, None) for item in files]
        target_dirs = list(dirs)
        if not target_files and not target_dirs:
            return False

        # Phase 1 (100% non-destructive): re-verify watch, files, and directories BEFORE any DeleteFile=1.
        if watch is not None and not directory_watch_clean(self.kernel, watch):
            return False
        for hf, orig_info in target_files:
            if not self._verify_file_in_transaction(hf, orig_info):
                return False
        checked_dirs = set()
        for _, hd in list(self._open_dirs) + target_dirs:
            if hd not in checked_dirs:
                if not _dir_has_no_data_streams(self.kernel, hd):
                    return False
                checked_dirs.add(hd)

        # Phase 2: stage transacted dispositions inside tx (uncommitted; KTM rolls back on failure or process kill).
        mark = _FILE_DISPOSITION_INFO(DeleteFile=1)
        for hf, _ in target_files:
            if not self.kernel.SetFileInformationByHandle(
                hf, FILE_DISPOSITION_INFO_CLASS, ctypes.byref(mark), ctypes.sizeof(mark),
            ):
                return False
            self._close_file_handle(hf)

        if watch is not None and not directory_watch_clean(self.kernel, watch):
            return False

        ordered_dirs = sorted(target_dirs, key=lambda item: len(item[0].parts), reverse=True)
        for _, hd in ordered_dirs:
            if not self.kernel.SetFileInformationByHandle(
                hd, FILE_DISPOSITION_INFO_CLASS, ctypes.byref(mark), ctypes.sizeof(mark),
            ):
                return False
            self._close_dir_handle(hd)

        # Close any remaining non-deleted handles (e.g. preserved parent dirs) before committing tx.
        self._close_all_handles()

        # Phase 3: single atomic kernel commit point.
        if not self.ktm.CommitTransaction(self.tx):
            return False
        self._committed = True
        return True


def open_locked_readonly_stream(path):
    """Open a regular non-reparse file read-only while blocking concurrent writes/deletes on Windows."""
    if os.name != "nt":
        return Path(path).open("rb")
    import msvcrt

    kernel = _win32_file_lock_api()
    hf, _ = open_locked_readonly_handle(path, kernel=kernel)
    try:
        fd = msvcrt.open_osfhandle(hf, os.O_RDONLY | os.O_BINARY)
    except BaseException:
        kernel.CloseHandle(hf)
        raise
    try:
        return os.fdopen(fd, "rb")
    except BaseException:
        os.close(fd)
        raise


def read_locked_handle_bytes(kernel, hf, info, *, max_bytes=MAX_VERIFIED_FILE_BYTES):
    """Read exact bytes from an open locked Win32 file handle up to max_bytes, returning None on error."""
    file_size = (info.nFileSizeHigh << 32) | info.nFileSizeLow
    if file_size > max_bytes:
        return None
    chunks = []
    read_buf = ctypes.create_string_buffer(65536)
    total = 0
    nread = wintypes.DWORD(0)
    while True:
        if not kernel.ReadFile(hf, read_buf, 65536, ctypes.byref(nread), None):
            return None
        if not nread.value:
            break
        total += nread.value
        if total > max_bytes:
            return None
        chunks.append(read_buf.raw[:nread.value])
    return b"".join(chunks)


def watch_directory_tree(kernel, stack, path, *, subtree=True):
    """Open a Win32 directory namespace change notification handle and register cleanup on stack."""
    hn = kernel.FindFirstChangeNotificationW(str(path), bool(subtree), FILE_NOTIFY_CHANGE_NAMESPACE)
    if not hn or hn == INVALID_HANDLE_VALUE:
        return None
    stack.callback(kernel.FindCloseChangeNotification, hn)
    return hn


def directory_watch_clean(kernel, hn):
    """Return True iff the directory change notification handle has never fired."""
    return hn is not None and kernel.WaitForSingleObject(hn, 0) == WAIT_TIMEOUT


def remove_empty_dirs_bottom_up(dirs, *, kernel=None):
    """Remove only empty stream-free non-reparse directories deepest-first via KTM transactions (never rmtree)."""
    if os.name != "nt":
        return
    if kernel is None:
        try:
            kernel = _win32_file_lock_api()
        except OSError:
            return
    for folder in sorted(set(dirs), key=lambda p: len(p.parts), reverse=True):
        try:
            with DeleteTransaction(kernel=kernel) as txn:
                dir_entry = txn.open_dir(folder)
                txn.commit_delete(dirs=[dir_entry])
        except OSError:
            continue


class _DuplicateJsonKeyError(ValueError):
    pass


def _reject_duplicate_json_keys(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise _DuplicateJsonKeyError("Duplicate JSON key.")
        result[key] = value
    return result


def _loads_strict_json(raw_bytes):
    return json.loads(raw_bytes, object_pairs_hook=_reject_duplicate_json_keys)


def _normalized_cli_assembly_sha256(data):
    """Return SHA-256 of a PE32/PE32+ .NET assembly with only COFF TimeDateStamp, #GUID MVID, and matching PrivateImplementationDetails MVID zeroed."""
    if not isinstance(data, (bytes, bytearray)) or len(data) < 0x100 or len(data) > MAX_CONTROLLER_BINARY_BYTES:
        return None
    if data[:2] != b"MZ":
        return None
    try:
        pe_off = struct.unpack_from("<I", data, 0x3C)[0]
        if pe_off < 0x40 or pe_off + 24 > len(data) or data[pe_off:pe_off + 4] != b"PE\x00\x00":
            return None
        _machine, num_sections, _ts, _sym, _nsym, opt_size, _chars = struct.unpack_from("<HHIIIHH", data, pe_off + 4)
        opt_off = pe_off + 24
        if opt_size < 224 or opt_off + opt_size > len(data):
            return None
        magic = struct.unpack_from("<H", data, opt_off)[0]
        if magic == 0x10B:  # PE32
            dd_off = opt_off + 96
            num_rva = struct.unpack_from("<I", data, opt_off + 92)[0]
        elif magic == 0x20B:  # PE32+
            dd_off = opt_off + 112
            num_rva = struct.unpack_from("<I", data, opt_off + 108)[0]
        else:
            return None
        if num_rva <= 14 or dd_off + 15 * 8 > opt_off + opt_size:
            return None
        clr_rva, clr_size = struct.unpack_from("<II", data, dd_off + 14 * 8)
        if not clr_rva or clr_size < 72:
            return None
        sec_off = opt_off + opt_size
        sec_end = sec_off + num_sections * 40
        if num_sections == 0 or sec_end > len(data):
            return None
        sections = []
        for i in range(num_sections):
            vsize, va, raw_size, raw_ptr = struct.unpack_from("<IIII", data, sec_off + i * 40 + 8)
            sections.append((va, raw_ptr, raw_size))

        def rva_to_off(rva, size):
            for va, raw_ptr, raw_size in sections:
                if va <= rva and (rva - va) + size <= raw_size:
                    off = raw_ptr + (rva - va)
                    if off >= sec_end and off + size <= len(data):
                        return off
            return None

        clr_off = rva_to_off(clr_rva, 72)
        if clr_off is None:
            return None
        meta_rva, meta_size = struct.unpack_from("<II", data, clr_off + 8)
        meta_off = rva_to_off(meta_rva, meta_size)
        if meta_off is None or meta_size < 20 or data[meta_off:meta_off + 4] != b"BSJB":
            return None
        ver_len = struct.unpack_from("<I", data, meta_off + 12)[0]
        pos = meta_off + 16 + ((ver_len + 3) & ~3)
        meta_end = meta_off + meta_size
        if pos + 4 > meta_end:
            return None
        _flags, num_streams = struct.unpack_from("<HH", data, pos)
        pos += 4
        streams = {}
        for _ in range(num_streams):
            if pos + 8 > meta_end:
                return None
            s_off, s_size = struct.unpack_from("<II", data, pos)
            pos += 8
            end = data.find(b"\x00", pos, meta_end)
            if end < 0:
                return None
            s_name = data[pos:end].decode("ascii", errors="strict")
            if s_name in streams or s_off + s_size > meta_size:
                return None
            streams[s_name] = (meta_off + s_off, s_size)
            rel_next = (end - meta_off) + 1
            pos = meta_off + ((rel_next + 3) & ~3)

        if "#GUID" not in streams or "#Strings" not in streams:
            return None
        guid_off, guid_size = streams["#GUID"]
        str_off, str_size = streams["#Strings"]
        if guid_size != 16:
            return None
        if not (guid_off + guid_size <= str_off or str_off + str_size <= guid_off):
            return None

        mvid_bytes = bytes(data[guid_off:guid_off + 16])
        mvid_ascii = str(uuid.UUID(bytes_le=mvid_bytes)).upper().encode("ascii")
        strings_slice = bytes(data[str_off:str_off + str_size])
        prefix = b"<PrivateImplementationDetails>{"
        needle = prefix + mvid_ascii + b"}\x00"
        first = strings_slice.find(needle)
        if first < 0 or strings_slice.find(needle, first + 1) >= 0:
            return None

        normalized = bytearray(data)
        normalized[pe_off + 8:pe_off + 12] = b"\x00\x00\x00\x00"
        normalized[guid_off:guid_off + 16] = b"\x00" * 16
        uid_off = str_off + first + len(prefix)
        normalized[uid_off:uid_off + 36] = b"00000000-0000-0000-0000-000000000000"
        return hashlib.sha256(normalized).hexdigest()
    except (struct.error, ValueError, UnicodeDecodeError):
        return None


def _is_verified_controller_file(file_cf, data):
    """Return True iff data matches an independently verified immutable Frontier controller release digest."""
    static_allowed = VERIFIED_STOCK_CONTROLLER_HASHES.get(file_cf)
    if static_allowed:
        return hashlib.sha256(data).hexdigest() in static_allowed
    compiled_allowed = VERIFIED_STOCK_COMPILED_CONTROLLER_HASHES.get(file_cf)
    if compiled_allowed:
        normalized_sha = _normalized_cli_assembly_sha256(data)
        return normalized_sha is not None and normalized_sha in compiled_allowed
    return False


def _stock_lord_manifests():
    """Return verified immutable (filename_cf, sha256) manifests per retired lord from the pinned Six Keeps release."""
    import steam_scenarios

    retired_cf = {name.casefold() for name in RETIRED_LORDS}
    bundle = steam_scenarios.BUNDLE
    try:
        if not bundle.is_file() or is_reparse_point(bundle):
            return {}
        payload = bundle.read_bytes()
        if hashlib.sha256(payload).hexdigest() != steam_scenarios.RELEASE:
            return {}
        with zipfile.ZipFile(io.BytesIO(payload)) as archive:
            infos = archive.infolist()
            raw_names = [info.filename for info in infos]
            if len(raw_names) != len(set(raw_names)):
                return {}
            file_members = {info.filename for info in infos if not info.is_dir()}
            if "manifest.json" not in file_members:
                return {}
            raw_manifest = _loads_strict_json(archive.read("manifest.json"))
            if not isinstance(raw_manifest, dict):
                return {}
            grouped = {}
            seen_names = {}
            manifest_retired = set()
            for member, digest in raw_manifest.items():
                if not isinstance(member, str) or not isinstance(digest, str) or not SHA256_RE.fullmatch(digest):
                    return {}
                if member not in file_members:
                    return {}
                parts = member.split("/")
                if len(parts) >= 3 and parts[0].casefold() == "profile" and parts[1].casefold() == "customlords":
                    lord_cf = parts[2].casefold()
                    if lord_cf in retired_cf:
                        if len(parts) != 4 or parts[0] != "profile" or parts[1] != "CustomLords" or not parts[2] or not parts[3]:
                            return {}
                        file_cf = parts[3].casefold()
                        lord_seen = seen_names.setdefault(lord_cf, set())
                        if file_cf in lord_seen:
                            return {}
                        lord_seen.add(file_cf)
                        manifest_retired.add(member)
                        grouped.setdefault(lord_cf, set()).add((file_cf, digest))
            archive_retired = set()
            for member in file_members:
                parts = member.split("/")
                if len(parts) >= 3 and parts[0].casefold() == "profile" and parts[1].casefold() == "customlords":
                    if parts[2].casefold() in retired_cf:
                        archive_retired.add(member)
            if archive_retired != manifest_retired:
                return {}
            for member in manifest_retired:
                if hashlib.sha256(archive.read(member)).hexdigest() != raw_manifest[member]:
                    return {}
    except (OSError, KeyError, ValueError, RecursionError, zipfile.BadZipFile):
        return {}
    return {lord_cf: {frozenset(entries)} for lord_cf, entries in grouped.items() if entries}


def _mark_migration_completed(game, profile, backup_id):
    if not isinstance(backup_id, str) or not MIGRATION_ID_RE.fullmatch(backup_id):
        return
    for base in (game, profile):
        migration_dir = base / STORE / "frontier-migrations" / backup_id
        try:
            if not migration_dir.is_dir() or is_reparse_point(migration_dir) or migration_dir.resolve() != migration_dir:
                continue
            marker = migration_dir / MIGRATION_COMPLETED
            if is_reparse_point(marker):
                continue
            if marker.is_file() and marker.read_bytes() == b"completed\n":
                continue
            with tempfile.NamedTemporaryFile(dir=migration_dir, delete=False) as stream:
                temp = Path(stream.name)
            try:
                temp.write_bytes(b"completed\n")
                os.replace(temp, marker)
            finally:
                temp.unlink(missing_ok=True)
        except OSError:
            pass


def _lock_and_verify_game_migration(entry, txn):
    """Lock and verify every file and directory in a completed game migration inside txn, returning (files, dirs) or None."""
    walk_failed = False

    def on_error(_err):
        nonlocal walk_failed
        walk_failed = True

    allowed_dir_prefixes = {
        ACTIVE_CONTROLLER_PREFIX[:i] for i in range(len(ACTIVE_CONTROLLER_PREFIX) + 1)
    } | {
        PARKED_CONTROLLER_PREFIX[:i] for i in range(len(PARKED_CONTROLLER_PREFIX) + 1)
    }
    seen_layouts = set()
    completed_seen = False
    files_checked = 0
    locked_handles = []
    dir_entries = []
    try:
        for current, dirs, files in os.walk(entry, followlinks=False, onerror=on_error):
            if walk_failed:
                return None
            current_path = Path(current)
            if is_reparse_point(current_path):
                return None
            rel_dir = tuple(p.casefold() for p in current_path.relative_to(entry).parts)
            if rel_dir not in allowed_dir_prefixes:
                return None
            dir_entries.append(txn.open_dir(current_path))
            for d in dirs:
                if is_reparse_point(current_path / d):
                    return None
                if rel_dir + (d.casefold(),) not in allowed_dir_prefixes:
                    return None
            for filename in files:
                file_path = current_path / filename
                if is_reparse_point(file_path):
                    return None
                hf, info = txn.open_file(file_path)
                locked_handles.append((hf, info))
                if rel_dir == () and filename == MIGRATION_COMPLETED:
                    data = read_locked_handle_bytes(txn.kernel, hf, info, max_bytes=64)
                    if data != b"completed\n":
                        return None
                    completed_seen = True
                    continue
                rel_parts = rel_dir + (filename.casefold(),)
                if len(rel_parts) == len(ACTIVE_CONTROLLER_PREFIX) + 1 and rel_parts[:-1] == ACTIVE_CONTROLLER_PREFIX:
                    seen_layouts.add("active")
                elif len(rel_parts) == len(PARKED_CONTROLLER_PREFIX) + 1 and rel_parts[:-1] == PARKED_CONTROLLER_PREFIX:
                    seen_layouts.add("parked")
                else:
                    return None
                data = read_locked_handle_bytes(txn.kernel, hf, info, max_bytes=MAX_CONTROLLER_BINARY_BYTES)
                if data is None or not _is_verified_controller_file(rel_parts[-1], data):
                    return None
                files_checked += 1
    except OSError:
        return None
    if walk_failed or not completed_seen or files_checked == 0 or len(seen_layouts) != 1:
        return None
    return locked_handles, dir_entries


def _lock_and_verify_profile_migration(entry, stock_lords, txn):
    """Lock and verify every file and directory in a completed profile migration inside txn, returning (files, dirs) or None."""
    walk_failed = False

    def on_error(_err):
        nonlocal walk_failed
        walk_failed = True

    lord_dirs_seen = set()
    lord_files = {}
    completed_seen = False
    locked_handles = []
    dir_entries = []
    try:
        for current, dirs, files in os.walk(entry, followlinks=False, onerror=on_error):
            if walk_failed:
                return None
            current_path = Path(current)
            if is_reparse_point(current_path):
                return None
            rel_dir = tuple(p.casefold() for p in current_path.relative_to(entry).parts)
            if len(rel_dir) > 2 or (len(rel_dir) >= 1 and rel_dir[0] != "customlords"):
                return None
            dir_entries.append(txn.open_dir(current_path))
            if len(rel_dir) == 2:
                lord_dirs_seen.add(rel_dir[1])
            for d in dirs:
                if is_reparse_point(current_path / d):
                    return None
                child_rel = rel_dir + (d.casefold(),)
                if len(child_rel) > 2 or child_rel[0] != "customlords":
                    return None
            for filename in files:
                file_path = current_path / filename
                if is_reparse_point(file_path):
                    return None
                hf, info = txn.open_file(file_path)
                locked_handles.append((hf, info))
                if rel_dir == () and filename == MIGRATION_COMPLETED:
                    data = read_locked_handle_bytes(txn.kernel, hf, info, max_bytes=64)
                    if data != b"completed\n":
                        return None
                    completed_seen = True
                    continue
                if len(rel_dir) != 2 or rel_dir[0] != "customlords":
                    return None
                lord_cf = rel_dir[1]
                if lord_cf not in stock_lords:
                    return None
                data = read_locked_handle_bytes(txn.kernel, hf, info)
                if data is None:
                    return None
                file_hash = hashlib.sha256(data).hexdigest()
                lord_files.setdefault(lord_cf, set()).add((filename.casefold(), file_hash))
    except OSError:
        return None
    if walk_failed or not completed_seen or not lord_dirs_seen or set(lord_files) != lord_dirs_seen:
        return None
    if not all(frozenset(items) in stock_lords.get(lord_cf, ()) for lord_cf, items in lord_files.items()):
        return None
    return locked_handles, dir_entries


def runtime_files(game, loader=None):
    files = get_loader(loader)
    for (_, name), payload in files.items():
        target = game / name
        if not target.exists() or target.read_bytes() == payload:
            continue
        if name == "doorstop_config.ini":
            config = configparser.ConfigParser(interpolation=None)
            config.read(target, encoding="utf-8-sig")
            if (config.getboolean("General", "enabled", fallback=False) and
                config.get("General", "target_assembly", fallback="").replace("\\", "/").lower()
                    == "bepinex/core/bepinex.preloader.dll"):
                continue
        raise ValueError("The existing BepInEx setup differs from the supported 5.4.23.4 runtime. Check " + str(target))
    return files


def payloads(mod, game, stage, runtime):
    if mod.key == "terrain":
        for (_, name), contents in runtime.items():
            if name.startswith("BepInEx/core/"):
                ref = stage / name
                ref.parent.mkdir(parents=True, exist_ok=True)
                ref.write_bytes(contents)
        assembly = stage / "LargeTerrainEditor.dll"
        compile_plugin(game / DATA, stage / "BepInEx/core", assembly)
        return {(0, ""): assembly.read_bytes()}
    # Revalidate the selected package if it changed while the window was open.
    if mod.source.is_dir():
        is_pack = mod.key == "hard-lords"
        if lord_folder(mod.source, hard_lords=is_pack) != mod:
            raise ValueError("The lord folder changed. Refresh the library and try again.")
        files = {}
        for index, unit in enumerate(mod.units):
            folder = mod.source / unit.name if is_pack else mod.source
            for name in unit.files:
                files[index, name] = (folder / name).read_bytes()
        return files
    if package(mod.source, hard_lords=mod.key == "hard-lords") != mod:
        raise ValueError("The package contents changed. Refresh the library and try again.")
    if mod.source.suffix.lower() == ".dll":
        return {(0, mod.source.name): mod.source.read_bytes()}
    with zipfile.ZipFile(mod.source) as archive:
        return {(index, name): archive.read(member) for index, name, member in mod.members}


class Installation:
    def __init__(self, game, profile=None, loader=None):
        self.game = Path(game).resolve()
        self.profile = (profile or default_profile()).resolve()
        self.bases = {"game": self.game, "lords": self.profile}
        self.loader = loader

    def paths(self, mod, unit):
        base = self.bases[unit.area]
        live_root = base / "CustomLords" if unit.area == "lords" else base
        active = live_root / unit.name
        parked = base / captain.parked_unit_path(unit.owner or mod.key, unit.name, STORE)
        if mod.key == "frontier-lords" and unit.area == "lords" and not active.exists() and not parked.exists():
            previous = list((base / STORE / "disabled").glob("*/" + unit.name))
            if len(previous) > 1:
                raise ValueError("Multiple disabled copies need attention: " + unit.name)
            if previous:
                parked = previous[0]
        for path in (active, parked):
            if path.resolve() != path:
                raise ValueError("A linked mod path needs manual attention: " + str(path))
        return active, parked

    def receipt(self, mod, index):
        base = self.bases[mod.units[index].area]
        unit = mod.units[index]
        path = base / STORE / "installed" / (unit.owner or mod.key) / str(0 if unit.owner else index)
        if path.resolve() != path:
            raise ValueError("The mod record is a link: " + str(path))
        return path

    def unit_state(self, mod, unit):
        active, parked = self.paths(mod, unit)
        if active.exists() and parked.exists():
            return "Conflict"
        if not active.exists() and not parked.exists():
            return "Available"
        path = active if active.exists() else parked
        if unit.files:
            complete = path.is_dir() and all((path / name).is_file() for name in unit.files)
        else:
            complete = path.is_file()
        if not complete:
            return "Incomplete"
        return "Enabled" if path == active else "Disabled"

    def status(self, mod):
        if not mod.units:
            return "Ready"
        states = set()
        for index, unit in enumerate(mod.units):
            state = self.unit_state(mod, unit)
            if mod.key != "frontier-lords" and (unit.owner or mod.key).startswith(("import-", "source-lord-")) and state != "Available" and not self.receipt(mod, index).is_file():
                return "Conflict"
            states.add(state)
        if mod.key == "frontier-lords":
            if "Conflict" in states:
                return "Conflict"
            for unit in mod.units:
                if any(path.exists() and not path.is_dir() for path in self.paths(mod, unit)):
                    return "Conflict"
            plugin = mod.units[-1]
            active, parked = self.paths(mod, plugin)
            binary = (active if active.is_dir() else parked) / "CaptainDuel.dll"
            if ("Incomplete" in states or self.retired_paths() or
                    (binary.is_file() and file_version(binary) < tuple(map(int, captain.PLUGIN_VERSION.split("."))))):
                return "Update available"
        for problem in ("Conflict", "Incomplete"):
            if problem in states:
                return problem
        return states.pop() if len(states) == 1 else "Mixed"

    def change(self, mod, enable):
        check_game(self.game)
        if not mod.units:
            raise ValueError("Use Run skirmish for this standalone tool.")
        with exclusive(self.profile):
            self._change_locked(mod, enable)

    def _change_locked(self, mod, enable):
        from lobby_sync import require_profile_transaction_ready
        require_profile_transaction_ready(self, check_closed=require_closed)
        with ExitStack() as cleanup:
            self._last_migration_id = None
            moves = self._stage_change(mod, enable, cleanup)
            completed = []
            try:
                for src, dest in moves:
                    dest.parent.mkdir(parents=True, exist_ok=True)
                    src.rename(dest)
                    completed.append((src, dest))
                # Steam can launch directly after a roster change. An existing
                # lobby bridge must offer the same profiles as the new picker.
                if mod.key == "frontier-lords":
                    from lobby_sync import BRIDGE, snapshot
                    if (self.game / "BepInEx/plugins" / BRIDGE).is_file():
                        snapshot(self, Path(cleanup.enter_context(tempfile.TemporaryDirectory(
                            dir=self.game / STORE))), completed)
            except BaseException:
                for src, dest in reversed(completed):
                    dest.rename(src)
                raise
            if mod.key == "frontier-lords":
                _mark_migration_completed(self.game, self.profile, self._last_migration_id)
                try:
                    self.prune_frontier_migrations(preserve_id=self._last_migration_id)
                except OSError:
                    pass

    def prune_frontier_migrations(self, max_backups=MAX_MIGRATION_BACKUPS, preserve_id=None):
        """Retain bounded completed verified-release frontier-migrations backups using atomic handle-bound deletion."""
        if max_backups < 0:
            raise ValueError("max_backups must be non-negative.")
        if os.name != "nt":
            return 0
        try:
            kernel = _win32_file_lock_api()
        except OSError:
            return 0
        stock_lords = None
        removed = 0
        for area, base in (("game", self.game), ("lords", self.profile)):
            root = base / STORE / "frontier-migrations"
            try:
                if not root.is_dir() or root.resolve() != root or is_reparse_point(root):
                    continue
                entries = list(root.iterdir())
            except OSError:
                continue
            if area == "lords" and stock_lords is None:
                stock_lords = _stock_lord_manifests()
            candidates = []
            for entry in entries:
                if not MIGRATION_ID_RE.fullmatch(entry.name) or entry.name == preserve_id:
                    continue
                try:
                    if not entry.is_dir() or is_reparse_point(entry) or entry.resolve() != entry:
                        continue
                    mtime = entry.stat().st_mtime
                except OSError:
                    continue
                candidates.append((mtime, entry.name, entry))
            candidates.sort(key=lambda item: (item[0], item[1]), reverse=True)
            try:
                preserved_here = bool(preserve_id and (root / preserve_id).is_dir())
            except OSError:
                preserved_here = False
            keep_other = max(0, max_backups - (1 if preserved_here else 0))
            verified_seen = 0
            for _, _, entry in candidates:
                try:
                    with ExitStack() as watch_stack, DeleteTransaction(kernel=kernel) as txn:
                        watch = watch_directory_tree(kernel, watch_stack, entry, subtree=True)
                        if watch is None:
                            continue
                        if area == "lords":
                            verified = _lock_and_verify_profile_migration(entry, stock_lords, txn)
                        else:
                            verified = _lock_and_verify_game_migration(entry, txn)
                        if verified is None or not directory_watch_clean(kernel, watch):
                            continue
                        verified_seen += 1
                        if verified_seen <= keep_other:
                            continue
                        locked_handles, dir_entries = verified
                        if txn.commit_delete(files=locked_handles, dirs=dir_entries, watch=watch):
                            removed += 1
                except OSError:
                    continue
        return removed

    def _stage_change(self, mod, enable, cleanup):
        if mod.key == "frontier-lords":
            return self._stage_frontier(mod, enable, cleanup)
        status = self.status(mod)
        if status in {"Conflict", "Incomplete"}:
            raise ValueError("Check these mod paths for missing files, an existing unmanaged copy, or both "
                             "an active and disabled copy:\n" +
                             "\n".join(str(path) for u in mod.units for path in self.paths(mod, u) if path.exists()))
        if not enable and status in {"Available", "Disabled"}:
            return []
        if enable and mod.key == "terrain":
            native = self.game / DATA / "Plugins/x86_64/CrusaderDE.dll"
            if hashlib.sha256(native.read_bytes()).hexdigest() != NATIVE_SHA256:
                raise ValueError(mod.title + " requires Windows Crusader DE 2.8.2.")
        stage = Path(cleanup.enter_context(tempfile.TemporaryDirectory(prefix="crusader-build-")))
        runtime = runtime_files(self.game) if enable and mod.plugin else {}
        states = [self.unit_state(mod, unit) for unit in mod.units]
        data = payloads(mod, self.game, stage, runtime) if enable and "Available" in states else {}
        # Stage on each destination volume. Every commit is a same-volume,
        # non-overwriting Windows rename, even with Steam on another drive.
        staging = {}
        moves = []

        def staged(area, name):
            if area not in staging:
                folder = self.bases[area] / STORE
                if folder.resolve() != folder:
                    raise ValueError("The staging folder is a link: " + str(folder))
                folder.mkdir(parents=True, exist_ok=True)
                staging[area] = Path(cleanup.enter_context(tempfile.TemporaryDirectory(dir=folder)))
            return staging[area] / name

        for (_, name), contents in runtime.items():
            target = self.game / name
            if target.resolve() != target:
                raise ValueError("The runtime path is a link: " + str(target))
            if not target.exists():
                pending = staged("game", "runtime/" + name)
                pending.parent.mkdir(parents=True, exist_ok=True)
                pending.write_bytes(contents)
                moves.append((pending, target))
        for i, (unit, state) in enumerate(zip(mod.units, states)):
            active, parked = self.paths(mod, unit)
            if enable and state == "Available":
                source = staged(unit.area, str(i))
                for name in unit.files or ("",):
                    file = source / name if name else source
                    file.parent.mkdir(parents=True, exist_ok=True)
                    file.write_bytes(data[i, name])
                moves.append((source, active))
                if (unit.owner or mod.key).startswith(("import-", "source-lord-")):
                    receipt = self.receipt(mod, i)
                    if not receipt.exists():
                        record = staged(unit.area, "record-" + str(i))
                        record.write_text(unit.name if unit.owner else mod.source.name, encoding="utf-8")
                        moves.append((record, receipt))
            elif enable and state == "Disabled":
                moves.append((parked, active))
            elif not enable and state == "Enabled":
                moves.append((active, parked))
        if enable and mod.plugin:
            self.check_duplicate_plugins(mod)
        return moves

    def retired_paths(self):
        """Find legacy picker profiles and controller copies, preserving other mods."""
        retired = []
        names = {name.casefold() for name in RETIRED_LORDS}
        root = self.profile / "CustomLords"
        if root.resolve() != root:
            raise ValueError("The custom lord directory is linked: " + str(root))
        for entry in root.iterdir() if root.is_dir() else ():
            profiles = list(entry.rglob("*.lordjson")) if entry.is_dir() else [entry]
            matching = [path for path in profiles
                        if path.suffix.casefold() == ".lordjson" and path.stem.casefold() in names]
            if matching:
                retired.extend([entry] if len(matching) == len(profiles) else matching)
        plugins = self.game / "BepInEx/plugins"
        controller = plugins / "CaptainDuel"
        for path in plugins.rglob("*") if plugins.is_dir() else ():
            if (not path.is_file() or controller in path.parents or
                    (plugins / "SixKeepsSteam") in path.parents):
                continue
            if path.name.casefold() in {"marchmarshal.dll", "marchmarshalpeer.exe", "captainduel.dll", "captainpeer.exe", "frontierdefences.dll"}:
                retired.append(path)
                survey = path.with_name("CastleSurvey.exe")
                if path.name.casefold() == "frontierdefences.dll" and survey.is_file():
                    retired.append(survey)
        for path in retired:
            if path.resolve() != path:
                raise ValueError("A legacy mod path is linked: " + str(path))
        return retired

    def _stage_frontier(self, mod, enable, cleanup):
        status = self.status(mod)
        if status == "Conflict":
            raise ValueError("Resolve the active and disabled copies or linked files before changing Frontier Lords.")
        moves = []
        staging = {}
        backup_id = uuid.uuid4().hex
        self._last_migration_id = backup_id

        def staged(area, name, data):
            if area not in staging:
                folder = self.bases[area] / STORE
                if folder.resolve() != folder:
                    raise ValueError("The staging folder is linked: " + str(folder))
                folder.mkdir(parents=True, exist_ok=True)
                staging[area] = Path(cleanup.enter_context(tempfile.TemporaryDirectory(dir=folder)))
            pending = staging[area] / name
            pending.parent.mkdir(parents=True, exist_ok=True)
            pending.write_bytes(data)
            return pending

        def archive(path, area):
            base = self.bases[area]
            backup = base / STORE / "frontier-migrations" / backup_id / path.relative_to(base)
            if backup.resolve() != backup:
                raise ValueError("The Frontier backup path is linked: " + str(backup))
            moves.append((path, backup))

        if not enable:
            for unit in mod.units:
                active, parked = self.paths(mod, unit)
                if active.exists():
                    moves.append((active, parked))
            return moves
        native = self.game / DATA / "Plugins/x86_64/CrusaderDE.dll"
        if hashlib.sha256(native.read_bytes()).hexdigest() != NATIVE_SHA256:
            raise ValueError("Frontier Lords requires Windows Crusader DE 2.8.2.")
        if frontier_lords(mod.source) != mod:
            raise ValueError("The Frontier pack changed. Refresh the library.")
        runtime = runtime_files(self.game, self.loader)
        for (_, name), contents in runtime.items():
            target = self.game / name
            if target.resolve() != target:
                raise ValueError("The runtime path is linked: " + str(target))
            if not target.exists():
                moves.append((staged("game", "runtime/" + name, contents), target))
        retired = self.retired_paths()
        for path in retired:
            archive(path, "lords" if self.profile / "CustomLords" in path.parents else "game")
        plugin = mod.units[-1]
        active, parked = self.paths(mod, plugin)
        existing = active if active.exists() else parked
        binary = existing / "CaptainDuel.dll"
        upgrade = (not all((existing / name).is_file() for name in plugin.files) or
                   file_version(binary) < tuple(map(int, captain.PLUGIN_VERSION.split("."))))
        binaries = dict(runtime)
        if upgrade:
            build = Path(cleanup.enter_context(tempfile.TemporaryDirectory(prefix="frontier-build-")))
            captain.build(self.game / DATA, binaries, build)
        for index, unit in enumerate(mod.units):
            active, parked = self.paths(mod, unit)
            existing = active if active.exists() else parked
            new_unit = not existing.exists()
            for name in unit.files:
                target = existing / name
                if target.resolve() != target or (target.exists() and not target.is_file()):
                    raise ValueError("Check this Frontier file: " + str(target))
                if unit.area == "lords":
                    if target.exists():
                        continue  # Preserve edited profiles, castles and portraits.
                    contents = (mod.roster[index] / name).read_bytes()
                elif upgrade:
                    contents = binaries["game", unit.name + "/" + name]
                    if target.exists():
                        if target.read_bytes() == contents:
                            continue
                        archive(target, unit.area)
                else:
                    continue
                pending = staged(unit.area, str(index) + "/" + name, contents)
                if not new_unit:
                    moves.append((pending, target))
            if new_unit:
                moves.append((staging[unit.area] / str(index), active))
            elif not active.exists():
                # Files were staged under the old parked location so the directory
                # can be restored intact, including player-created files.
                moves.append((parked, active))
            if unit.area == "lords":
                receipt = self.receipt(mod, index)
                if not receipt.exists():
                    record = staged(unit.area, "receipt-" + str(index), unit.name.encode())
                    moves.append((record, receipt))
        self.check_duplicate_plugins(mod, retired)
        return moves

    def check_duplicate_plugins(self, mod, ignored=()):
        for unit in mod.units:
            if unit.area != "game":
                continue
            target, _ = self.paths(mod, unit)
            names = {Path(name).name.casefold() for name in unit.files or (unit.name,) if name.lower().endswith(".dll")}
            for dll in (self.game / "BepInEx/plugins").rglob("*.dll"):
                if dll not in ignored and dll.name.casefold() in names and dll != target and target not in dll.parents:
                    raise ValueError("A DLL with the same name is already active: " + str(dll))

    def launch(self):
        from lobby_sync import prepare_locked, require_profile_transaction_ready, session_file
        check_game(self.game)
        with exclusive(self.profile):
            require_profile_transaction_ready(self, check_closed=require_closed, allow_self_pending=True)
            if not session_file(self).exists():
                frontier = next((m for m in library()[0] if m.key == "frontier-lords"), None)
                if frontier and all(self.unit_state(frontier, u) == "Enabled" for u in frontier.units[:-1]):
                    if self.unit_state(frontier, frontier.units[-1]) == "Available" or self.status(frontier) == "Update available":
                        self._change_locked(frontier, True)
            prepare_locked(self, check_closed=require_closed)
            return subprocess.Popen([str(self.game / GAME_EXE)], cwd=self.game)
