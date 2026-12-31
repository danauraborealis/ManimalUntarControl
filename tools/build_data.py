# builds data/*.json from a live season dump, the wiki/tarkov.dev samples and a stock SPT 5.0.1 database
# usage: python -I build_data.py <season dump> <tarkov.dev maps json[;another day's]> <SPT database> <SeasonBackport mod folder> <out folder> <served items>
# served items = the /client/items answer of a server with the backport loaded, since its item file only holds changes
import collections, copy, glob, hashlib, json, os, sys

sys.stdout.reconfigure(encoding='utf-8')
DUMP, SAMPLES, DB, BACKPORT, OUT, SERVED = sys.argv[1:7]
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from wiki_quests import build as build_wiki_quests

ROLES = ['untarPatrolman', 'untarSecurity', 'untarQRF', 'untarSniper']
PEACEKEEPER = '5935c25fb3acc3127c3d8cd9'
RADIO = '6b1ee1fec5f32a044908fe95'
CAPTURED = ['6b13e179f59dfc4a9f698e8d', '6b13ebdbf644adbfe16e57c1', '6b082d8218435408c90b9684']
FLEA = '6b082d8218435408c90b9684'
# the terms are from live's tracker, only the fuel is what one player can grind and the item levels are ours.
# tanks of each kind, own offers, commission in percent, hours a letter keeps its items (none known for the last),
# highest flea level of the items that can be traded (79 is as far as a player gets, 99 stays locked)
FLEA_GOALS = [(50, 1, 15, 24, 15), (25, 2, 12, 32, 20), (20, 2, 10, 48, 25), (15, 3, 8, 60, 30), (12, 3, 6, 72, 35), (10, 4, 3, 72, 79)]
FLEA_GOODS = [
    "food, armor, rigs, pistols, shotguns, tools and basic weapon parts",
    "fuel, electronics, household goods, SMGs, bolt-action rifles, headgear and stocks",
    "ammo, magazines, assault rifles, machine guns, keys, backpacks, sights and suppressors",
    "valuables, keycards, injectors and figurines",
    "rare goods like LEDX, Tetriz and Virtex",
    "everything else, like graphics cards and the best plates and scopes"]
# live has one task for everybody, so the later ones are ours
FLEA_TEXTS = [
    ("The market is open, but it runs on what's left in the tanks. Half of our trucks are standing at the checkpoints because there's nothing to put in them.\n\nBring me another load. I'll have a second stall put up for you, and headquarters is willing to take a smaller cut from people who keep the wheels turning.",
     "Good. The trucks are moving again, and your second stall is ready."),
    ("You should see the paperwork. Goods lie around in our depots, then we have to clear them out because nobody came in time. More convoys would solve it, and convoys need fuel.\n\nHelp me out once more. Your deliveries will wait longer for you, and the commission goes down again.",
     "That keeps the night convoys on the road. Take your time picking up your deliveries."),
    ("Business is better than anyone at headquarters expected. They've asked me whether the market could handle more. It could, if the generators ran the whole day.\n\nYou know what I need. In return you get a third stall and better terms.",
     "The lights stay on around the clock now. The third stall is yours."),
    ("I'll be honest with you, my friend. The market brings in more than the mission costs, and I'd like it to stay that way through the winter. For that I need a reserve.\n\nFill it up for me, and I'll see to it that the commission drops once more.",
     "A full depot is a beautiful sight. The new commission applies from today."),
    ("One last delivery. With it the market can stand on its own, without me begging headquarters for every barrel.\n\nFor the people who built this with me the commission will be nothing more than a formality, and there's a fourth stall in it for you.",
     "Then it's done. The best terms I can give, and you've earned them. It's a pleasure doing business with you.")]


def load(p):
    with open(p, encoding='utf-8-sig') as f:
        return json.load(f)


