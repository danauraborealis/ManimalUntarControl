using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using HarmonyLib;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Models.Eft.Seasons;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Helpers.Traders;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.ItemEvent;
using SPTarkov.Server.Core.Models.Eft.Trade;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.Commerce;

namespace UntarControl.Server;

// modifiers that change what the traders do for a season character
[Injectable(InjectionType.Singleton)]
public sealed class TraderPerks(SeasonTable season, SaveServer saves, Characters characters, TradersTable traders, InsuranceConfig insurance, HandbookHelper handbook)
{
    internal static readonly MongoId Peacekeeper = "5935c25fb3acc3127c3d8cd9";
    private static readonly HashSet<MongoId> Money = [SPTarkov.Server.Core.Models.Enums.Money.ROUBLES, SPTarkov.Server.Core.Models.Enums.Money.DOLLARS, SPTarkov.Server.Core.Models.Enums.Money.EUROS, SPTarkov.Server.Core.Models.Enums.Money.GP];

    // live's terms for him. nobody else gets offered his insurance, so they can stand in the shared table
    internal void SetUp()
    {
        var him = traders.GetTrader(Peacekeeper);
        him.Base.Insurance = him.Base.Insurance with { Availability = false, MinPayment = 0, MinReturnHour = 10, MaxReturnHour = 20, MaxStorageTime = 150, ExcludedCategory = ["62e9103049c018f425059f38"] };
        double[] prices = [5, 8, 10, 15];
        for (int i = 0; i < him.Base.LoyaltyLevels.Count && i < prices.Length; i++) him.Base.LoyaltyLevels[i].InsurancePriceCoefficient = prices[i];

        // live wrote him new letters for this, there's none for a lost case
        var letters = him.Dialogue ?? [];
        letters.TryAdd("insuranceStart", Lines("6b279d947af67a5e0d9434d2", 3));
        letters.TryAdd("insuranceFound", Lines("6b279d947af67a5e0d9434d3", 3));
        letters.TryAdd("insuranceExpired", Lines("6b279d947af67a5e0d9434d5", 3));
        letters.TryAdd("insuranceComplete", Lines("6b279d947af67a5e0d9434d4", 3));
        letters.TryAdd("insuranceFailed", Lines("595f997086f77476ca48057e", 1));
        letters.TryAdd("insuranceFailedLabs", Lines("5c1a3e2a86f77476ad6d23b0", 1));
        letters.TryAdd("insuranceFailedLabyrinth", Lines("5c1a3e2a86f77476ad6d23b0", 1));
        traders[Peacekeeper] = him with { Dialogue = letters };
        // live doesn't tell the odds, these are Prapor's
        insurance.ReturnChancePercent.TryAdd(Peacekeeper, 85);
    }

    private static List<string> Lines(string id, int count) => Enumerable.Range(0, count).Select(i => id + " " + i).ToList();

    internal List<SeasonalPerkEffect> Effects(MongoId id, string kind)
    {
        if (!characters.IsSeason(id) || saves.GetProfile(id).CharacterData?.PmcData?.SeasonalPerks is not { Count: > 0 } own) return [];
        return season.Perks.Personal.Where(p => own.Contains(p.Id)).SelectMany(p => p.Effects).Where(e => e.EffectId == kind).ToList();
    }

    internal List<TraderBase> Services(List<TraderBase> all, MongoId id)
    {
        if (!characters.IsSeason(id)) return all;
        var insurers = new HashSet<MongoId>();
        var idle = new HashSet<MongoId>();
        foreach (var effect in Effects(id, "trader_services"))
            foreach (var service in ((JsonElement)effect.ExtensionData["services"]).EnumerateArray())
            {
                bool on = service.GetProperty("enabled").GetBoolean();
                string name = service.GetProperty("service").GetString();
                if (name == "insurance" && on) insurers.UnionWith(effect.TraderIds);
                if (name == "repair" && !on) idle.UnionWith(effect.TraderIds);
            }
        // the season itself has no insurance
        return all.Select(t => t with
        {
            Insurance = t.Insurance == null ? null : t.Insurance with { Availability = insurers.Contains(t.Id) },
            Repair = t.Repair == null || !idle.Contains(t.Id) ? t.Repair : t.Repair with { Availability = false }
        }).ToList();
    }

    internal static bool IsMoney(MongoId tpl) => Money.Contains(tpl);

    internal int MoreBarter(MongoId trader, MongoId id) =>
        Effects(id, "trader_barter_count_offset").Where(e => e.TraderIds.Contains(trader)).Sum(e => ((JsonElement)e.ExtensionData["count"]).GetInt32());

    internal void RaiseBarters(TraderAssort assort, MongoId trader, MongoId id)
    {
        int more = MoreBarter(trader, id);
        if (more == 0 || assort?.BarterScheme == null) return;
        foreach (var price in assort.BarterScheme.Values.SelectMany(s => s).SelectMany(s => s))
            if (!Money.Contains(price.Template)) price.Count += more;
    }

    internal double InEuros(double roubles) => System.Math.Ceiling(handbook.FromRoubles(roubles, SPTarkov.Server.Core.Models.Enums.Money.EUROS));
}

[IgnoreAutoPatch]
internal sealed class ServicesPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(TraderHelper), nameof(TraderHelper.GetAllTraders));

    [PatchPostfix]
    private static void Postfix(ref List<TraderBase> __result, MongoId sessionId) => __result = SeasonPatches.Traders.Services(__result, sessionId);
}

// every call hands out a fresh copy
[IgnoreAutoPatch]
internal sealed class BarterPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(TraderAssortHelper), nameof(TraderAssortHelper.GetAssort));

    [PatchPostfix]
    private static void Postfix(TraderAssort __result, MongoId sessionId, MongoId traderId) => SeasonPatches.Traders.RaiseBarters(__result, traderId, sessionId);
}

[IgnoreAutoPatch]
internal sealed class InsurancePricePatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(InsuranceService), nameof(InsuranceService.GetRoublePriceToInsureItemWithTrader));

    [PatchPostfix]
    private static void Postfix(ref double __result, MongoId traderId)
    {
        if (traderId == TraderPerks.Peacekeeper) __result = SeasonPatches.Traders.InEuros(__result);
    }
}

// the price above is in euros already, the bill still says roubles
[IgnoreAutoPatch]
internal sealed class InsurancePayPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(PaymentService), nameof(PaymentService.PayMoney));

    [PatchPrefix]
    private static void Prefix(ProcessBuyTradeRequestData request)
    {
        if (request.Action != "SptInsure" || request.TransactionId != TraderPerks.Peacekeeper) return;
        foreach (var price in request.SchemeItems)
            if (price.Id == Money.ROUBLES) price.Id = Money.EUROS;
    }
}
