using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.AspNetCore.Http;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Game;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Eft.Launcher;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Utils;

namespace UntarControl.Server;

// the season character is a save of its own that names the profile it belongs to. the launcher and the game only ever
// use the main id, requests are pointed at the season save while that character is being played
[Injectable(InjectionType.Singleton)]
public sealed class Characters(SaveServer saves, HashUtil hash, GameController game)
{
    private const string SeasonMode = "pvp-season";
    private const string OwnerKey = "untarControlSeasonOf";
    private const string PlayingKey = "untarControlPlayingSeason";
    private const string WipedKey = "untarControlWiped";
    private const string Saves = "user/profiles", Wiped = "user/untarcontrol/wiped";
    private const string SessionCookie = "PHPSESSID";

    // these are about the account, not about one of its characters
    private static readonly string[] AccountPaths = ["/launcher", "/client/game/mode", "/v2/client/game/profiles", "/fika/raid/headless/start"];

    private readonly ConcurrentDictionary<MongoId, MongoId> _seasonSaves = new();

    internal bool IsSeason(MongoId id) => Note(id, OwnerKey) != null;

    internal MongoId Main(MongoId id) => Note(id, OwnerKey) is { } owner && saves.ProfileExists(owner) ? new MongoId(owner) : id;

    internal MongoId Playing(MongoId main) => Note(main, PlayingKey) != null ? SeasonSave(main) ?? main : main;

    internal bool AnySeason() => saves.GetProfiles().Keys.Any(IsSeason);

    internal void PointRequest(HttpContext context)
    {
        if (!context.Request.Cookies.TryGetValue(SessionCookie, out string sent) || !MongoId.IsValidMongoId(sent)) return;
        MongoId main = Main(sent);
        MongoId wanted = AccountPaths.Any(p => context.Request.Path.StartsWithSegments(p)) ? main : Playing(main);
        if (wanted != sent)
            context.Request.Headers.Cookie = context.Request.Headers.Cookie.ToString().Replace(sent, wanted);
    }

    // kept in the save and written at once, so a server restart mid game doesn't drop you onto the other character
    internal void SwitchTo(string mode, MongoId main)
    {
        var info = saves.GetProfile(main).ProfileInfo;
        bool season = mode == SeasonMode;
        if (season == (Note(main, PlayingKey) != null)) return;
        if (season && SeasonSave(main) == null) AddSeasonSave(info);
        if (season) info.ExtensionData[PlayingKey] = "true";
        else info.ExtensionData.Remove(PlayingKey);
        saves.SaveProfileAsync(main).GetAwaiter().GetResult();
    }

    internal void FillCard(Dictionary<string, CharacterSelectionProfileData> cards, MongoId id, ProfileController controller)
    {
        if (IsSeason(id)) return;
        if (SeasonSave(id) is not { } save)
        {
            cards[SeasonMode] = new CharacterSelectionProfileData { Status = "empty" };
            return;
        }
        var card = controller.GetCharacterSelectionProfiles(save)["pve"];
        if (card.Status == "available") card.SeasonalInfo = Info(saves.GetProfile(save).CharacterData.PmcData);
        cards[SeasonMode] = card;
    }

    internal void HideSeasonSaves(List<MiniProfile> profiles) => profiles.RemoveAll(p => Main(p.ProfileId) != p.ProfileId);

    // his quests are the season, and normally he is one of the last traders to open up
    internal void UnlockPeacekeeper(MongoId id)
    {
        if (IsSeason(id) && saves.GetProfile(id).CharacterData?.PmcData?.TradersInfo?.TryGetValue(TraderPerks.Peacekeeper, out var him) == true) him.Unlocked = true;
    }

    // both characters may carry the same name
    internal bool NameIsMine(string name, MongoId id)
    {
        MongoId main = Main(id);
        return saves.GetProfiles().Where(p => p.Key != id && Main(p.Key) != main)
            .All(p => !string.Equals(p.Value.CharacterData?.PmcData?.Info?.LowerNickname, name, StringComparison.OrdinalIgnoreCase));
    }

    // put aside rather than destroyed. moved back into the profiles folder it works again
    internal void Wipe(MongoId main, MongoId season)
    {
        saves.SaveProfileAsync(season).GetAwaiter().GetResult();
        Directory.CreateDirectory(Wiped);
        File.Copy($"{Saves}/{season}.json", $"{Wiped}/{season}.json", true);
        saves.RemoveProfile(season);
        _seasonSaves.TryRemove(main, out _);
        var notes = saves.GetProfile(main).ProfileInfo.ExtensionData;
        notes.Remove(PlayingKey);
        notes[WipedKey] = "true";
        saves.SaveProfileAsync(main).GetAwaiter().GetResult();
    }

    // the game says it once
    internal bool TakeWipeNotice(MongoId id)
    {
        MongoId main = Main(id);
        if (Note(main, WipedKey) == null) return false;
        saves.GetProfile(main).ProfileInfo.ExtensionData.Remove(WipedKey);
        return true;
    }

    internal MongoId? SeasonSave(MongoId main)
    {
        if (_seasonSaves.TryGetValue(main, out var known) && saves.ProfileExists(known)) return known;
        foreach (var (id, _) in saves.GetProfiles())
            if (Note(id, OwnerKey) == main.ToString())
                return _seasonSaves[main] = id;
        return null;
    }

    private void AddSeasonSave(Info main)
    {
        var info = new Info
        {
            ProfileId = new MongoId(), ScavengerId = new MongoId(), Aid = hash.GenerateAccountId(), Username = main.Username + " (season)",
            IsWiped = true, Edition = main.Edition
        };
        info.ExtensionData[OwnerKey] = main.ProfileId.Value.ToString();
        saves.CreateProfile(info);
        saves.LoadProfileAsync(info.ProfileId.Value).GetAwaiter().GetResult();
    }

    private CharacterSelectionSeasonalInfo Info(PmcData pmc)
    {
        var season = game.GetActiveSeason().Season;
        var counters = pmc.Stats?.Eft?.OverallCounters?.Items ?? [];
        double Count(params string[] key) => counters.FirstOrDefault(c => c.Key != null && c.Key.SetEquals(key))?.Value ?? 0;
        double deaths = Count("Deaths");
        return new CharacterSelectionSeasonalInfo
        {
            SeasonNameLocalizationKey = season?.Id.ToString(),
            SeasonEndAt = DateTimeOffset.FromUnixTimeSeconds(season?.EndTs ?? 0).ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
            KdPmc = Math.Round(Count("Kills") / Math.Max(deaths, 1), 2),
            RaidsSurvivedPmc = (int)(Count("ExitStatus", "Survived", "Pmc") + Count("ExitStatus", "Transit", "Pmc")),
            SelectedSeasonalPerkIds = pmc.SeasonalPerks ?? [],
            BattlePassRewards = [],
            Achievements = new CharacterSelectionAchievements { CompletedAchievementIds = pmc.Achievements?.Keys.ToList() ?? [] },
            StoryChapters = new CharacterSelectionStoryChapters { Completed = 0, Total = 10 }
        };
    }

    private string Note(MongoId id, string key) =>
        saves.ProfileExists(id) && saves.GetProfile(id).ProfileInfo?.ExtensionData?.TryGetValue(key, out object value) == true ? value?.ToString() : null;
}