def data(route):
    o = load(sorted(glob.glob(f'{DUMP}/{route}/response/*.json'))[-1])
    return o['data'] if isinstance(o, dict) and 'data' in o else o


def save(name, o):
    p = os.path.join(OUT, name)
    os.makedirs(os.path.dirname(p), exist_ok=True)
    with open(p, 'w', encoding='utf-8', newline='\n') as f:
        json.dump(o, f, ensure_ascii=False, indent=1)


def mid(text):
    return hashlib.md5(('untarcontrol/' + text).encode()).hexdigest()[:24]


items = load(SERVED)['data']
items = items.get('items', items)
custom = {**load(DB + '/templates/customization.json'), **load(BACKPORT + '/SPT_Data/database/templates/customization.json')}
warnings = []


def props(tpl):
    return items[tpl]['_props']


def slots_of(tpl):
    return {s['_name']: s for s in props(tpl).get('Slots') or []}


# ---- soldiers

GEAR = ['Headwear', 'Earpiece', 'FaceCover', 'ArmorVest', 'Eyewear', 'ArmBand', 'TacticalVest', 'Backpack',
        'FirstPrimaryWeapon', 'SecondPrimaryWeapon', 'Holster', 'Scabbard']
WEAPONS = {'FirstPrimaryWeapon', 'SecondPrimaryWeapon', 'Holster'}

# names read off live kill lists. live pairs any first name with any last name, and so does the server here
with open(os.path.join(os.path.dirname(os.path.abspath(__file__)), 'un_names.txt'), encoding='utf-8') as f:
    SEEN = [l.strip().split(' ', 1) for l in f if l.strip()]
FIRST, LAST = (sorted({n[i] for n in SEEN}) for i in (0, 1))

UNIFORM = {'body': '6ab3e2a9326d54f0940bfba8', 'feet': ['6ab3e21c81644d4e6d07f612', '6ab3e25a326d54f0940bfba4']}
WOODLAND = {'body': '6b0ec13582c7cd54ee0eeb0a', 'feet': ['6b0ec19baf18796d6d0965e9', '6b0ec1c27412fbf8fb0a96f4']}
VOICES = ['6b1fbfc43251c69eaf0e32ae', '6b1fc00793ab1173e40a9d12', '6b1fc02473c4fb2c860c0574']
HEALTH = {'Head': 35, 'Chest': 160, 'Stomach': 130, 'LeftArm': 100, 'RightArm': 100, 'LeftLeg': 110, 'RightLeg': 110}


def weapon_tree(sample):
    """sample -> [(id, tpl, parent id, slot)], rounds left out because the server loads weapons itself"""
    root = [(mid('r'), sample['item'], None, None)]
    ammo = collections.Counter()
    for part in sample['contains']:
        a = part['attributes']
        slot, parent = a['slotNameId'], a['parentItemId']
        if slot == 'cartridges' or slot.startswith('patron_in_weapon') or slot.startswith('camora'):
            ammo[part['item']] += max(1, part.get('count') or 1)
            continue
        owners = [r for r in root if r[1] == parent]
        # the sample names parents by template, so take the newest one that still has this slot free
        free = [r for r in owners if not any(x[2] == r[0] and x[3] == slot for x in root)]
        if len(owners) > 1:
            warnings.append(f'{sample["item"]}: two parts share template {parent}')
        if not free or slot not in slots_of(parent):
            warnings.append(f'{sample["item"]}: no home for {part["item"]} in {slot}')
            continue
        root.append((mid(f'p{len(root)}'), part['item'], free[-1][0], slot))
    return root, ammo


def as_build(tree, weight, key):
    ids = {n[0]: mid(f'{key}/{i}') for i, n in enumerate(tree)}
    out = []
    for i, tpl, parent, slot in tree:
        o = {'_id': ids[i], '_tpl': tpl}
        if parent:
            o.update(parentId=ids[parent], slotId=slot)
        out.append(o)
    return {'weight': weight, 'items': out}


