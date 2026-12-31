using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Helpers.Items;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Hideout;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Eft.Seasons;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Enums.Hideout;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Routers;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.Commerce;
using SPTarkov.Server.Core.Utils;

namespace UntarControl.Server;

// the game sends the modifiers picked at creation and SPT ignores them. what works during play is the client's job,
// what a character starts with is done here
[Injectable(InjectionType.Singleton)]
public sealed class Perks(ModData data, SeasonTable season, SaveServer saves, Characters characters, HideoutController hideout, EventOutputHolder outputs,
    MailSendService mail, ItemHelper items, TemplateTable templates, RandomUtil random, TimeUtil time)
{
    private static readonly MongoId JuiceTime = new("69c406731d8aec4a2b0551bd");
    private const string HideoutEffect = "hideout_area_starting_level";
    private const string DeadlineKey = "untarControlDeadline", EscapedKey = "untarControlEscaped";
    private Dictionary<MongoId, Dictionary<MongoId, int>> _mails;

    // live's juice perk covers all four juices, the backport's list lets one of them count
    internal void Correct()
    {
        foreach (var perk in season.Perks.Personal.Where(p => p.Id == JuiceTime))
            foreach (var effect in perk.Effects) effect.RandomSlotCount = 4;
    }

    // characters made before 0.1.1 got one juice
    internal void AddJuices(MongoId id)
    {
        if (!characters.IsSeason(id) || saves.GetProfile(id).CharacterData?.PmcData?.SeasonalPerkEffectParameters?.Allergy is not { } known || !known.TryGetValue(JuiceTime, out var mine)) return;
        foreach (var effect in season.Perks.Personal.Where(p => p.Id == JuiceTime).SelectMany(p => p.Effects))
            mine.TargetItems = mine.TargetItems.Union(Fitting(effect)).ToList();
    }

    // characters made before 0.1.3 still have the wall up, and the gym and hall of fame are behind it
    internal void KnockDownWall(MongoId id)
    {
        if (!characters.IsSeason(id) || saves.GetProfile(id).CharacterData?.PmcData is not { Hideout.Areas: not null, SeasonalPerks: { Count: > 0 } own } pmc) return;
        foreach (var effect in season.Perks.Personal.Where(p => own.Contains(p.Id)).SelectMany(p => p.Effects).Where(e => e.EffectId == HideoutEffect))
            BuildUp(effect, pmc, id);
    }

    private List<MongoId> Fitting(SeasonalPerkEffect effect) =>
        templates.Items.Values.Where(i => i.Type == "Item" && Fits(effect.ItemFilter, i.Id)).Select(i => i.Id).ToList();

    internal async Task<string> Finish(ValueTask<string> creation, ProfileCreateRequestData request, MongoId id)
    {
        string made = await creation;
        if (!characters.IsSeason(id)) return made;

        var profile = saves.GetProfile(id);
        var pmc = profile.CharacterData.PmcData;
        var picked = request.ExtensionData.TryGetValue("seasonalPerkIds", out object sent) && sent is JsonElement { ValueKind: JsonValueKind.Array } list
            ? list.EnumerateArray().Select(e => e.GetString()).ToHashSet() : [];
        var perks = season.Perks.Common.Concat(season.Perks.Personal.Where(p => picked.Contains(p.Id))).ToList();
        pmc.SeasonalPerks = perks.Select(p => p.Id).ToList();

        // nobody wants the tutorial a second time
        if (characters.Main(id) is var main && main != id && saves.GetProfile(main).SptData?.TutorialCompleted == true)
            profile.SptData.TutorialCompleted = true;

        foreach (var perk in perks)
            foreach (var effect in perk.Effects)
                Start(effect, perk, pmc, id);
        SendMail(id);
        await saves.SaveProfileAsync(id);
        return made;
    }

    private void Start(SeasonalPerkEffect effect, SeasonalPerk perk, PmcData pmc, MongoId id)
    {
        switch (effect.EffectId)
        {
            case "skill_level_preset":
                // 39 is level 40 on live. only the modifier that sets every skill means its number as it stands
                int level = effect.IntValue.Value + (effect.SkillIds.Count > 2 ? 0 : 1);
                foreach (string name in effect.SkillIds)
                    if (Enum.TryParse(name, out SkillTypes type) && pmc.GetSkillFromProfile(type) is { } skill)
                        skill.Progress = Math.Max(skill.Progress, level * 100);
                break;
            case HideoutEffect:
                BuildUp(effect, pmc, id);
                break;
            case "trader_starting_standing":
                foreach (var trader in effect.TraderIds)
                    if (pmc.TradersInfo.TryGetValue(trader, out var info)) info.Standing = More<double>(effect, "standing");
                break;
            case "allergy":
                var known = (pmc.SeasonalPerkEffectParameters ??= new SeasonalPerkEffectParameters()).Allergy ??= [];
                if (!known.TryGetValue(perk.Id, out var mine)) known[perk.Id] = mine = new AllergyPerkEffectParameters { TargetItems = [] };
                mine.TargetItems.AddRange(random.DrawRandomFromList(Fitting(effect), effect.RandomSlotCount ?? 1, false));
                break;
            case "empty_profile":
                Strip(pmc);
                break;
            case "timed_wipe":
                StartClock(id);
                break;
        }
    }

    private void BuildUp(SeasonalPerkEffect effect, PmcData pmc, MongoId id)
    {
        int level = More<int>(effect, "level");
        var types = More<int[]>(effect, "areaTypes");
        var low = pmc.Hideout.Areas.Where(a => types.Contains((int)a.Type) && a.Level < level).ToList();
        if (low.Count == 0) return;

        // building teaches, being given a hideout doesn't
        var skill = pmc.GetSkillFromProfile(SkillTypes.HideoutManagement);
        double before = skill?.Progress ?? 0;
        foreach (var area in low)
            for (int left = level - (area.Level ?? level); left > 0; left--)
            {
                // the wall's first stages build themselves over hours, and SPT won't finish them while that clock runs
                area.CompleteTime = 0;
                area.Constructing = false;
                hideout.UpgradeComplete(pmc, new HideoutUpgradeCompleteRequestData { AreaType = area.Type }, id, outputs.GetOutput(id));
            }
        if (skill != null) skill.Progress = before;
        // the game loads the finished hideout, it doesn't need to hear about it again
        outputs.ResetOutput(id);
    }

    // live leaves nothing but the dogtag and empty pockets, not even a container
    private static void Strip(PmcData pmc)
    {
        var inventory = pmc.Inventory;
        string body = inventory.Equipment.ToString();
        string pockets = inventory.Items.FirstOrDefault(i => i.ParentId == body && i.SlotId == "Pockets")?.Id.ToString();
        var gone = inventory.Items.Where(i => i.ParentId != null && (i.ParentId == inventory.Stash.ToString() || i.ParentId == pockets || i.ParentId == body && i.SlotId is not ("Pockets" or "Dogtag")))
            .SelectMany(i => inventory.Items.GetItemWithChildren(i.Id)).Select(i => i.Id).ToHashSet();
        inventory.Items.RemoveAll(i => gone.Contains(i.Id));
        inventory.FastPanel?.Clear();
    }

    // what crafting, the gym, trading and repairs teach is added here and not in the game, and SPT doesn't know the modifiers
    internal double SkillGain(PmcData pmc, SkillTypes skill)
    {
        if (pmc.SeasonalPerks is not { Count: > 0 } own) return 1;
        double gain = 1;
        foreach (var perk in season.Perks.Common.Concat(season.Perks.Personal).Where(p => own.Contains(p.Id)))
        {
            if (perk.ExtensionData.TryGetValue("worksInLobby", out object lobby) && lobby is JsonElement { ValueKind: JsonValueKind.False }) continue;
            foreach (var effect in perk.Effects.Where(e => e.SkillIds?.Contains(skill.ToString()) == true))
            {
                if (effect.EffectId == "skill_not_growing") return 0;
                if (effect.EffectId == "skill_experience_multiplicator") gain += (effect.Multiplicator ?? 1) - 1;
            }
        }
        return Math.Max(gain, 0);
    }

    // deadline: out of time and the story isn't finished
    internal void MeetDeadline(MongoId main)
    {
        if (data.Settings.DeadlineWipes && characters.SeasonSave(main) is { } id && TimeLeft(id, out _) <= 0) characters.Wipe(main, id);
    }

    // for the menu: the seconds left, "escaped" once when the story was finished in time, 0 for everyone else
    internal string Countdown(MongoId id)
    {
        if (!data.Settings.DeadlineWipes || !characters.IsSeason(id)) return "0";
        if (TimeLeft(id, out bool finished) is { } left) return Math.Max(left, 1).ToString();
        return finished && saves.GetProfile(id).ProfileInfo.ExtensionData.TryAdd(EscapedKey, "true") ? "escaped" : "0";
    }

    private long? TimeLeft(MongoId id, out bool finished)
    {
        finished = false;
        if (saves.GetProfile(id).CharacterData?.PmcData is not { SeasonalPerks: { Count: > 0 } own } pmc) return null;
        var effect = season.Perks.Personal.Where(p => own.Contains(p.Id)).SelectMany(p => p.Effects).FirstOrDefault(e => e.EffectId == "timed_wipe");
        if (effect == null) return null;
        finished = More<JsonElement[]>(effect, "cancelConditions").Any(c => pmc.Quests?.Any(q =>
            q.QId.ToString() == c.GetProperty("target").GetString() && c.GetProperty("status").EnumerateArray().Any(s => s.GetInt32() == (int)q.Status)) == true);
        if (finished) return null;

        // characters from 0.1.0 were promised they'd stay, their time starts now
        if (!saves.GetProfile(id).ProfileInfo.ExtensionData.TryGetValue(DeadlineKey, out object since))
        {
            since = StartClock(id);
            saves.SaveProfileAsync(id).GetAwaiter().GetResult();
        }
        return long.Parse(since.ToString()) + More<JsonElement[]>(effect, "wipeConditions")[0].GetProperty("value").GetInt64() - time.GetTimeStamp();
    }

    private object StartClock(MongoId id) => saves.GetProfile(id).ProfileInfo.ExtensionData[DeadlineKey] = time.GetTimeStamp().ToString();

    private bool Fits(SeasonalPerkItemFilter filter, MongoId item) =>
        filter.Include.Any(f => Fits(f, item)) && !filter.Exclude.Any(f => Fits(f, item));

    private bool Fits(SeasonalPerkFilterEntry entry, MongoId item) =>
        entry.Field == "_tpl" ? item == entry.Value : items.IsOfBaseclass(item, entry.Value);

    // the letters some modifiers bring, one now and the next ones when their time is up
    internal void SendMail(MongoId id)
    {
        if (!characters.IsSeason(id) || saves.GetProfile(id).CharacterData?.PmcData?.SeasonalPerks is not { Count: > 0 } own) return;
        _mails ??= data.Load<Dictionary<MongoId, Dictionary<MongoId, int>>>("perk-mail.json");
        var notes = saves.GetProfile(id).ProfileInfo.ExtensionData;
        foreach (var effect in season.Perks.Personal.Where(p => own.Contains(p.Id)).SelectMany(p => p.Effects))
        {
            if (effect.EffectId != "scheduled_mail" || !_mails.TryGetValue(effect.MailTemplateId.Value, out var content)) continue;
            string key = "untarControlMail" + effect.MailTemplateId;
            if (notes.TryGetValue(key, out object last) && long.Parse(last.ToString()) + effect.PeriodUnixSeconds > time.GetTimeStamp()) continue;
            notes[key] = time.GetTimeStamp().ToString();
            string perk = season.Perks.Personal.First(p => p.Effects.Contains(effect)).Id;
            mail.SendLocalisedSystemMessageToPlayer(id, perk + " name", content.SelectMany(c => Stacks(c.Key, c.Value)).ToList(), []);
        }
    }

    private IEnumerable<Item> Stacks(MongoId template, int count) =>
        items.SplitStack(new Item { Id = new MongoId(), Template = template, Upd = new Upd { StackObjectsCount = count } });

    private static T More<T>(SeasonalPerkEffect effect, string name) =>
        effect.ExtensionData.TryGetValue(name, out object value) && value is JsonElement json ? json.Deserialize<T>() : default;
}
