using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using System.Text.Json.Serialization;
using HarmonyLib;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Helpers.Ragfair;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.ItemEvent;
using SPTarkov.Server.Core.Models.Eft.Ragfair;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Dialog;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables.Globals;
using SPTarkov.Server.Core.Routers;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.Commerce;
using SPTarkov.Server.Core.Services.Ragfair;
using SPTarkov.Server.Core.Utils;

namespace UntarControl.Server;

public sealed record FleaGoal
{
    [JsonPropertyName("quest")] public MongoId Quest { get; init; }
    [JsonPropertyName("offers")] public int Offers { get; init; }
    [JsonPropertyName("commission")] public double Commission { get; init; }
    [JsonPropertyName("letterHours")] public int LetterHours { get; init; }
    [JsonPropertyName("itemLevel")] public int ItemLevel { get; init; }
}

// the season's flea market: traders only until Peacekeeper has his fuel, then in steps and in euros
[Injectable(InjectionType.Singleton)]
public sealed class Flea(ModData data, Characters characters, SaveServer saves, TraderPerks perks, HandbookHelper handbook, HttpResponseUtil http, EventOutputHolder outputs, RagfairOfferHelper offers, GlobalTable globals)
{
    private const string UnsoldLetter = "5bdabfe486f7743e1665df6e 0";

    // set for the length of a request: the fee has no idea who pays it, and the level check who asks
    [ThreadStatic] internal static double? Commission;
    [ThreadStatic] internal static int? ItemLevel;
    internal static bool ForSeason => ItemLevel != null;

    private List<FleaGoal> _goals;
    private List<FleaGoal> Goals => _goals ??= data.Load<List<FleaGoal>>("flea.json");

    internal void SetTanks()
    {
        for (int i = 0; i < Goals.Count && i < data.Settings.FuelTanks.Length; i++)
            foreach (var tanks in data.Quests[Goals[i].Quest].Conditions.AvailableForFinish)
                tanks.Value = Math.Max(1, data.Settings.FuelTanks[i]);
    }

    internal bool IsSeason(MongoId id) => characters.IsSeason(id);

    // null while it's closed to other players' offers
    internal FleaGoal Terms(MongoId id)
    {
        if (saves.GetProfile(id).CharacterData?.PmcData?.Quests is not { } quests || perks.Effects(id, "flea_market_npc_only").Count > 0) return null;
        FleaGoal reached = null;
        foreach (var goal in Goals)
        {
            if (!quests.Exists(q => q.QId == goal.Quest && q.Status == QuestStatusEnum.Success)) break;
            reached = goal;
        }
        return reached;
    }

    // the season goes by its tasks where the normal market goes by the player's level
    internal int? LevelOf(MongoId id) => !IsSeason(id) ? null : Terms(id) is { } terms ? Math.Max(terms.ItemLevel, (int)globals.Configuration.RagFair.MinUserLevel) : 0;

    // the two characters trade on markets of their own
    internal bool OtherMarket(RagfairOffer offer, bool season) => offer.IsPlayerOffer() && IsSeason(offer.User.Id) != season;

    internal bool Shows(RagfairOffer offer, MongoId id)
    {
        if (offer.IsTraderOffer()) return true;
        bool season = IsSeason(id);
        return !OtherMarket(offer, season) && (!season || Terms(id) != null);
    }

    // offers are shared by everybody, so only copies get changed
    internal RagfairOffer Priced(RagfairOffer offer, MongoId id)
    {
        if (offer.IsTraderOffer())
        {
            int more = perks.MoreBarter(offer.User.Id, id);
            return more == 0 || offer.Requirements.All(r => TraderPerks.IsMoney(r.TemplateId)) ? offer
                : offer with { Requirements = offer.Requirements.Select(r => TraderPerks.IsMoney(r.TemplateId) ? r : r with { Count = r.Count + more }).ToList() };
        }
        if (!offer.Requirements.Any(r => TraderPerks.IsMoney(r.TemplateId) && r.TemplateId != Money.EUROS)) return offer;
        return offer with
        {
            Requirements = offer.Requirements.Select(r => !TraderPerks.IsMoney(r.TemplateId) || r.TemplateId == Money.EUROS ? r
                : r with { TemplateId = Money.EUROS, Count = handbook.FromRoubles(handbook.InRoubles(r.Count ?? 0, r.TemplateId), Money.EUROS) }).ToList()
        };
    }