def default_part(slot):
    f = slot['_props']['filters'][0]
    if f.get('Plate'):
        return f['Plate']
    allowed = [t for t in f.get('Filter') or [] if t in items]
    return allowed[0] if allowed else None


def missing_required(tpl, have):
    return [n for n, s in slots_of(tpl).items() if s.get('_required') and n not in have]


def is_a(tpl, parent):
    while tpl:
        if tpl == parent:
            return True
        tpl = items.get(tpl, {}).get('_parent')
    return False


# gear Battlestate's own clips show on each unit that the first 30 live samples a role happened to miss, in samples out of 15.
# https://www.youtube.com/shorts/jiQ8Ub6dMXM (reaction force) and https://www.youtube.com/shorts/UlG2TzLremc (patrol)
SHOWN = {
    'untarQRF': {'FirstPrimaryWeapon': {'6ae9b09047721861e7031565': 4}, 'TacticalVest': {'6afc3ffc581a8ea8a30ce648': 3, '5f5f41f56760b4138443b352': 3}},
    'untarPatrolman': {'Headwear': {'5aa7d03ae5b5b00016327db5': 5}, 'ArmorVest': {'5ab8e4ed86f7742d8e50c7fa': 4}, 'Holster': {'56d59856d2720bd8418b456a': 4}},
}


def default_weapon(tpl):
    presets = [p for f in (DB + '/globals.json', BACKPORT + '/SPT_Data/database/globals.json') for p in load(f)['ItemPresets'].values()]
    parts = next(p['_items'] for p in presets if p.get('_encyclopedia') == tpl)
    return [(x['_id'], x['_tpl'], x.get('parentId'), x.get('slotId')) for x in parts if x.get('slotId') not in ('cartridges', 'patron_in_weapon')]


MAGAZINE, AMMO, WEAPON = '5448bc234bdc2d3c308b4569', '5485a8684bdc2da71d8b4567', '5422acb9af1c889c16000029'


