# the five follow-up quests nobody has captured yet. objectives and rewards come from the wiki,
# the ids and the texts are ours (only vanguard has its live id). swap them for the real ones once a dump has them
import json, os

PK = '5935c25fb3acc3127c3d8cd9'
LAY_THE_CABLE = '6b13ebdbf644adbfe16e57c1'
INTEL = '6b1ebddd8c7fbcfe570cfb23'
UNTAR = ['untarPatrolman', 'untarSecurity', 'untarQRF', 'untarSniper']
SCAVS = ['assault', 'assaultGroup', 'savage', 'marksman']  # live's list, without it UNTAR counts as scavs too
EURO, ROUBLE = '569668774bdc2da2298b4568', '5449016a4bdc2d6f028b456f'
UN_BITS = ('_un_', 'untar', 'un_s2')


def build(mid, items):
    quests, text = {}, {}

    def base(i, extra):
        head = {'index': i, 'dynamicLocale': False, 'visibilityConditions': [], 'globalQuestCounterId': '', 'parentId': ''}
        return {**head, 'props': dict(head), **extra}

    def tag(q, name):
        return mid(f'{q}/{name}')

    def kills(q, name, i, count, roles=None, target='Savage', maps=None, fail=False):
        c = [{'id': tag(q, name + '/k'), 'dynamicLocale': False, 'target': target, 'compareMethod': '>=', 'value': 0, 'weapon': [],
              'distance': {'value': 0, 'compareMethod': '>='}, 'weaponModsInclusive': [], 'weaponModsExclusive': [],
              'enemyEquipmentInclusive': [], 'enemyEquipmentExclusive': [], 'weaponCaliber': [], 'savageRole': roles or [],
              'bodyPart': [], 'daytime': {'from': 0, 'to': 0}, 'enemyHealthEffects': [], 'enemyHealthBuffs': [],
              'resetOnSessionEnd': False, 'conditionType': 'Kills'}]
        if maps:
            c.append({'id': tag(q, name + '/l'), 'dynamicLocale': False, 'target': maps, 'conditionType': 'Location'})
        return counter(q, name, i, count, 'Elimination', c, fail)

    def counter(q, name, i, count, kind, conditions, fail=False):
        return base(i, {'id': tag(q, name), 'value': count, 'type': kind, 'oneSessionOnly': False, 'completeInSeconds': 0,
                        'doNotResetIfCounterCompleted': False, 'isResetOnConditionFailed': False, 'isNecessary': False,
                        'isNotGroupProgress': fail, 'counter': {'id': tag(q, name + '/c'), 'conditions': conditions},
                        'conditionType': 'CounterCreator'})

    def pair(q, name, i, targets, count, fir):
        # both halves need the same bounds or the find un-ticks after the handover
        same = {'target': targets, 'value': count, 'minDurability': 0, 'maxDurability': 100, 'dogtagLevel': 0,
                'onlyFoundInRaid': fir, 'isEncoded': False, 'includeEquipment': True}
        hand = base(i + 1, {'id': tag(q, name + '/hand'), **same, 'conditionType': 'HandoverItem'})
        find = base(i, {'id': tag(q, name + '/find'), **same, 'countInRaid': False, 'conditionType': 'FindItem'})
        return [find, hand]

    def stash(q, name, i, targets, zone):
        return base(i, {'id': tag(q, name), 'target': targets, 'value': 1, 'minDurability': 0, 'maxDurability': 100, 'dogtagLevel': 0,
                        'onlyFoundInRaid': False, 'isEncoded': False, 'plantTime': 30, 'zoneIds': [zone], 'conditionType': 'LeaveItemAtLocation'})

    def reward(q, name, kind, extra):
        return {'id': tag(q, 'r/' + name), 'type': kind, 'unknown': False, 'availableInGameEditions': [], 'gameMode': [],
                'illustrationConfig': {'image': '', 'bigImage': '', 'isBigImage': False}, 'isHidden': False, 'isImportant': False, **extra}

    def give(q, name, tpl, count, stack=False):
        out = []
        for n in range(1 if stack else count):
            i = tag(q, f'r/{name}/{n}/i')
            size = count if stack else 1
            out.append(reward(q, f'{name}/{n}', 'Item', {'target': i, 'value': size, 'isEncoded': False, 'findInRaid': not stack,
                       'items': [{'_id': i, '_tpl': tpl, 'upd': {'StackObjectsCount': size}}], 'isDeliverByMail': True}))
        return out

    def unlock(q, name, tpl, level):
        i = tag(q, f'offer/{name}')
        return reward(q, 'u/' + name, 'AssortmentUnlock', {'target': i, 'loyaltyLevel': level, 'traderId': PK, 'items': [{'_id': i, '_tpl': tpl}]})

    def xp(q, n):
        return reward(q, 'xp', 'Experience', {'value': n})

    def quest(key, name, after, where, kind, image, finish, rewards, lines, texts, fail=None, live_id=None):
        q = live_id or mid('quest/' + key)
        start = [base(0, {'id': tag(key, 'after'), 'target': after, 'status': [4], 'availableAfter': 0, 'dispersion': 0,
                          'isFinisher': False, 'conditionType': 'Quest'})]
        o = {'_id': q, 'QuestName': '[UNTAR Control] ' + name, 'traderId': PK, 'location': where, 'image': image, 'type': kind,
             'isKey': False, 'restartable': bool(fail), 'instantComplete': False, 'secretQuest': False, 'notDisplayedQuest': False,
             'canShowNotificationsInGame': True, 'isStoryQuest': False, 'side': 'Pmc', 'status': 0,
             'conditions': {'AvailableForStart': start, 'AvailableForFinish': finish, 'Fail': fail or [], 'AutoStart': []},
             'rewards': {'Started': [], 'Success': rewards, 'Fail': []},
             'acceptanceAndFinishingSource': 'eft', 'progressSource': 'eft', 'rankingModes': [], 'gameModes': [], 'arenaLocations': [],
             'notes': {'Started': None, 'Success': None, 'Fail': None}, 'inBufferZoneOnly': False, 'icon': '', 'tierAccessory': 0, 'rewardsInfo': []}
        for f in ('name', 'note', 'description', 'successMessageText', 'failMessageText', 'startedMessageText', 'changeQuestMessageText',
                  'acceptPlayerMessage', 'declinePlayerMessage', 'completePlayerMessage'):
            o[f] = f'{q} {f}'
            text[f'{q} {f}'] = ''
        text[q + ' name'] = o['QuestName']
        text[q + ' description'], text[q + ' successMessageText'] = texts[0], texts[1]
        text[q + ' failMessageText'] = texts[2] if len(texts) > 2 else ''
        for c, line in lines.items():
            text[c] = line
        quests[q] = o
        return q

    def peaceful(key, i):
        return counter(key, 'peace', i, 0, 'Completion', []), kills(key, 'betray', 0, 1, UNTAR, fail=True)

    # Rerouting
    k = 'rerouting'
    # quest items don't get the found in raid mark, with it the find never ticks
    find, hand = pair(k, 'intel', 0, [INTEL], 1, False)
    hunt = kills(k, 'targets', 2, 10, target='Any', maps=['Woods'])
    peace, betray = peaceful(k, 3)
    rerouting = quest(k, 'Rerouting...', LAY_THE_CABLE, '5704e3c2d2720bac5b8b4567', 'PickUp', '/files/quest/icon/untar_rerouting.jpg', [find, hand, hunt, peace],
        [xp(k, 14000), *give(k, 'eur', EURO, 1050, True), *give(k, 'm67', '58d3db5386f77426186285a0', 5),
         *give(k, 'm18', '617aa4dd8166f034d57de9c5', 3), *give(k, 'case', '6aede7fbb7967b4f540fd89d', 1)],
        {find['id']: "Locate and obtain the UNTAR mobile unit's intelligence reports on Woods", hand['id']: 'Hand over the intelligence reports',
         hunt['id']: 'Eliminate any 10 targets on Woods', peace['id']: 'Do not attack UNTAR officers', betray['id']: 'UNTAR officer killed'},
        ['One of our mobile units went quiet in the north of Woods while scouting a new route. They had two cars, near the scav radio tower '
         'and our old checkpoint. Search both and bring back their intelligence reports. Clear the area while you are there, and leave my people alone.',
         'That is what we needed. We can start planning around it.', 'You fired on UNTAR. We start over, or not at all.'], [betray])

    # Decapitate the Hydra
    k = 'hydra'
    bosses = ['bossBoar', 'bossBully', 'bossGluhar', 'bossKilla', 'bossKnight', 'bossKojaniy', 'bossKolontay', 'bossPartisan', 'bossSanitar',
              'bossTagilla', 'bossZryachiy', 'bossKillaAgro', 'bossTagillaAgro']
    c = kills(k, 'bosses', 0, 3, bosses)
    hydra = quest(k, 'Decapitate the Hydra', rerouting, 'any', 'Elimination', '/files/quest/icon/untar_hydra.jpg', [c],
        [xp(k, 35000), *give(k, 'eur', EURO, 1200, True), *give(k, 'otv', '64abd93857958b4249003418', 2),
         unlock(k, 'afak', '60098ad7c2240c0fe85c570a', 1), unlock(k, 'surv12', '5d02797c86f774203f38e30a', 1)],
        {c['id']: 'Locate and neutralize any 3 bosses'},
        ['The evacuation route is approved, but the gangs along it still answer to somebody. Take out three of their leaders, any three.',
         'Three fewer people giving orders. The route is calmer already.'])

    # Full Disclosure
    k = 'disclosure'
    scav = json.load(open(os.path.join(os.path.dirname(os.path.abspath(__file__)), 'scav_gear.json'), encoding='utf-8'))
    finish, lines = [], {}
    for n, (part, label) in enumerate([('weapons', 'Scav weapons'), ('armors', 'Scav body armors'), ('backpacks', 'Scav backpacks'),
                                       ('rigs', 'Scav chest rigs or plate carriers'), ('masks', 'face masks')]):
        find, hand = pair(k, part, n * 2, scav[part], 10, True)
        finish += [find, hand]
        lines[find['id']] = f'Find 10 {label} not associated with UNTAR in raid' if part != 'masks' else 'Find 10 face masks in raid'
        lines[hand['id']] = f'Hand over the {label.replace("Scav ", "")}'
    disclosure = quest(k, 'Full Disclosure', hydra, 'any', 'PickUp', '/files/quest/icon/untar_hydra.jpg', finish,
        [xp(k, 35000), *give(k, 'eur', EURO, 1893, True), *give(k, 'card', '5c94bbff86f7747ee735c08f', 2),
         unlock(k, 'famas', scav['famas'], 2), unlock(k, 'propital', '5c0e530286f7747fa1419862', 1)],
        lines,
        ['My superiors want evidence that the threat came from the gangs and not from us. '
         'Collect their equipment: weapons, armor, backpacks, rigs and masks. Nothing with our markings on it.',
         'A convincing exhibit. I will see that the right people look at it.'])

    # Vanguard
    k = 'vanguard'
    city = kills(k, 'city', 0, 10, SCAVS, maps=['Interchange', 'TarkovStreets'])
    customs = kills(k, 'customs', 1, 7, SCAVS, maps=['bigmap'])
    shore = kills(k, 'shoreline', 2, 7, SCAVS, maps=['Shoreline'])
    quest(k, 'Vanguard', disclosure, 'any', 'Elimination', '/files/quest/icon/untar_vanguard.jpg', [city, customs, shore],
        [xp(k, 35000), *give(k, 'eur', EURO, 1895, True), *give(k, 'intel', '5c12613b86f7743bbe2c3f76', 1),
         *give(k, 'maps', '62a0a124de7ac81993580542', 1),
         unlock(k, 'sj1', '5c0e531286f7747fa54205c2', 1), unlock(k, 'grizzly', '590c657e86f77412b013051d', 1)],
        {city['id']: 'Eliminate Scavs on Interchange or Streets of Tarkov', customs['id']: 'Eliminate Scavs on Customs',
         shore['id']: 'Eliminate Scavs on Shoreline'},
        ['The reports are with my superiors, so only the last sweep of the evacuation route is left. If this works, most of the civilians '
         'still hiding in Tarkov get out. Go through every area along the way and clear it. How you do that is up to you.',
         'The route is clear. The people leaving through it will never know your name, but I do.'], live_id='6b13fea5c23250c6adddf5af')

    # In and Out
    k = 'inandout'
    a = stash(k, 'psp', 0, ['5d80cb3886f77440556dbf09', '5d95d6fa86f77424484aa5e9'], 'untar_control_skier20_reserve_psp_lockers')
    b = stash(k, 'psv', 1, ['5d80cb5686f77440545d1286', '5d95d6be86f77424444eb3a7'], 'untar_control_skier20_reserve_psv2_forklift')
    out = counter(k, 'leave', 2, 1, 'Completion', [
        {'id': tag(k, 'leave/s'), 'dynamicLocale': False, 'status': ['Transit'], 'conditionType': 'ExitStatus'},
        {'id': tag(k, 'leave/l'), 'dynamicLocale': False, 'target': ['RezervBase'], 'conditionType': 'Location'},
        {'id': tag(k, 'leave/n'), 'dynamicLocale': False, 'exitName': 'REZ_TRANSIT_19', 'conditionType': 'ExitName'}])
    quest(k, 'In and Out', rerouting, '5704e5fad2720bc05b8b4567', 'Completion', '/files/quest/icon/untar_in_and_out.jpg', [a, b, out],
        [xp(k, 35000), *give(k, 'rub', ROUBLE, 280000, True), *give(k, 'trooper', '5c0e655586f774045612eeb2', 2)],
        {a['id']: 'Stash an RB-PSP1 key or RB-PSP2 key in the lockers between the PSP warehouses on Reserve',
         b['id']: 'Stash an RB-PSV1 key or RB-PSV2 key in the yellow forklift near the PSV2 warehouse on Reserve',
         out['id']: 'Leave Reserve through the transit to Woods'},
        ['Somebody needs to get into the warehouses on Reserve without breaking a door. '
         'Leave one PSP key and one PSV key at the agreed spots, then walk out towards Woods as if nothing happened.',
         'Both keys were picked up. Nobody noticed, which is the point.'])
    return quests, text