    // rounded up the way live's client does it
    internal double Fee(double roubles) => Math.Ceiling(Math.Round(roubles / handbook.GetTemplatePrice(Money.EUROS), 6));

    internal string Refusal(AddOfferRequestData request, PmcData pmc, MongoId id)
    {
        if (Terms(id) is not { } terms) return "The flea market is closed for this character";
        if (request.Requirements?.Any(r => r.Template != Money.EUROS) == true) return "Peacekeeper's market only takes euros";
        return pmc.RagfairInfo?.Offers?.Count >= terms.Offers ? $"No more than {terms.Offers} own offers at a time" : null;
    }

    internal ItemEventRouterResponse Refuse(MongoId id, string why) =>
        http.AppendErrorToOutput(outputs.GetOutput(id), why, BackendErrorCodes.RagfairUnavailable);

    // Ragman is out of it
    internal void Address(SendMessageDetails letter)
    {
        if (letter.Trader != Traders.RAGMAN || (letter.Sender != MessageType.FleamarketMessage && letter.TemplateId != UnsoldLetter) || !IsSeason(letter.RecipientId)) return;
        letter.Trader = TraderPerks.Peacekeeper;
        if (Terms(letter.RecipientId) is { } terms) letter.ItemsMaxStorageLifetimeSeconds = terms.LetterHours * 3600L;
    }

    // the server only sells for characters that have the normal market's level
    internal void SellForLowLevels()
    {
        foreach (var (id, save) in saves.GetProfiles())
            if (save.CharacterData?.PmcData is { RagfairInfo.Offers.Count: > 0 } pmc && pmc.Info?.Level < globals.Configuration.RagFair.MinUserLevel && IsSeason(id))
                offers.ProcessOffersOnProfile(id);
    }
}

[IgnoreAutoPatch]
internal sealed class FleaSearchPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(RagfairController), nameof(RagfairController.GetOffers));

    [PatchPrefix]
    private static void Prefix(MongoId sessionID, SearchRequestData searchRequest)
    {
        Flea.ItemLevel = SeasonPatches.Flea.LevelOf(sessionID);
        if (Flea.ForSeason && SeasonPatches.Flea.Terms(sessionID) == null) searchRequest.OfferOwnerType = OfferOwnerType.TraderOwnerType;
    }

    [PatchPostfix]
    private static void Postfix(GetOffersResult __result, MongoId sessionID)
    {
        if (Flea.ForSeason) __result.Offers = __result.Offers.Select(o => SeasonPatches.Flea.Priced(o, sessionID)).ToList();
    }

    [PatchFinalizer]
    private static void Finalizer() => Flea.ItemLevel = null;
}

[IgnoreAutoPatch]
internal sealed class FleaFilterPatch : AbstractPatch
{
    private const int Euros = 3;

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(RagfairOfferHelper), "PassesSearchFilterCriteria");

    [PatchPrefix]
    private static bool Prefix(ref bool __result, ref SearchRequestData searchRequest, RagfairOffer offer)
    {
        if (offer.IsTraderOffer()) return true;
        if (SeasonPatches.Flea.OtherMarket(offer, Flea.ForSeason)) return __result = false;
        // they only turn into euros after this
        if (!(searchRequest.Currency > 0) || !Flea.ForSeason) return true;
        if (searchRequest.Currency != Euros) return __result = false;
        searchRequest = searchRequest with { Currency = 0 };
        return true;
    }
}

[IgnoreAutoPatch]
internal sealed class FleaOfferPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(RagfairController), nameof(RagfairController.GetOfferByInternalId));

    [PatchPostfix]
    private static void Postfix(ref RagfairOffer __result, MongoId sessionId)
    {
        if (__result == null) return;
        if (!SeasonPatches.Flea.Shows(__result, sessionId)) __result = null;
        else if (SeasonPatches.Flea.IsSeason(sessionId)) __result = SeasonPatches.Flea.Priced(__result, sessionId);
    }
}