def soldier(role, mob, base):
    b = copy.deepcopy(base)
    n = 15.0 * DAYS
    gear = {s: collections.Counter() for s in GEAR}
    loot = {'Backpack': collections.Counter(), 'Pockets': collections.Counter(), 'TacticalVest': collections.Counter()}
    ammo = collections.defaultdict(collections.Counter)
    builds = {'weaponBuilds': collections.defaultdict(collections.Counter), 'equipmentBuilds': collections.defaultdict(collections.Counter)}
    trees, owner, parts = {}, None, None

    def close():
        # soft inserts aren't in the samples but the slots are required
        if owner and owner[0] not in WEAPONS and slots_of(owner[1]):
            for s in missing_required(owner[1], parts):
                d = default_part(slots_of(owner[1])[s])
                if not d:
                    warnings.append(f'{owner[1]}: nothing fits required slot {s}')
                    continue
                parts[s] = d
            r = mid('r')
            tree = [(r, owner[1], None, None)] + [(mid('p' + s), t, r, s) for s, t in sorted(parts.items())]
            k = json.dumps(sorted(parts.items()))
            trees[(owner[1], k)] = tree
            builds['equipmentBuilds'][owner[1]][k] += 1

    for e in mob['equipment']:
        slot, tpl = e['attributes'].get('slot'), e['item']
        if slot in GEAR:
            close()
            owner, parts = (slot, tpl), {}
            gear[slot][tpl] += 1
            if slot in WEAPONS:
                tree, a = weapon_tree(e)
                for t, c in a.items():
                    ammo[props(t)['Caliber']][t] += c
                k = json.dumps([(x[1], x[3]) for x in tree])
                trees[(tpl, k)] = tree
                builds['weaponBuilds'][tpl][k] += 1
            else:
                for c in e.get('contains') or []:
                    parts[c['attributes']['slotNameId']] = c['item']
            continue
        if owner and owner[0] not in WEAPONS and slot in slots_of(owner[1]):
            parts[slot] = tpl
            continue
        place = 'Backpack' if slot == 'main' else 'Pockets' if (slot or '').startswith('pocket') else 'TacticalVest' if (slot or '').isdigit() else None
        if place and not any(is_a(tpl, p) for p in (MAGAZINE, AMMO, WEAPON)):
            loot[place][tpl] += 1
    close()

    inv = b['inventory']
    for s in GEAR:
        inv['equipment'][s] = dict(gear[s])
        b['chances']['equipment'][s] = round(100 * min(1, sum(gear[s].values()) / n))
    for s, extra in SHOWN.get(role, {}).items():
        for tpl, w in extra.items():
            w *= DAYS
            inv['equipment'][s][tpl] = inv['equipment'][s].get(tpl, 0) + w
            if s in WEAPONS:
                trees[(tpl, 'shown')] = default_weapon(tpl)
                builds['weaponBuilds'][tpl]['shown'] += w
            elif slots_of(tpl):
                need = {n: default_part(slots_of(tpl)[n]) for n in missing_required(tpl, {})}
                assert all(need.values()), (tpl, need)
                trees[(tpl, 'shown')] = [('r', tpl, None, None)] + [('p' + n, t, 'r', n) for n, t in sorted(need.items())]
                builds['equipmentBuilds'][tpl]['shown'] += w
    b['chances']['equipmentMods'].update(front_plate=100, back_plate=100)
    inv['Ammo'] = {c: dict(v) for c, v in ammo.items()}
    for kind in builds:
        inv[kind] = {t: [as_build(trees[(t, k)], w, f'{role}/{t}/{i}') for i, (k, w) in enumerate(sorted(v.items()))]
                     for t, v in builds[kind].items()}
    # the pools the server falls back on, and reads magazines from
    mods, weights = {}, {}
    for v in list(inv['weaponBuilds'].values()) + list(inv['equipmentBuilds'].values()):
        for build in v:
            by = {i['_id']: i for i in build['items']}
            for i in build['items'][1:]:
                p = by[i['parentId']]['_tpl']
                mods.setdefault(p, {}).setdefault(i['slotId'], [])
                if i['_tpl'] not in mods[p][i['slotId']]:
                    mods[p][i['slotId']].append(i['_tpl'])
                w = weights.setdefault(p, {}).setdefault(i['slotId'], {'empty': 0, 'items': {}})['items']
                w[i['_tpl']] = w.get(i['_tpl'], 0) + build['weight']
    inv['mods'], inv['modWeights'] = mods, weights
    for place, c in loot.items():
        inv['items'][place] = dict(c)
    # five double slots, the ones Reshala has
    inv['equipment']['Pockets'] = {'5af99e9186f7747c447120b8': 1}
    inv['items']['SecuredContainer'] = {t: w for v in inv['Ammo'].values() for t, w in v.items()}

    look = WOODLAND if role in ('untarSniper', 'untarQRF') else UNIFORM
    b['appearance'].update(body={look['body']: 1}, feet={f: 1 for f in look['feet']}, voice={v: 1 for v in VOICES})
    b['firstName'], b['lastName'] = FIRST, LAST
    part = b['health']['BodyParts'][0]
    for k, v in HEALTH.items():
        part[k] = {'min': v, 'max': v}
    # role specific counts in the rogue's table are keyed by rogue weapons
    gen = b['generation']['items']
    for k in ('secureAmmoStacks', 'chamberedRounds', 'looseAmmoStacks'):
        gen[k] = {s: v for s, v in gen[k].items() if s in GEAR}
    gen['looseAmmoStacks'] = {}

    known = lambda t: t in items
    for t in set(inv['items']['Backpack']) | set(inv['items']['Pockets']) | set(inv['items']['TacticalVest']):
        if not known(t):
            warnings.append(f'{role}: unknown item {t}')
    for t in [look['body'], *look['feet'], *VOICES, *b['appearance']['head'], *b['appearance']['hands']]:
        if t not in custom:
            warnings.append(f'{role}: unknown clothing {t}')
    return b


