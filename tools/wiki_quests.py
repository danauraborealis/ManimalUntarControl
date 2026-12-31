# the six follow-up quests nobody has captured yet. objectives and rewards come from the wiki,
# the ids are ours, only vanguard and radio silence have their live ones. the texts are live's, typed off the wiki,
# but the finish lines of rerouting, hydra and in and out are ours. swap in the real ones once a dump has them
import json, os

PK, SKIER = '5935c25fb3acc3127c3d8cd9', '58330581ace78e27b8b10cee'
JAMMER = '5ac78a9b86f7741cca0bbd8d'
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

    def install(q, name, i, zone):
        return base(i, {'id': tag(q, name), 'target': [JAMMER], 'value': 1, 'plantTime': 15, 'zoneIds': [zone], 'conditionType': 'PlaceBeacon'})

    def reward(q, name, kind, extra):
        return {'id': tag(q, 'r/' + name), 'type': kind, 'unknown': False, 'availableInGameEditions': [], 'gameMode': [],
                'illustrationConfig': {'image': '', 'bigImage': '', 'isBigImage': False}, 'isHidden': False, 'isImportant': False, **extra}

    def give(q, name, tpl, count, stack=False, rounds=None):
        out = []
        for n in range(1 if stack else count):
            i = tag(q, f'r/{name}/{n}/i')
            size = count if stack else 1
            got = [{'_id': i, '_tpl': tpl, 'upd': {'StackObjectsCount': size}}]
            if rounds:  # an ammo pack comes empty otherwise
                got.append({'_id': tag(q, f'r/{name}/{n}/r'), '_tpl': rounds[0], 'parentId': i, 'slotId': 'cartridges', 'upd': {'StackObjectsCount': rounds[1]}})
            out.append(reward(q, f'{name}/{n}', 'Item', {'target': i, 'value': size, 'isEncoded': False, 'findInRaid': not stack,
                       'items': got, 'isDeliverByMail': True}))
        return out

    def unlock(q, name, tpl, level):
        i = tag(q, f'offer/{name}')
        return reward(q, 'u/' + name, 'AssortmentUnlock', {'target': i, 'loyaltyLevel': level, 'traderId': PK, 'items': [{'_id': i, '_tpl': tpl}]})

    def xp(q, n):
        return reward(q, 'xp', 'Experience', {'value': n})

    def quest(key, name, after, where, kind, image, finish, rewards, lines, texts, fail=None, live_id=None, trader=PK):
        q = live_id or mid('quest/' + key)
        start = [base(0, {'id': tag(key, 'after'), 'target': after, 'status': [4], 'availableAfter': 0, 'dispersion': 0,
                          'isFinisher': False, 'conditionType': 'Quest'})]
        o = {'_id': q, 'QuestName': '[UNTAR Control] ' + name, 'traderId': trader, 'location': where, 'image': image, 'type': kind,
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
        {find['id']: "Locate and obtain the UNTAR mobile unit's intelligence reports on Woods", hand['id']: 'Hand over the item',
         hunt['id']: 'Eliminate any 10 targets on Woods', peace['id']: 'Do not attack UNTAR officers', betray['id']: 'UNTAR officer killed'},
        # live's own text
        ["Let's get straight to business. We've lost contact with one of the units that was reconnoitering a route for our joint operation with the Emercom. Yes, the one we've already discussed.\n\n"
         "It's a small mobile convoy consisting of two SUVs. We lost contact with it in the northern part of the nature reserve, not far from an abandoned UNTAR checkpoint.\n\n"
         "Start your search there. Whatever happened to the unit, I need the intelligence reports they managed to collect. And one more thing. Aggression against peacekeepers must not go unpunished. You need to send that message to the Scavs who may have attacked the convoy. Honestly, you don't even have to look for the actual perpetrators. Any targets in that area will do.",
         'That is what we needed. We can start planning around it.', 'Are you testing my patience? You were supposed to send a message to those bandits in the woods, not carry out an act of sabotage! This kind of contract performance is simply unacceptable.'], [betray])

    # Decapitate the Hydra
    k = 'hydra'
    bosses = ['bossBoar', 'bossBully', 'bossGluhar', 'bossKilla', 'bossKnight', 'bossKojaniy', 'bossKolontay', 'bossPartisan', 'bossSanitar',
              'bossTagilla', 'bossZryachiy', 'bossKillaAgro', 'bossTagillaAgro']
    c = kills(k, 'bosses', 0, 3, bosses)
    hydra = quest(k, 'Decapitate the Hydra', rerouting, 'any', 'Elimination', '/files/quest/icon/untar_hydra.jpg', [c],
        [xp(k, 35000), *give(k, 'eur', EURO, 1200, True), *give(k, 'otv', '64abd93857958b4249003418', 2),
         unlock(k, 'afak', '60098ad7c2240c0fe85c570a', 1), unlock(k, 'surv12', '5d02797c86f774203f38e30a', 1)],
        {c['id']: 'Locate and neutralize any 3 bosses'},
        # live's own text
        ["Good to see you. We've managed to get approval for an evacuation route jointly planned with the Emercom. It runs through the entire city. We couldn't have done it without the intelligence reports you found. But the risk of attacks from Scavs and other armed gangs is still high. Something needs to be done about that.\n\n"
         "I want to disrupt their coordination and demonstrate our capabilities to any potential adversaries before the operation begins. To do that, we need to eliminate their leaders, and we need to make it count.\n\n"
         "You can choose the targets yourself. The important thing is to make sure everyone in Tarkov gets the message from the UNTAR contingent.",
         'Three fewer people giving orders. The route is calmer already.'])

    # Full Disclosure
    k = 'disclosure'
    scav = json.load(open(os.path.join(os.path.dirname(os.path.abspath(__file__)), 'scav_gear.json'), encoding='utf-8'))
    finish, lines = [], {}
    for n, (part, label) in enumerate([('weapons', 'Scav weapon'), ('armors', 'Scav body armor'), ('backpacks', 'Scav backpack'),
                                       ('rigs', 'Scav chest rig or plate carrier'), ('masks', 'face masks')]):
        find, hand = pair(k, part, n * 2, scav[part], 10, True)
        finish += [find, hand]
        lines[find['id']] = f'Find any {label} not associated with UNTAR in raid' if part != 'masks' else 'Find any face masks in raid'
        lines[hand['id']] = 'Hand over the items'
    disclosure = quest(k, 'Full Disclosure', hydra, 'any', 'PickUp', '/files/quest/icon/untar_disclosure.jpg', finish,
        [xp(k, 35000), *give(k, 'eur', EURO, 1800, True), *give(k, 'card', '5c94bbff86f7747ee735c08f', 2),
         unlock(k, 'famas', scav['famas'], 3), unlock(k, 'propital', '5c0e530286f7747fa1419862', 1)],
        lines,
        # live's own texts
        ["I've tried to get the green light for the operation, but my higher-ups are demanding additional reports. Maybe they want to publish something in advance to confirm that the evacuation can be carried out safely. We can't ignore potential risks to the reputation of the Blue Helmets, so we have to do everything according to the request from above. You spend a lot of time in the field and can help UNTAR. Bring me samples of the equipment and weapons you take from Scavs. The important thing is that none of these samples can be linked to the UN. You understand how costly it would be if our own publication were interpreted the wrong way. Everything must look authentic and leave no room for doubt.",
         "These samples will definitely be enough. Here's your payment for the work."])

    # Vanguard
    k = 'vanguard'
    city = kills(k, 'city', 0, 10, SCAVS, maps=['Interchange', 'TarkovStreets'])
    customs = kills(k, 'customs', 1, 7, SCAVS, maps=['bigmap'])
    shore = kills(k, 'shoreline', 2, 7, SCAVS, maps=['Shoreline'])
    vanguard = quest(k, 'Vanguard', disclosure, 'any', 'Elimination', '/files/quest/icon/untar_vanguard.jpg', [city, customs, shore],
        [xp(k, 35000), *give(k, 'eur', EURO, 1800, True), *give(k, 'intel', '5c12613b86f7743bbe2c3f76', 1),
         *give(k, 'maps', '62a0a124de7ac81993580542', 1),
         unlock(k, 'sj1', '5c0e531286f7747fa54205c2', 1), unlock(k, 'grizzly', '590c657e86f77412b013051d', 1)],
        {city['id']: 'Eliminate Scavs on Interchange or Streets of Tarkov', customs['id']: 'Eliminate Scavs on Customs',
         shore['id']: 'Eliminate Scavs on Shoreline'},
        # live's own texts
        ["We've sent our reports to the higher-ups. Now all that's left is the final security check of the route. If the operation by UNTAR and the Emercom is successful, most of the civilians still hiding in various parts of Tarkov will be evacuated from the city. So we want to use every resource available to ensure the evacuation is safe. You must check every area along the evacuation route and clear it of potential threats. Only the final result matters now, so you can use whatever means you see fit to get the job done.",
         "Almost there. I won't be able to involve you in the operation itself, because we don't want any private contractors accidentally appearing on camera. So before the operation begins, I'll have just one important order left for you. You'll be able to carry it out without crossing paths with the peacekeeping units or rescue teams."], live_id='6b13fea5c23250c6adddf5af')

    # Radio Silence
    k = 'radiosilence'
    spots = [('cardinal', 'untar_control_pk08_streets_cardinal', 'near the Cardinal complex on Streets of Tarkov'),
             ('razved', 'untar_control_pk08_streets_razvedchikov', 'on Razvedchikov St. on Streets of Tarkov'),
             ('ultra', 'untar_control_pk08_interchange_ultra', 'inside ULTRA mall on Interchange'),
             ('road', 'untar_control_pk08_customs_road', 'near the road on Customs'),
             ('lab', 'untar_control_pk08_customs_lab', 'near the med lab on Customs')]
    steps = [install(k, name, n, zone) for n, (name, zone, _) in enumerate(spots)]
    # the same famas offer as full disclosure's, which has to be done first. two would put the rifle in his shop twice
    rifle = {**unlock('disclosure', 'famas', scav['famas'], 3), 'id': tag(k, 'r/u/famas')}
    quest(k, 'Radio Silence', vanguard, 'any', 'Completion', '/files/quest/icon/UC2.jpg', steps,
        [xp(k, 40000), *give(k, 'eur', EURO, 1500, True), *give(k, 'gun', scav['famas'], 1), *give(k, 'mag', '61840bedd92c473c77021635', 3),
         *give(k, 'ammo', '657024e3c5d7d4cb4d07856a', 2, rounds=('54527ac44bdc2d36668b4567', 50)), *give(k, 'case', '59fb016586f7746d0d4b423a', 1),
         unlock(k, 'pnb', '637b6179104668754b72f8f5', 1), rifle],
        {c['id']: f'Install a Signal jammer at the GPS-marked location {where}' for c, (_, _, where) in zip(steps, spots)},
        # live's own texts
        ["Did you come alone? Good. The last thing we need to do before the evacuation begins is leave jammers at the designated locations. I hope you remember that this operation is secret and haven't drawn any unnecessary attention to yourself. The other contractors have already marked the required locations with GPS trackers. Now you need to visit each one and install the jammers. That's all.",
         "Did you follow the instructions to the letter? Excellent. Want to know anything else about the locations you've marked? You definitely don't have the required clearance, so I can't tell you anything more about the operation."], live_id='6b14001f3b0cc59d6f029861')

    # In and Out
    k = 'inandout'
    a = stash(k, 'psp', 0, ['5d80cb3886f77440556dbf09', '5d95d6fa86f77424484aa5e9'], 'untar_control_skier20_reserve_psp_lockers')
    b = stash(k, 'psv', 1, ['5d80cb5686f77440545d1286', '5d95d6be86f77424444eb3a7'], 'untar_control_skier20_reserve_psv2_forklift')
    out = counter(k, 'leave', 2, 1, 'Completion', [
        {'id': tag(k, 'leave/s'), 'dynamicLocale': False, 'status': ['Survived', 'Runner'], 'conditionType': 'ExitStatus'},
        {'id': tag(k, 'leave/l'), 'dynamicLocale': False, 'target': ['RezervBase'], 'conditionType': 'Location'},
        {'id': tag(k, 'leave/n'), 'dynamicLocale': False, 'exitName': 'reserve_secret_minefield', 'conditionType': 'ExitName'}])
    quest(k, 'In and Out', rerouting, '5704e5fad2720bc05b8b4567', 'Completion', '/files/quest/icon/untar_in_and_out.jpg', [a, b, out],
        [xp(k, 35000), *give(k, 'rub', ROUBLE, 280000, True), *give(k, 'trooper', '5c0e655586f774045612eeb2', 2)],
        {a['id']: 'Stash an RB-PSP1 key or RB-PSP2 key in the lockers between the PSP Warehouse on Reserve',
         b['id']: 'Stash an RB-PSV1 key or RB-PSV2 key in the yellow forklift near the PSV2 Warehouse on Reserve',
         out['id']: 'Survive and extract from Reserve through the Exit to Woods'},
        # live's own text
        ["Got a little job for you, mate. Dead easy. There are still places in Tarkov the UNTAR boys are too scared to set foot in. Reserve, for starters. Glukhar won't let them set up a checkpoint there, not a chance. The blue nutters aren't too keen on the idea either, especially with all the food and weapons left at the base. And right now, food's worth more than guns. Anyway, Peacekeeper's asked me to get everything ready for a quiet little operation. They'll go in along a route we've sorted, spend five minutes checking the warehouses they need, then get the hell out. The Pole's main concern is making sure there aren't any headlines about UN troops looting Russian State Reserve warehouses. All you need to do is leave the right keys in that bunker for the lads and scout a route through the minefield. Apparently there's still a path from the Contract Wars that the USECs cleared with their vehicles.",
         'Both keys were picked up. Nobody noticed, which is the point.'], trader=SKIER)
    return quests, text