[IgnoreAutoPatch]
internal sealed class FleaBuyPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(TradeController), nameof(TradeController.ConfirmRagfairTrading));

    [PatchPrefix]
    private static void Prefix(MongoId sessionID) => Flea.ItemLevel = SeasonPatches.Flea.LevelOf(sessionID);

    [PatchFinalizer]
    private static void Finalizer() => Flea.ItemLevel = null;
}

[IgnoreAutoPatch]
internal sealed class FleaBuyPlayerPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(TradeController), "BuyPmcItemFromRagfair");

    [PatchPrefix]
    private static bool Prefix(MongoId sessionId, RagfairOffer fleaOffer)
    {
        if (SeasonPatches.Flea.Shows(fleaOffer, sessionId)) return true;
        SeasonPatches.Flea.Refuse(sessionId, "The flea market is closed for this character");
        return false;
    }
}

[IgnoreAutoPatch]
internal sealed class FleaSellPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(RagfairController), nameof(RagfairController.AddPlayerOffer));

    [PatchPrefix]
    private static bool Prefix(ref ItemEventRouterResponse __result, PmcData pmcData, AddOfferRequestData offerRequest, MongoId sessionID)
    {
        if (!SeasonPatches.Flea.IsSeason(sessionID)) return true;
        if (SeasonPatches.Flea.Refusal(offerRequest, pmcData, sessionID) is { } why)
        {
            __result = SeasonPatches.Flea.Refuse(sessionID, why);
            return false;
        }
        Flea.ItemLevel = SeasonPatches.Flea.LevelOf(sessionID);
        Flea.Commission = SeasonPatches.Flea.Terms(sessionID).Commission;
        return true;
    }

    [PatchFinalizer]
    private static void Finalizer()
    {
        Flea.ItemLevel = null;
        Flea.Commission = null;
    }
}

[IgnoreAutoPatch]
internal sealed class FleaLevelPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(RagfairLevelService), nameof(RagfairLevelService.IsLocked));

    [PatchPrefix]
    private static void Prefix(ref int playerLevel) => playerLevel = Flea.ItemLevel ?? playerLevel;
}

[IgnoreAutoPatch]
internal sealed class FleaCommissionPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(RagfairTaxService), nameof(RagfairTaxService.CalculateTax));

    [PatchTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
    {
        var rates = new[] { nameof(RagfairGlobals.CommunityItemTax), nameof(RagfairGlobals.CommunityRequirementTax) }.Select(n => AccessTools.PropertyGetter(typeof(RagfairGlobals), n)).ToArray();
        int found = 0;
        foreach (var step in code)
        {
            yield return step;
            if (!rates.Any(r => step.Calls(r))) continue;
            found++;
            yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(FleaCommissionPatch), nameof(Rate)));
        }
        if (found != 2) throw new InvalidOperationException($"the flea market fee has {found} rates, expected 2");
    }

    private static double Rate(double normal) => Flea.Commission ?? normal;
}

// listing and renewing both make their bill here
[IgnoreAutoPatch]
internal sealed class FleaBillPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(RagfairController), "CreateBuyTradeRequestObject");

    [PatchPrefix]
    private static void Prefix(ref CurrencyType currency, ref double value, MongoId pmcId)
    {
        if (currency != CurrencyType.RUB || !SeasonPatches.Flea.IsSeason(pmcId)) return;
        currency = CurrencyType.EUR;
        value = SeasonPatches.Flea.Fee(value);
    }
}

[IgnoreAutoPatch]
internal sealed class FleaLetterPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(MailSendService), nameof(MailSendService.SendMessageToPlayer));

    [PatchPrefix]
    private static void Prefix(SendMessageDetails messageDetails) => SeasonPatches.Flea.Address(messageDetails);
}

[IgnoreAutoPatch]
internal sealed class FleaSalesPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(RagfairController), nameof(RagfairController.Update));

    [PatchPostfix]
    private static void Postfix() => SeasonPatches.Flea.SellForLowLevels();
}