# the site keeps the last 15 soldiers of each kind, so files from different days add up
samples = {}
for f in SAMPLES.split(';'):
    mobs = load(f)['data']['mobs']
    for m in mobs if isinstance(mobs, list) else mobs.values():
        samples.setdefault(m['id'], {'id': m['id'], 'equipment': []})['equipment'] += m['equipment']
DAYS = len(SAMPLES.split(';'))
rogue = load(DB + '/bots/types/exusec.json')
bots = {r: soldier(r, samples[r], rogue) for r in ROLES}

live_enemies = ['bossKilla', 'bossBoar', 'bossBully', 'bossGluhar', 'bossKojaniy', 'bossKolontay', 'bossSanitar',
                'bossTagilla', 'bossZryachiy', 'followerBully', 'assault', 'assaultGroup', 'sectantPriest', 'sectantWarrior']
raw = {}
for role, b in bots.items():
    raw[role] = {}
    for level, cats in b['difficulty'].items():
        m = cats['Mind']
        m.update(DEFAULT_USEC_BEHAVIOUR='Warn', DEFAULT_BEAR_BEHAVIOUR='Warn', DEFAULT_SAVAGE_BEHAVIOUR='AlwaysEnemies',
                 FRIENDLY_BOT_TYPES=[], WARN_BOT_TYPES=[], ENEMY_BOT_TYPES=live_enemies, REVENGE_BOT_TYPES=[])
        # rogue distances (warn at 20 m, shoot at 10) would close every checkpoint, live's own numbers are unknown.
        # the game's own warning only talks here: the client half decides when one counts as ignored
        near = {'BOSS_DIST_TO_WARNING': 7, 'BOSS_DIST_TO_WARNING_USEC': 7, 'BOSS_DIST_TO_WARNING_BEAR': 7,
                'BOSS_DIST_TO_WARNING_SQRT': 49, 'BOSS_DIST_TO_WARNING_SQRT_USEC': 49, 'BOSS_DIST_TO_WARNING_SQRT_BEAR': 49,
                'BOSS_DIST_TO_WARNING_OUT': 10, 'BOSS_DIST_TO_WARNING_OUT_SQRT': 100, 'BOSS_DIST_TO_SHOOT': 0, 'BOSS_DIST_TO_SHOOT_SQRT': 0,
                'TOTAL_TIME_KILL': 99999, 'TOTAL_TIME_KILL_AFTER_WARN': 99999, 'TOTAL_TIME_KILL_AFTER_START_WARN': 99999}
        assert not set(near) - set(cats['Boss']), set(near) - set(cats['Boss'])
        cats['Boss'].update(near)
        # not in the rogue's file, so the game would use its defaults: 1 makes a lone soldier shoot on sight
        cats['Boss'].update(COUNT_FOLLOWERS_TO_WARN=0, COME_INSIDE_TIMES=99999)
        m['CHANCE_SHOOT_WHEN_WARN_PLAYER_100'] = 0
        r = copy.deepcopy(cats)
        # names only the client knows, so they stay out of the server's own copy
        r['Mind'].update(FRIENDLY_BOT_TYPES=ROLES, REVENGE_BOT_TYPES=ROLES)
        raw[role][level] = r
    save(f'bots/{role.lower()}.json', b)
save('difficulties.json', raw)

