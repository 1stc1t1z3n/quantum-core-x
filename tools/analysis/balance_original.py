#!/usr/bin/env python3
"""Aggregated balance numbers for docs/design/game-loop-e-balanceamento.md.

Reads the original server data from a path OUTSIDE the repo and prints only aggregates
(sums, means per level band, model results). It copies no table or file into the repo
(CLAUDE.md rule 9). Standard library only.

    python -I tools/analysis/balance_original.py \
        --ulthar <recursos>/ulthar-sf-v2/extracted \
        [--skilltable <client locale>/skilltable.txt] [--kills-per-min 6]

The model and its assumptions are explained in the design doc (sections 2 to 4).
"""
import argparse
import ast
import math
import os
import re
import sys

# ---------------------------------------------------------------- parsing helpers


def read(path):
    with open(path, "rb") as f:
        return f.read().decode("latin-1")


def c_array(src, name):
    """Integers of a C array initialiser `name[...] = { ... };`, comments stripped."""
    src = re.sub(r"//[^\n]*|/\*.*?\*/", "", src, flags=re.S)
    m = re.search(re.escape(name) + r"\s*\[[^\]]*\]\s*=\s*\{(.*?)\};", src, re.S)
    if not m:
        raise SystemExit(f"array {name} not found")
    return [int(x) for x in re.findall(r"-?\d+", m.group(1))]


def tsv(path):
    lines = read(path).splitlines()
    head = lines[0].split("\t")
    for line in lines[1:]:
        cols = line.split("\t")
        if cols and cols[0].strip().isdigit():
            yield dict(zip(head, cols)), cols


def num(s, default=0):
    try:
        return int(float(s))
    except (TypeError, ValueError):
        return default


# ---------------------------------------------------------------- safe formula evaluator
# Skill formulas are data from an untrusted file: evaluated with a whitelist, never eval().

_OPS = {ast.Add: lambda a, b: a + b, ast.Sub: lambda a, b: a - b, ast.Mult: lambda a, b: a * b,
        ast.Div: lambda a, b: a / b if b else 0.0}
_FUNCS = {"floor": math.floor, "min": min, "max": max, "sqrt": math.sqrt,
          "number": lambda a, b: (a + b) / 2.0}  # number(a,b) = uniform draw, mean used


def formula(expr, env):
    def ev(n):
        if isinstance(n, ast.Expression):
            return ev(n.body)
        if isinstance(n, ast.Constant) and isinstance(n.value, (int, float)):
            return float(n.value)
        if isinstance(n, ast.BinOp) and type(n.op) in _OPS:
            return _OPS[type(n.op)](ev(n.left), ev(n.right))
        if isinstance(n, ast.UnaryOp) and isinstance(n.op, (ast.USub, ast.UAdd)):
            v = ev(n.operand)
            return -v if isinstance(n.op, ast.USub) else v
        if isinstance(n, ast.Name):
            return float(env.get(n.id, 0.0))
        if isinstance(n, ast.Call) and isinstance(n.func, ast.Name) and n.func.id in _FUNCS:
            return float(_FUNCS[n.func.id](*[ev(a) for a in n.args]))
        raise ValueError(f"not allowed in formula: {ast.dump(n)[:60]}")
    if not expr.strip():
        return 0.0
    return ev(ast.parse(expr.strip(), mode="eval"))


# ---------------------------------------------------------------- original rules (from server_src, own wording)

RANKS = ["PAWN", "S_PAWN", "KNIGHT", "S_KNIGHT", "BOSS", "KING"]


def delta_pct(table, me, victim):
    return table[max(0, min(victim + 15 - me, len(table) - 1))]


