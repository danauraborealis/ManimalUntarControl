using System.Collections.Generic;
using System.IO;
using Path = System.IO.Path;
using System.Threading;
using System.Threading.Tasks;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.Image;
using SPTarkov.Common.Models.Logging;

namespace UntarControl.Server;

// the backport puts its modifiers in place at Preload + 1000, anything changed before that is lost
[Injectable(typePriority: OnLoadOrder.Preload + 2000)]
public sealed class PerkCorrections(Perks perks) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        perks.Correct();
        return Task.CompletedTask;
    }
}

// the backport's texts come at PostLoad, and the last one in wins
[Injectable(typePriority: OnLoadOrder.PostLoad + 10)]
public sealed class Texts(ModData data, LocaleTable locales) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        foreach (string file in data.Files("locales"))
        {
            string language = Path.GetFileNameWithoutExtension(file);
            if (!locales.Global.TryGetValue(language, out var table)) continue;
            table.AddTransformer(texts =>
            {
                foreach (var (key, text) in data.Load<Dictionary<string, string>>("locales/" + language + ".json"))
                    texts[key] = text;
                // the backport only has it in english and russian
                texts.TryAdd("ragfair/LockedByQuest", "You will be able to purchase other players' listings and put up your own once you have completed the task.");
                // nothing here is player versus player
                foreach (string key in new[] { "CharacterSelection/Title/Seasonal", "EGameMode/PvpSeason" })
                    if (texts.TryGetValue(key, out string mode)) texts[key] = mode.Replace("PvP", "PvE").Replace("PVP", "PVE");
                return texts;
            });
        }
        return Task.CompletedTask;
    }
}

// after the backport's own data, before the game controller checks the tables
[Injectable(InjectionType.Singleton, typePriority: OnLoadOrder.Preload + 10)]
public sealed class Loader(ISptLogger<Loader> log, ModData data, Season season, Characters characters, Perks perks, TraderPerks traderPerks, HideoutPerks hideoutPerks, Restarts restarts, Containers containers, FikaRules fika, Flea flea, BotTable bots, BotConfig botConfig, TemplateTable templates,
    TradersTable traders, ImageRouterService images) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        AddSoldiers();
        flea.SetTanks();
        foreach (var (id, quest) in data.Quests)
            templates.Quests.TryAdd(id, quest);
        AddPictures();
        AddOffers();
        traderPerks.SetUp();
        int boxes = containers.Add();

        SeasonPatches.Season = season;
        SeasonPatches.Characters = characters;
        SeasonPatches.Perks = perks;
        SeasonPatches.Traders = traderPerks;
        SeasonPatches.Hideout = hideoutPerks;
        SeasonPatches.Restarts = restarts;
        SeasonPatches.Flea = flea;
        foreach (AbstractPatch patch in new AbstractPatch[]
        {
            new MapListPatch(), new RaidMapPatch(), new SquadChancePatch(), new CarPatch(), new QuestListPatch(),
            new RequestPatch(), new ModePatch(), new CardPatch(), new LauncherListPatch(), new NamePatch(),
            new ReservedNamePatch(), new CreationPatch(), new LoginPatch(), new RaidEndPatch(), new EpsilonPatch(),
            new ServicesPatch(), new BarterPatch(), new InsurancePricePatch(), new InsurancePayPatch(), new HideoutPatch(), new SkillGainPatch(),
            new FleaSearchPatch(), new FleaFilterPatch(), new FleaOfferPatch(), new FleaBuyPatch(), new FleaBuyPlayerPatch(), new FleaSellPatch(),
            new FleaLevelPatch(), new FleaCommissionPatch(), new FleaBillPatch(), new FleaLetterPatch(), new FleaSalesPatch()
        })
            patch.Enable();
        fika.Enable();
        log.Success($"[{BuildInfo.DisplayName}] {ModData.Roles.Length} soldier types, {data.Maps.Count} maps, {data.Quests.Count} quests, {boxes} UN container spots");
        return Task.CompletedTask;
    }

    private void AddSoldiers()
    {
        // newer backports have the soldiers with live's full name list
        foreach (string file in data.Files("bots"))
            if (!bots.Types.ContainsKey(Path.GetFileNameWithoutExtension(file)))
                bots.Types[Path.GetFileNameWithoutExtension(file)] = data.Load<BotType>("bots/" + Path.GetFileName(file));

        var added = data.Load<BotSettings>("bot-config.json");
        foreach (var (role, count) in added.PresetBatch) botConfig.PresetBatch.TryAdd(role, count);
        foreach (var (role, wear) in added.Durability) botConfig.Durability.BotDurabilities.TryAdd(role, wear);
        foreach (var (role, gear) in added.Equipment) botConfig.Equipment.TryAdd(role, gear);
        foreach (var (role, limits) in added.SpawnLimits) botConfig.ItemSpawnLimits.TryAdd(role, limits);
        botConfig.BotRolesThatMustHaveUniqueName.UnionWith(added.UniqueNames);
    }

    // routes are lower case and without the ending. spt fills in its own later and wins
    private void AddPictures()
    {
        foreach (string file in data.Files("pictures", "*.jpg"))
            images.AddRoute("/files/quest/icon/" + Path.GetFileNameWithoutExtension(file).ToLowerInvariant(), file);
    }

    private void AddOffers()
    {
        foreach (var offer in data.Load<List<Offer>>("offers.json"))
        {
            var trader = traders[offer.Trader];
            MongoId id = offer.Items[0].Id;
            trader.Assort.Items.AddRange(offer.Items);
            trader.Assort.BarterScheme[id] = [[new BarterScheme { Count = offer.Price, Template = offer.Currency }]];
            trader.Assort.LoyalLevelItems[id] = offer.Level;
            if (!trader.QuestAssort.TryGetValue(offer.Phase, out var unlocks))
                trader.QuestAssort[offer.Phase] = unlocks = [];
            unlocks[id] = offer.Quest;
        }
    }
}