save('bot-config.json', {
    'presetBatch': {r: 6 for r in ROLES},
    'itemSpawnLimits': {r.lower(): {'60098ad7c2240c0fe85c570a': 2} for r in ROLES},
    'uniqueNames': [r.lower() for r in ROLES],
    'durability': {r.lower(): {'armor': {'maxDelta': 5, 'minDelta': 0, 'minLimitPercent': 60},
                               'weapon': {'highestMax': 100, 'lowestMax': 92, 'maxDelta': 8, 'minDelta': 0, 'minLimitPercent': 80}} for r in ROLES},
    'equipment': {r.lower(): {'faceShieldIsActiveChancePercent': 100, 'forceStock': True, 'laserIsActiveChancePercent': 0,
                              'lightIsActiveDayChancePercent': 0, 'lightIsActiveNightChancePercent': 0,
                              'nvgIsActiveChanceDayPercent': 0, 'nvgIsActiveChanceNightPercent': 100,
                              # live never sends these two out in a bare chest rig without a vest under it
                              'forceOnlyArmoredRigWhenNoArmor': r in ('untarQRF', 'untarSniper')} for r in ROLES},
})

# ---- spawns and who hates whom

maps = {}
LISTS = ['AlwaysEnemies', 'AlwaysFriends', 'Neutral', 'Warn']
stock = {}
for p in glob.glob(DB + '/locations/*/base.json'):
    m = load(p)
    stock[m['Id'].lower()] = {e['Name']: e for e in m.get('exits') or []}
SEASON_MAPS = {'bigmap', 'Woods', 'Shoreline', 'Interchange', 'Lighthouse', 'RezervBase', 'TarkovStreets', 'Sandbox', 'Sandbox_high'}
SCAVS = ['assault', 'assaultGroup', 'cursedAssault']
PVE_TOO = ['Chance', 'Count', 'ExfiltrationTime', 'MinTime', 'MaxTime', 'PlayersCount']


NEW_EXITS = {z['id'] for m in load('Client/zones.json').values() for z in m['exits']}


def season_exits(l):
    # its UN cars stand where the normal ones do. new exits get their spot from the client half, see build_zones.py
    known = stock.get(l['Id'].lower(), {})
    for e in l.get('exits') or []:
        own = known.get(e['Name'].removesuffix('_UN'))
        if not own:
            if e['Name'] not in NEW_EXITS:
                warnings.append(f'{l["Id"]}: no spot for exit {e["Name"]}')
                continue
            # the stock exits don't all carry every field
            fields = {k for m in stock.values() for x in m.values() for k in x if k.removesuffix('PVE') in e}
            yield {k: e[k.removesuffix('PVE')] for k in sorted(fields)}
            continue
        new = {**own, **{k: v for k, v in e.items() if k in own and k != 'Name' and v is not None}}
        new.update({k + 'PVE': new[k] for k in PVE_TOO if k + 'PVE' in own})
        if any((new.get(k) or None) != (own.get(k) or None) for k in new):
            yield new


for l in data('client/locations')['locations'].values():
    waves = [w for w in l.get('BossLocationSpawn') or [] if w['BossName'] in ROLES and w.get('BossChance')]
    exits = list(season_exits(l)) if l['Id'] in SEASON_MAPS else []
    if not waves and not exits:
        continue
    for w in waves:
        # the season's own mode name isn't played here
        w['SpawnMode'] = ['regular', 'pve']
        w.setdefault('Supports', None)
    own, others = [], []
    for h in (l.get('BotLocationModifier') or {}).get('AdditionalHostilitySettings') or []:
        if h['BotRole'] in ROLES:
            h = {k: v for k, v in h.items() if v not in (None, [])}
            # live leaves these out, but the game has no "unset" value for them
            h.update(UsecPlayerBehaviour='Warn', BearPlayerBehaviour='Warn')
            # every scav is shot on sight. a sniper scav on his roof pins a squad on the move for good,
            # so those put up with him like on live
            scavs = SCAVS + ['marksman'] * (h['BotRole'] in ('untarSecurity', 'untarSniper'))
            h['Neutral'] = [r for r in h['Neutral'] if r not in scavs]
            h['AlwaysEnemies'] += [r for r in scavs if r not in h['AlwaysEnemies']]
            own.append(h)
            continue
        add = {k: [r for r in h.get(k) or [] if r in ROLES] for k in LISTS}
        add = {k: v for k, v in add.items() if v}
        if add:
            others.append({'BotRole': h['BotRole'], **add})
    un = [e['Name'] for e in l.get('exits') or [] if e.get('NotUnEnemy')]
    maps[l['Id'].lower()] = {'waves': waves, 'soldiers': own, 'others': others, 'closedToEnemies': un, 'exits': exits}