class Original:
    def __init__(self, root):
        src = read(os.path.join(root, "server_src/src/game/src/constants.cpp"))
        self.exp = c_array(src, "exp_table_common")            # exp_table[level] = exp to next level
        self.delta = c_array(src, "aiPercentByDeltaLev_euckr")
        self.delta_boss = c_array(src, "aiPercentByDeltaLevForBoss_euckr")
        self.gold_pct = c_array(src, "MobRankStats")             # one int per rank
        stones = c_array(src, "aStoneDrop")                      # mob, pct, +0..+4
        self.stone_drop = {stones[i]: (stones[i + 1], stones[i + 2:i + 7]) for i in range(0, len(stones), 7)}
        share = os.path.join(root, "server_game/server/share")
        self.locale = os.path.join(share, "locale/english")
        self.mobs = {}
        for row, _ in tsv(os.path.join(share, "conf/mob_proto.txt")):
            self.mobs[num(row["VNUM"])] = dict(
                rank=RANKS.index(row["RANK"]) if row["RANK"] in RANKS else 0, type=row["TYPE"],
                level=num(row["LEVEL"]), hp=num(row["MAX_HP"]), exp=num(row["EXP"]),
                gmin=num(row["GOLD_MIN"]), gmax=num(row["GOLD_MAX"]), st=num(row["ST"]),
                dx=num(row["DX"]), ht=num(row["HT"]), def_=num(row["DEF"]),
                dmin=num(row["DAMAGE_MIN"]), dmax=num(row["DAMAGE_MAX"]))
        self.items = {}
        for _, c in tsv(os.path.join(share, "conf/item_proto.txt")):
            self.items[num(c[0])] = dict(type=c[2], sub=c[3], anti=c[5], gold=num(c[9]), shop=num(c[10]),
                                         ltype=c[14], lval=num(c[15]), v=[num(x) for x in c[24:30]])

    def next_exp(self, level):
        return self.exp[level] if level < len(self.exp) else 0

    # gold per kill: chance by rank and level delta, mean amount, 1% "ten piles" path (x10)
    def gold_per_kill(self, me, mob):
        tbl = self.delta_boss if mob["rank"] >= 4 else self.delta
        p = min(100, self.gold_pct[mob["rank"]]) * delta_pct(tbl, me, mob["level"]) / 100 / 100
        mean = (mob["gmin"] + mob["gmax"]) / 2
        return min(1.0, p) * mean * (0.99 + 0.01 * 10)

    def exp_per_kill(self, me, mob, rate=1.0):
        e = mob["exp"] * delta_pct(self.delta, me, mob["level"]) / 100 * rate   # server rate before the cap
        return min(e, self.next_exp(me) / 10)                    # per-kill cap (next/10)


# ---------------------------------------------------------------- spawns per map

FIELD_MAPS = ["metin2_map_a1", "metin2_map_a3", "metin2_map_b1", "metin2_map_b3", "metin2_map_c1",
              "metin2_map_c3", "map_n_snowm_01", "metin2_map_n_desert_01", "metin2_map_n_flame_01",
              "map_n_threeway", "metin2_map_milgyo", "metin2_map_trent", "metin2_map_trent02",
              "metin2_map_WL_01", "metin2_map_nusluck01", "Metin2_map_CapeDragonHead",
              "metin2_map_dawnmistwood", "metin2_map_BayBlackSand", "metin2_map_Mt_Thunder",
              # open dungeons used as leveling spots (Grotto of Exile 1/2, Spider 1/2/3, Catacomb)
              "metin2_map_skipia_dungeon_01", "metin2_map_skipia_dungeon_02", "metin2_map_spiderdungeon",
              "metin2_map_spiderdungeon_02", "metin2_map_spiderdungeon_03", "metin2_map_devilcatacomb"]


def groups(path):
    """Group vnum -> [(member vnum, weight)]. group.txt rows are "n name vnum" (weight 1);
    group_group.txt rows are "n group_vnum probability"."""
    out, cur = {}, None
    for line in read(path).splitlines():
        p = line.split()
        if not p or p[0].startswith("//"):
            continue
        if p[0] == "Group":
            cur = []
        elif p[0] == "Vnum" and cur is not None:
            out[num(p[1])] = cur
        elif cur is not None and p[0] not in ("{", "}") and p[-1].isdigit():
            if p[0] == "Leader" or not p[1].isdigit():
                cur.append((num(p[-1]), 1.0))             # group member: "Leader name vnum" / "n name vnum"
            else:
                cur.append((num(p[1]), float(num(p[2], 1)) if len(p) > 2 else 1.0))
    return out


