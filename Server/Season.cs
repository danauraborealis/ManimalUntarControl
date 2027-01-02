using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Location;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Utils.Cloners;

namespace UntarControl.Server;

[Injectable(InjectionType.Singleton)]
public sealed class Season(ModData data, Characters characters, Headless headless, Containers containers, ICloner cloner, LocationTable locations)
{
    private readonly ConditionalWeakTable<LocationBase, object> _seasonRaids = new();

    // the season opens exits to both sides of a map, and these spawns stand inside the trailer park exit on customs
    // and road to customs on shoreline. you'd be out of the raid right after it starts
    private static readonly HashSet<string> SpawnsInExits =
    [
        "62a46181-d31d-4abb-855d-3e24886e171b", "b523d044-6957-4cd1-b039-b653cd4acbe4", "c26390c5-80e1-428e-a11f-5d34d33fcc69",
        "c838176a-28e6-4871-89a2-827ec044b3f4", "fd246e19-a658-4f37-ad29-43b37ca413a1",
        "0d4d2d64-9c67-4369-92c6-993bdcc2745f", "11941eb6-c3a3-4386-b873-8afa20560fcf", "7fd13404-5b44-4bff-b18b-b42ff698b52c",
        "914d1a86-0305-4e7c-b9ab-913ca92c1233", "c2b1f531-0bb7-48f1-9ec8-9adf34f5260e"
    ];

    // personnel files, tests and medical, season 1 to 2
    private static readonly Dictionary<MongoId, MongoId> NewDocuments = new()
    {
        ["6a317b9692cfdcddcb02a58e"] = "6aede7f459cabf487f9259ad",
        ["6a31828557705071410ca00e"] = "6aede7f7493dd60fdd6aec84",
        ["6a3182dc6cd8de21cf0a3a7d"] = "6aede7f95a386fe500765966"
    };

    // the map list hands out the shared maps, so a season player gets copies
    internal void ChangeMapList(LocationsGenerateAllResponse answer, MongoId session)
    {
        if (!headless.MayBeSeason(session)) return;
        foreach (var (id, map) in answer.Locations.ToList())
        {
            if (map.BotLocationModifier == null) continue;
            var copy = cloner.Clone(map);
            ChangeMap(copy);
            SetPmcOdds(copy);
            answer.Locations[id] = copy;
        }
    }

    internal void ChangeRaidMap(LocationBase map, MongoId session, bool withLoot)
    {
        bool season = headless.IsSeason(session);
        containers.Sort(map, season);
        if (withLoot && string.Equals(map.Id, "Icebreaker", StringComparison.OrdinalIgnoreCase)) UpdateDocuments(map);
        if (!season) return;
        _seasonRaids.AddOrUpdate(map, this);
        ChangeMap(map);
        if (withLoot && string.Equals(map.Id, "Woods", StringComparison.OrdinalIgnoreCase))
        {
            // in one of the unit's two cars
            var spots = data.Load<List<SpawnpointTemplate>>("woods-intel.json");
            map.Loot = (map.Loot ?? []).Append(spots[Random.Shared.Next(spots.Count)]).ToList();
        }
    }

    // the backport has season 2 documents for every map but this one
    private static void UpdateDocuments(LocationBase map)
    {
        var items = (map.Loot ?? []).SelectMany(point => point.Items).ToList();
        if (items.Any(item => NewDocuments.ContainsValue(item.Template))) return;
        foreach (var item in items)
            if (NewDocuments.TryGetValue(item.Template, out var now)) item.Template = now;
    }

    internal bool IsSeasonRaid(LocationBase map) => _seasonRaids.TryGetValue(map, out _);

    // runs after the server wrote its own PMC odds, which are 85-100% hostile
    internal void MixPmcSquads(LocationBase map)
    {
        if (IsSeasonRaid(map)) SetPmcOdds(map);
    }

    private void SetPmcOdds(LocationBase map)
    {
        foreach (var entry in map.BotLocationModifier.AdditionalHostilitySettings ?? [])
        {
            if (!IsPmc(entry)) continue;
            entry.UsecEnemyChance = entry.BearEnemyChance = data.Settings.HostilePmcSquads;
        }
    }

    private static bool IsPmc(AdditionalHostilitySettings entry) =>
        entry.BotRole.Equals("pmcUSEC", StringComparison.OrdinalIgnoreCase) || entry.BotRole.Equals("pmcBEAR", StringComparison.OrdinalIgnoreCase);

    internal void HideQuests(List<Quest> quests, MongoId session)
    {
        if (quests.Count > 0 && !characters.IsSeason(session))
            quests.RemoveAll(q => data.Quests.ContainsKey(q.Id));
    }

    // the season's cars are paid in euros and Fence doesn't care about them. true when handled here
    internal bool TakeCar(string exit, PmcData pmc, MongoId session)
    {
        if (!characters.IsSeason(session)) return false;
        if (pmc.CarExtractCounts != null) pmc.CarExtractCounts[exit] = pmc.CarExtractCounts.GetValueOrDefault(exit) + 1;
        return true;
    }

    private void ChangeMap(LocationBase map)
    {
        if (!data.Maps.TryGetValue(map.Id.ToLowerInvariant(), out var changes)) return;
        foreach (var wave in cloner.Clone(changes.Waves))
        {
            wave.BossChance = Math.Clamp((wave.BossChance ?? 0) * data.Settings.SpawnScale, 0, 100);
            map.BossLocationSpawn.Add(wave);
        }
        // three of the season's vents are an old way out that now wants your backpack off, same spot: only one can stay
        map.Exits = map.Exits.Where(e => changes.Exits.All(own => own.Name != e.Name + "_vent")).Select(e => changes.Exits.FirstOrDefault(own => own.Name == e.Name) is { } season ? cloner.Clone(season) : e)
            .Concat(changes.Exits.Where(own => map.Exits.All(e => e.Name != own.Name)).Select(cloner.Clone)).ToList();
        map.SpawnPointParams = map.SpawnPointParams.Where(s => !SpawnsInExits.Contains(s.Id)).ToList();

        var hostility = (map.BotLocationModifier.AdditionalHostilitySettings ?? []).ToList();
        // low level ground zero has no pmc entries of its own
        if (!hostility.Any(IsPmc))
            hostility.AddRange(locations.SandboxHigh.Base.BotLocationModifier.AdditionalHostilitySettings.Where(IsPmc).Select(cloner.Clone));
        foreach (var other in changes.Others)
        {
            var known = hostility.FirstOrDefault(h => h.BotRole.Equals(other.BotRole, StringComparison.OrdinalIgnoreCase));
            if (known == null) continue;
            known.AlwaysEnemies = Join(known.AlwaysEnemies, other.AlwaysEnemies);
            known.AlwaysFriends = Join(known.AlwaysFriends, other.AlwaysFriends);
            known.Neutral = Join(known.Neutral, other.Neutral);
        }
        hostility.AddRange(cloner.Clone(changes.Soldiers));
        map.BotLocationModifier.AdditionalHostilitySettings = hostility;
    }

    private static HashSet<string> Join(HashSet<string> known, HashSet<string> added) => added == null ? known : [.. known ?? [], .. added];
}