save('maps.json', maps)

# ---- quests

quests, locales = {}, collections.defaultdict(dict)
live_quests = data('client/quest/list')
live_quests = {q['_id']: q for q in (live_quests if isinstance(live_quests, list) else live_quests.values())}
for qid in CAPTURED:
    q = copy.deepcopy(live_quests[qid])
    for lang, texts in (q.pop('localization') or {}).items():
        locales[lang].update({k: v for k, v in texts.items() if isinstance(v, str)})
    for k in ('gpsPoints', 'mailSettings', 'dialogueId'):
        q.pop(k, None)
    q['QuestName'] = locales['en'][qid + ' name']
    for phase, rewards in q['rewards'].items():
        kept = []
        for r in rewards:
            if r['type'] == 'RagFairUnlock' or (r['type'] == 'Achievement'):
                warnings.append(f'{q["QuestName"]}: dropped {phase} reward {r["type"]} {r.get("target")}')
                continue
            kept.append(r)
        q['rewards'][phase] = kept
    quests[qid] = q
flea = []
for n, (tanks, limit, commission, hours, level) in enumerate(FLEA_GOALS):
    qid = mid(f'quest/flea/{n + 1}') if n else FLEA
    ids = {FLEA: qid}
    if n:
        quests[qid] = q = copy.deepcopy(quests[FLEA])
        ids.update({c['id']: mid(f'{qid}/{c["id"]}') for c in q['conditions']['AvailableForFinish']})
        q.update({k: v.replace(FLEA, qid) for k, v in q.items() if isinstance(v, str)}, QuestName=f'{q["QuestName"]} - Part {n + 1}')
        after = copy.deepcopy(quests['6b13ebdbf644adbfe16e57c1']['conditions']['AvailableForStart'][0])
        q['conditions']['AvailableForStart'] = [{**after, 'id': mid(f'{qid}/after'), 'target': flea[-1]['quest']}]
    for c in quests[qid]['conditions']['AvailableForFinish']:
        # live counts these for the whole server
        c.update(id=ids.get(c['id'], c['id']), value=tanks, globalQuestCounterId='')
        c.get('props', {}).update(globalQuestCounterId='')
    flea.append({'quest': qid, 'offers': limit, 'commission': commission, 'letterHours': hours, 'itemLevel': level})
    terms = f'<i><b>Flea Market: {limit} own offer{"s" * (limit > 1)} at a time, {commission}% commission, letters keep their items for {hours} hours. Opens trade in {FLEA_GOODS[n]}.</b></i>'
    for t in locales.values():
        if not n:
            t[FLEA + ' description'] += '\n\n' + terms
            continue
        t.update({ids[k[:24]] + k[24:]: v for k, v in list(t.items()) if k[:24] in ids})
        english = t[FLEA + ' name'] == locales['en'][FLEA + ' name']
        t[qid + ' name'] += f' - Part {n + 1}' if english else f' ({n + 1}/{len(FLEA_GOALS)})'
        t[qid + ' description'] = FLEA_TEXTS[n - 1][0] + '\n\n' + terms
        t[qid + ' successMessageText'] = FLEA_TEXTS[n - 1][1]
save('flea.json', flea)

wiki_quests, wiki_text = build_wiki_quests(mid, items)
wiki_text['ScavRole/UNTAR'] = 'UNTAR'
quests.update(wiki_quests)
for lang in list(locales):
    locales[lang].update(wiki_text)