def resolve(kind, v, g, gg):
    """Mobs of one regen line, as [(mob vnum, expected count)], like regen.cpp: m = one mob,
    g/ga = a group from group.txt (all members), r = a group_group (one group drawn by weight)."""
    if kind.startswith("m"):
        return [(v, 1.0)]
    if kind.startswith("g"):
        return [(m, 1.0) for m, _ in g.get(v, [])]
    if kind.startswith("r"):
        subs = gg.get(v, [])
        total = sum(w for _, w in subs) or 1.0
        return [(m, w / total) for sub, w in subs for m, _ in g.get(sub, [])]
    return []                                              # e (exception), s (anywhere): not modelled


def map_spawns(orig, name):
    g = groups(os.path.join(orig.locale, "group.txt"))
    gg = groups(os.path.join(orig.locale, "group_group.txt"))
    counts = {}
    for fname in ("regen.txt", "stone.txt", "boss.txt"):
        path = os.path.join(orig.locale, "map", name, fname)
        if not os.path.exists(path):
            continue
        for line in read(path).splitlines():
            p = line.split("\t")
            kind = p[0].strip()
            if len(p) < 11 or kind.startswith("//") or not p[-1].strip().isdigit():
                continue
            for m, w in resolve(kind, num(p[-1]), g, gg):
                if m in orig.mobs:
                    counts[m] = counts.get(m, 0) + w
    return counts


# ---------------------------------------------------------------- PvE leveling model


def best_weapon(orig, level, subs, anti, refine):
    best = None
    for v, it in orig.items.items():
        if it["type"] != "ITEM_WEAPON" or it["sub"] not in subs or anti in it["anti"] or v % 10 != refine:
            continue
        if it["ltype"] == "LEVEL" and it["lval"] > level:
            continue
        score = (it["v"][3] + it["v"][4]) / 2 + it["v"][5] + (it["v"][1] + it["v"][2]) / 4
        if best is None or score > best[0]:
            best = (score, v, it)
    return best[2] if best else None


def best_armor(orig, level, anti, refine):
    best = None
    for v, it in orig.items.items():
        if it["type"] != "ITEM_ARMOR" or it["sub"] != "ARMOR_BODY" or anti in it["anti"] or v % 10 != refine:
            continue
        if it["ltype"] == "LEVEL" and it["lval"] > level:
            continue
        score = it["v"][1] + 2 * it["v"][5]
        if best is None or score > best[0]:
            best = (score, v, it)
    return best[2] if best else None


def attack_rating(adx, alv, vdx, vlv_bug):
    ar = min(90, (adx * 4 + alv * 2) // 6)
    er = min(90, (vdx * 4 + vlv_bug * 2) // 6)                 # original uses the ATTACKER level here
    return (ar + 210) / 300 - (er * 2 + 5) / (er + 95) * 0.3


def warrior_pve_hit(orig, level, mob):
    st = min(90, 6 + 2 * (level - 1))
    dx = min(90, 3 + (level - 1) // 2)
    w = best_weapon(orig, level, {"WEAPON_TWO_HANDED", "WEAPON_SWORD"}, "ANTI_MUSA", 5)
    wavg = (w["v"][3] + w["v"][4]) / 2 if w else 0
    atk = level * 2 + 2 * st
    fa = attack_rating(dx, level, mob["dx"], level)
    a = (atk + wavg * 2 - level * 2) * fa + level * 2 + (w["v"][5] * 2 if w else 0)
    d = mob["level"] + mob["ht"] + mob["def_"]
    return max(3.0, a - d)


def exp_rate(rates, lv):
    """rates = [(from_level, multiplier)] sorted; the last one at or below lv applies."""
    return [m for start, m in rates if start <= lv][-1] if rates else 1.0


def leveling(orig, max_level, kpm, hits_per_s, aoe, skill_mult, rates=()):
    maps = {n: map_spawns(orig, n) for n in FIELD_MAPS}
    rows = []
    for lv in range(1, max_level):
        best = fallback = None
        for name, cnt in maps.items():
            total = sum(c for m, c in cnt.items() if orig.mobs[m]["type"] == "MONSTER" and orig.mobs[m]["rank"] < 4)
            if not total:
                continue
            exp = gold = ttk = mlv = 0.0
            for m, c in cnt.items():
                mob = orig.mobs[m]
                if mob["type"] != "MONSTER" or mob["rank"] >= 4:
                    continue
                w = c / total
                exp += w * orig.exp_per_kill(lv, mob, exp_rate(rates, lv))
                gold += w * orig.gold_per_kill(lv, mob)
                ttk += w * mob["hp"] / (warrior_pve_hit(orig, lv, mob) * hits_per_s * skill_mult)
                mlv += w * mob["level"]
            per_min = min(kpm, 60.0 / (ttk / aoe + 3.0))        # 3 s overhead per kill (walk, loot)
            cand = (exp * per_min * 60, gold * per_min * 60, name, mlv, per_min)
            if fallback is None or mlv < fallback[3]:
                fallback = cand                                 # lowest map, if none passes the filter
            if mlv > lv + 8:                                    # too dangerous to farm solo
                continue
            if best is None or cand[0] > best[0]:
                best = cand
        best = best or fallback
        need = orig.next_exp(lv)
        if best is None or best[0] <= 0:
            rows.append((lv, need, 0, 0, "-", 0, 0, float("inf")))
            continue
        rows.append((lv, need, best[0], best[1], best[2], best[3], best[4], need / best[0]))
    return rows


# ---------------------------------------------------------------- PvP model (8 builds)

BUILDS = [  # name, job, anti flag, weapon subtypes, attack skill ids, att/def self buffs, stats st,dx,ht,iq
    ("Guerreiro corporal", 0, "ANTI_MUSA", {"WEAPON_TWO_HANDED"}, [1, 2, 5], [4], [], (90, 45, 85, 3)),
    ("Guerreiro mental", 0, "ANTI_MUSA", {"WEAPON_SWORD"}, [16, 17, 18, 20], [], [19], (90, 30, 100, 3)),
    ("Ninja adaga", 1, "ANTI_ASSASSIN", {"WEAPON_DAGGER"}, [31, 32, 33, 35], [], [], (80, 90, 55, 3)),
    ("Ninja arqueiro", 1, "ANTI_ASSASSIN", {"WEAPON_BOW"}, [46, 47, 48, 50], [], [], (55, 90, 80, 3)),
    ("Sura armas", 2, "ANTI_SURA", {"WEAPON_SWORD"}, [61, 62, 66], [63], [65], (90, 20, 65, 50)),
    ("Sura magia negra", 2, "ANTI_SURA", {"WEAPON_SWORD"}, [76, 77, 78, 80, 81], [], [79], (25, 20, 90, 90)),
    ("Xama dragao", 3, "ANTI_MUDANG", {"WEAPON_FAN"}, [91, 92, 93], [], [], (20, 30, 85, 90)),
    ("Xama cura", 3, "ANTI_MUDANG", {"WEAPON_BELL"}, [106, 107, 108], [111], [], (20, 30, 85, 90)),
]
START_HP = [600, 650, 650, 700]


def skilltable(path):
    out = {}
    for line in read(path).splitlines():
        c = line.split("\t")
        if c and c[0].isdigit() and len(c) > 15:
            out[int(c[0])] = dict(point=c[6], value=c[7], cooldown=c[11], flags=c[14])
    return out


def pvp(orig, skills, level, k, hits_per_s):
    p = []
    for name, job, anti, subs, atk_sk, att_buff, def_buff, (st, dx, ht, iq) in BUILDS:
        w = best_weapon(orig, level, subs, anti, 7)
        a = best_armor(orig, level, anti, 7)
        env = dict(lv=level, str=st, dex=dx, con=ht, iq=iq, k=k, chain=0)
        stat_atk = {0: 2 * st, 1: (4 * st + 2 * dx) // 3, 2: 2 * st, 3: (4 * st + 2 * iq) // 3}[job]
        att = level * 2 + stat_atk + sum(formula(skills[s]["value"], env) for s in att_buff if s in skills)
        armor = (a["v"][1] + 2 * a["v"][5]) if a else 0
        df = level + int(ht / 1.25) + armor + sum(formula(skills[s]["value"], env) for s in def_buff if s in skills)
        hp = START_HP[job] + 40 * (level - 1) + ht * 40         # random HP per level at its mean (40)
        p.append(dict(name=name, job=job, w=w, att=att, df=df, hp=hp, dx=dx, sk=atk_sk, env=env))

    def normal(att_p, vic, weapon_bonus=True):
        w = att_p["w"]
        wavg = (w["v"][3] + w["v"][4]) / 2 if w else 0
        fa = attack_rating(att_p["dx"], level, vic["dx"], level)
        return (att_p["att"] + wavg * 2 - level * 2) * fa + level * 2 + (w["v"][5] * 2 if w else 0)

    matrix = []
    for at in p:
        row = []
        for vic in p:
            base = normal(at, vic)
            hit = max(3.0, base - vic["df"])
            speed = hits_per_s * (2.0 if at["w"] and at["w"]["sub"] == "WEAPON_DAGGER" else 1.0)
            busy, sk_dps = 0.0, 0.0
            w = at["w"]
            mwep = ((w["v"][1] + w["v"][2]) / 2 + w["v"][5]) if w else 0
            env = dict(at["env"], atk=base, mwep=mwep, wep=((w["v"][3] + w["v"][4]) / 2 + w["v"][5]) if w else 0,
                       ar=attack_rating(at["dx"], level, vic["dx"], level), maxhp=at["hp"], def_=at["df"])
            for s in at["sk"]:
                if s not in skills:
                    continue
                sk = skills[s]
                dmg = -formula(sk["value"], env)
                if "USE_MELEE_DAMAGE" in sk["flags"]:
                    dmg -= vic["df"]                            # only melee skills subtract DEF
                cd = max(1.0, formula(sk["cooldown"], env))
                sk_dps += max(0.0, dmg) / cd
                busy += 1.0 / cd                                 # 1 s of cast per use
            dps = sk_dps + hit * speed * max(0.0, 1 - busy)
            row.append((dps, vic["hp"] / dps if dps else float("inf"), hit * speed))
        matrix.append(row)
    return p, matrix


# ---------------------------------------------------------------- sash cost (rates from docs/design/sistemas-do-client.md)


def sash_cost(cap=25):
    """Expected grade-1 sashes and yang for the first grade 4 and for a grade 4 at `cap` %."""
    from functools import lru_cache

    @lru_cache(None)
    def successes(a):  # grade 4 upgrade: uniform between a+1 and min(a+5, cap)
        if a >= cap:
            return 0.0
        opts = range(a + 1, min(a + 5, cap) + 1)
        return 1 + sum(successes(b) for b in opts) / len(opts)
    g1_per = (1 + 1 / 0.8) * (1 + 1 / 0.7) * (1 + 1 / 0.5)   # a failure only destroys the second sash
    yang_g2 = 100e3 / 0.8
    yang_g3 = 200e3 / 0.7 + (1 + 1 / 0.7) * yang_g2
    yang_g4 = 300e3 / 0.5 + (1 + 1 / 0.5) * yang_g3
    tries = sum(successes(a) for a in range(12, 20)) / 8 / 0.3
    return g1_per, yang_g4, (1 + tries) * g1_per, (1 + tries) * yang_g4 + tries * 500e3


# ---------------------------------------------------------------- report


def bands(orig, max_level):
    edges = [1, 10, 20, 30, 40, 50, 60, 70, 80, 90, 99, 105, 110, 115, max_level]
    out, cum = [], 0
    for a, b in zip(edges, edges[1:]):
        s = sum(orig.next_exp(lv) for lv in range(a, b))
        cum += s
        out.append((a, b, s, cum))
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--ulthar", required=True)
    ap.add_argument("--skilltable")
    ap.add_argument("--max-level", type=int, default=120)
    ap.add_argument("--kills-per-min", type=float, default=6.0)
    ap.add_argument("--hits-per-s", type=float, default=1.5)
    ap.add_argument("--aoe", type=float, default=2.5)
    ap.add_argument("--exp-rates", default="1:1", help="XP multipliers by level, e.g. 1:2.5,80:2")
    ap.add_argument("--skill-mult", type=float, default=1.5, help="DPS with skills / DPS of normal hits")
    a = ap.parse_args()
    o = Original(a.ulthar)

    print("## XP needed per level band (exp_table_common)")
    for lo, hi, s, cum in bands(o, a.max_level):
        print(f"{lo:>3}-{hi:<3} {s:>15,} cumulative {cum:>15,}")

    print("\n## Level-delta percentages (XP and drops), victim-me = -15..+15")
    print("normal:", o.delta)
    print("boss:  ", o.delta_boss)
    print("gold % by rank:", o.gold_pct)

    print(f"\n## Leveling model: kpm cap {a.kills_per_min}, {a.hits_per_s} hits/s, AoE x{a.aoe}, skills x{a.skill_mult}")
    rates = sorted((int(x.split(":")[0]), float(x.split(":")[1])) for x in a.exp_rates.split(","))
    rows = leveling(o, a.max_level, a.kills_per_min, a.hits_per_s, a.aoe, a.skill_mult, rates)
    cum_h, band_h, band_g, band_n = 0.0, {}, {}, {}
    for lv, need, xph, gph, name, mlv, kpm, h in rows:
        cum_h += h
        b = (lv - 1) // 10 * 10 + 1 if lv < 99 else (99 if lv < 105 else 105)
        band_h[b] = band_h.get(b, 0) + h
        band_g[b] = band_g.get(b, 0) + gph
        band_n[b] = band_n.get(b, 0) + 1
        if lv in (1, 10, 20, 30, 40, 50, 60, 70, 75, 80, 90, 98, 99, 104, 105, 110, 119):
            print(f"lv {lv:>3} map {name:<26} mob lv {mlv:5.1f} kills/min {kpm:4.1f} XP/h {xph:>12,.0f} "
                  f"gold/h {gph:>10,.0f} hours this level {h:7.2f} cumulative {cum_h:8.1f}")
    print("band hours / mean gold per hour:")
    for b in sorted(band_h):
        print(f"  from {b:>3}: {band_h[b]:8.1f} h  {band_g[b] / band_n[b]:>10,.0f} gold/h")
    to99 = sum(r[7] for r in rows if r[0] < 99)
    to105 = sum(r[7] for r in rows if r[0] < 105)
    print(f"hours to 99: {to99:.0f}  to 105: {to105:.0f}  to {a.max_level}: {cum_h:.0f}")
    print("hours to milestone: " + "  ".join(f"{m}: {sum(r[7] for r in rows if r[0] < m):.0f}"
                                            for m in (30, 50, 75, 90, 99)))
    print(f"gold created by one player to 90: {sum(r[3] * r[7] for r in rows if r[0] < 90):,.0f}  "
          f"to 99: {sum(r[3] * r[7] for r in rows if r[0] < 99):,.0f}")

    print("\n## Metins in field maps: spirit stone chance per kill, gold and HP")
    seen = set()
    for n in FIELD_MAPS:
        for m in map_spawns(o, n):
            mob = o.mobs[m]
            if mob["type"] == "STONE" and m not in seen:
                seen.add(m)
    for m in sorted(seen):
        mob = o.mobs[m]
        pct, grades = o.stone_drop.get(m, (0, [0] * 5))
        g = o.gold_per_kill(mob["level"], mob)
        print(f"metin lv {mob['level']:>3} hp {mob['hp']:>8,} stone {pct:>3}% grades +0..+4 {grades} "
              f"gold/kill {g:>8,.0f} exp {mob['exp']:>8,}")

    g1, y4, g1cap, ycap = sash_cost()
    print(f"\n## Sash: first grade 4 = {g1:.1f} grade-1 sashes, {y4:,.0f} yang; 25 % = {g1cap:.0f} sashes, {ycap:,.0f} yang")

    print("\n## NPC sale of +0 weapons (original buyprice/5 - 3%, ours = full column)")
    for lo, hi in ((1, 30), (31, 60), (61, 90), (91, 120)):
        vals = [it["shop"] for v, it in o.items.items() if it["type"] == "ITEM_WEAPON" and v % 10 == 0
                and it["ltype"] == "LEVEL" and lo <= it["lval"] <= hi and it["shop"] > 0]
        if vals:
            mean = sum(vals) / len(vals)
            print(f"  level {lo}-{hi}: {len(vals)} weapons, original {mean / 5 * 0.97:>10,.0f}  ours {mean:>10,.0f}")

    if a.skilltable:
        sk = skilltable(a.skilltable)
        for level, k, label in ((75, 0.82, "G1"), (99, 1.25, "P")):
            p, mtx = pvp(o, sk, level, k, a.hits_per_s)
            print(f"\n## PvP 1v1, level {level}, skills {label} (k={k}), +7 weapon and body armor")
            for b in p:
                print(f"  {b['name']:<20} HP {b['hp']:>6} DEF {b['df']:>5.0f} ATT {b['att']:>5.0f}")
            print("  seconds to kill (row attacks column):")
            print("  " + " " * 20 + "".join(f"{b['name'][:9]:>10}" for b in p))
            for b, row in zip(p, mtx):
                print(f"  {b['name']:<20}" + "".join(f"{r[1]:>10.1f}" for r in row))
            print("  mean DPS vs all / mean TTK taken:")
            for i, b in enumerate(p):
                dps = sum(r[0] for r in mtx[i]) / len(p)
                normal = sum(r[2] for r in mtx[i]) / len(p)
                taken = sum(mtx[j][i][1] for j in range(len(p))) / len(p)
                print(f"  {b['name']:<20} DPS {dps:>7.0f}  normal hits only {normal:>6.0f}  TTK taken {taken:6.1f} s")


def _selfcheck():
    assert formula("-(2*atk+(atk+str*3)*k)", {"atk": 100, "str": 10, "k": 0.5}) == -265.0
    assert formula("number(100,300)+floor(2.7)", {}) == 202.0
    try:
        formula("__import__('os')", {})
        raise AssertionError("call outside the whitelist accepted")
    except ValueError:
        pass
    assert round(sash_cost()[0], 2) == 16.39
    assert exp_rate([(1, 2.5), (80, 2.0)], 79) == 2.5 and exp_rate([(1, 2.5), (80, 2.0)], 80) == 2.0
    # regen types as regen.cpp: g -> group.txt, r -> group_group.txt (vnum 7 exists in both files)
    g = {7: [(101, 1.0), (102, 1.0)], 8: [(103, 1.0)]}
    gg = {7: [(8, 3.0), (7, 1.0)]}
    assert resolve("g", 7, g, gg) == [(101, 1.0), (102, 1.0)]
    assert resolve("ga", 8, g, gg) == [(103, 1.0)]
    assert resolve("r", 7, g, gg) == [(103, 0.75), (101, 0.25), (102, 0.25)]
    assert resolve("//r", 7, g, gg) == [] and resolve("m", 5, g, gg) == [(5, 1.0)]
    assert delta_pct(list(range(31)), 50, 50) == 15 and delta_pct(list(range(31)), 50, 99) == 30


if __name__ == "__main__":
    _selfcheck()
    sys.exit(main())