for name in ('6b13fea5c23250c6adddf5af name', '6b14001f3b0cc59d6f029861 name'):
    locales['ru'][name] = load(BACKPORT + '/SPT_Data/database/locales/global/ru.json')[name].replace('EUXWXV', 'UNTAR')  # their typo
save('quests.json', quests)
for lang, t in locales.items():
    save(f'locales/{lang}.json', t)

# ---- Peacekeeper's quest offers, priced by the handbook in his dollars

prices = {x['Id']: x['Price'] for p in (DB, BACKPORT + '/SPT_Data/database') for x in load(p + '/templates/handbook.json')['Items']}
DOLLAR = '5696686a4bdc2da3298b456a'
FAMAS = '6ae9b09047721861e7031565'
famas = next(p['_items'] for p in load(BACKPORT + '/SPT_Data/database/globals.json')['ItemPresets'].values() if p.get('_encyclopedia') == FAMAS)
offers = []
for qid, q in quests.items():
    for phase, rewards in q['rewards'].items():
        for r in rewards:
            if r['type'] not in ('AssortmentUnlock', 'Item'):
                continue
            unlock = r['type'] == 'AssortmentUnlock'
            tpl = r['items'][0]['_tpl']
            if tpl == famas[0]['_tpl']:
                ids = {x['_id']: mid(('offer' if unlock else qid) + '/famas/' + x['_id']) for x in famas}
                ids[famas[0]['_id']] = r['target']
                r['items'] = [{**x, '_id': ids[x['_id']], **({'parentId': ids[x['parentId']]} if 'parentId' in x else {})} for x in famas]
            if not unlock:
                continue
            # the client looks the offer up by the reward's own item id
            r['traderId'] = PEACEKEEPER
            if any(o['items'][0]['_id'] == r['target'] for o in offers):
                continue
            stock = copy.deepcopy(r['items'])
            stock[0].update(parentId='hideout', slotId='hideout', upd={'StackObjectsCount': 9999999, 'UnlimitedCount': True})
            cost = sum(prices.get(x['_tpl'], 0) for x in stock) / prices[DOLLAR]
            offers.append({'quest': qid, 'phase': phase.lower(), 'trader': PEACEKEEPER, 'level': r['loyaltyLevel'], 'price': max(1, round(cost)),
                           'currency': DOLLAR, 'items': stock})
save('quests.json', quests)
save('offers.json', offers)
print([(items[o['items'][0]['_tpl']]['_name'], o['price'], o['phase'], 'LL%d' % o['level']) for o in offers])

# ---- the Woods folder, in one of the unit's two cars at the scav radio tower: on the floor behind the front seats or on the
# front right seat. the cars stand where live has them, the place in the car is read off the wiki's pictures

root = mid('woods/intel')
CARS = [((211.704, 25.016, -710.271), (1.54, 267.21, 0.06)), ((214.431, 25.28, -702.297), (4.01, 293.17, 13.37))]
save('woods-intel.json', [{'Id': f'untar_mobile_unit_intel [{root}]', 'IsContainer': False, 'useGravity': False, 'randomRotation': False,
    'Position': dict(zip('xyz', at)), 'Rotation': dict(zip('xyz', turn)), 'IsAlwaysSpawn': True, 'IsGroupPosition': False,
    'GroupPositions': [], 'Root': root, 'Items': [{'_id': root, '_tpl': '6b1ebddd8c7fbcfe570cfb23', 'upd': {'StackObjectsCount': 1}}]} for at, turn in CARS])

print('\n'.join(['warnings:'] + sorted(set(warnings))) if warnings else 'no warnings')
print({r: (sum(len(v) for v in b['inventory']['weaponBuilds'].values()), sum(len(v) for v in b['inventory']['equipmentBuilds'].values())) for r, b in bots.items()}, 'weapon and gear builds')
print({m: len(v['waves']) for m, v in maps.items()}, len(quests), 'quests', len(locales), 'languages')
