using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using Microsoft.AspNetCore.Http;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Callbacks;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Helpers.Quest;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Game;
using SPTarkov.Server.Core.Models.Eft.Location;
using SPTarkov.Server.Core.Models.Eft.Match;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Eft.Launcher;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.InRaid;

namespace UntarControl.Server;

internal static class SeasonPatches
{
    internal static Season Season;
    internal static Characters Characters;
    internal static Perks Perks;
    internal static TraderPerks Traders;
    internal static HideoutPerks Hideout;
    internal static Restarts Restarts;
    internal static FikaRules Fika;
    internal static Flea Flea;
}

[IgnoreAutoPatch]
internal sealed class MapListPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LocationController), nameof(LocationController.GenerateAll));

    [PatchPostfix]
    private static void Postfix(LocationsGenerateAllResponse __result, MongoId sessionId) => SeasonPatches.Season.ChangeMapList(__result, sessionId);
}

[IgnoreAutoPatch]
internal sealed class RaidMapPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LocationLifecycleService), nameof(LocationLifecycleService.GenerateLocationAndLoot));

    [PatchPostfix]
    private static void Postfix(LocationBase __result, MongoId sessionId, bool generateLoot) => SeasonPatches.Season.ChangeRaidMap(__result, sessionId, generateLoot);
}

[IgnoreAutoPatch]
internal sealed class SquadChancePatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LocationLifecycleService), "AdjustBotHostilitySettings");

    [PatchPostfix]
    private static void Postfix(LocationBase location) => SeasonPatches.Season.MixPmcSquads(location);
}

[IgnoreAutoPatch]
internal sealed class CarPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LocationLifecycleService), "HandleCarExtract");

    [PatchPrefix]
    private static bool Prefix(string extractName, PmcData pmcData, MongoId sessionId) => !SeasonPatches.Season.TakeCar(extractName, pmcData, sessionId);
}

[IgnoreAutoPatch]
internal sealed class QuestListPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(QuestHelper), nameof(QuestHelper.GetClientQuests));

    [PatchPostfix]
    private static void Postfix(List<Quest> __result, MongoId sessionId) => SeasonPatches.Season.HideQuests(__result, sessionId);
}

[IgnoreAutoPatch]
internal sealed class RequestPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(HttpServer), nameof(HttpServer.HandleRequestAsync));

    [PatchPrefix]
    private static void Prefix(HttpContext context) => SeasonPatches.Characters.PointRequest(context);
}

[IgnoreAutoPatch]
internal sealed class ModePatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(GameController), nameof(GameController.GetGameMode));

    [PatchPostfix]
    private static void Postfix(GameModeResponse __result, MongoId sessionId, GameModeRequestData requestData)
    {
        SeasonPatches.Characters.SwitchTo(requestData?.SessionMode, sessionId);
        // in any other mode the game leaves the modifiers out of character creation
        if (requestData?.SessionMode == "pvp-season") __result.GameMode = requestData.SessionMode;
    }
}

[IgnoreAutoPatch]
internal sealed class CardPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ProfileController), nameof(ProfileController.GetCharacterSelectionProfiles));

    [PatchPostfix]
    private static void Postfix(ProfileController __instance, Dictionary<string, CharacterSelectionProfileData> __result, MongoId sessionId)
    {
        // nobody is playing while the cards are up
        if (!SeasonPatches.Characters.IsSeason(sessionId)) SeasonPatches.Perks.MeetDeadline(sessionId);
        SeasonPatches.Characters.FillCard(__result, sessionId, __instance);
    }
}

[IgnoreAutoPatch]
internal sealed class LauncherListPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ProfileController), nameof(ProfileController.GetMiniProfiles));

    [PatchPostfix]
    private static void Postfix(List<MiniProfile> __result) => SeasonPatches.Characters.HideSeasonSaves(__result);
}

[IgnoreAutoPatch]
internal sealed class NamePatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ProfileHelper), nameof(ProfileHelper.IsNicknameTaken));

    [PatchPostfix]
    private static void Postfix(ref bool __result, ValidateNicknameRequestData nicknameRequest, MongoId sessionId) =>
        __result = __result && !SeasonPatches.Characters.NameIsMine(nicknameRequest.Nickname, sessionId);
}

// the name filled in for you is the save's, and a season save has a made up one
[IgnoreAutoPatch]
internal sealed class ReservedNamePatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ProfileCallbacks), nameof(ProfileCallbacks.GetReservedNickname));

    [PatchPrefix]
    private static void Prefix(ref MongoId sessionId) => sessionId = SeasonPatches.Characters.Main(sessionId);
}

[IgnoreAutoPatch]
internal sealed class CreationPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ProfileController), nameof(ProfileController.CreateProfile));

    [PatchPostfix]
    private static void Postfix(ref ValueTask<string> __result, ProfileCreateRequestData request, MongoId sessionId) =>
        __result = new ValueTask<string>(SeasonPatches.Perks.Finish(__result, request, sessionId));
}

[IgnoreAutoPatch]
internal sealed class LoginPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ProfileController), nameof(ProfileController.GetCompleteProfile));

    [PatchPrefix]
    private static void Prefix(MongoId sessionId)
    {
        SeasonPatches.Characters.UnlockPeacekeeper(sessionId);
        SeasonPatches.Perks.SendMail(sessionId);
        SeasonPatches.Perks.AddJuices(sessionId);
        SeasonPatches.Perks.KnockDownWall(sessionId);
        SeasonPatches.Restarts.StartOver(sessionId);
    }
}

// a transit goes on to the next map without asking for the profile again
[IgnoreAutoPatch]
internal sealed class RaidEndPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LocationLifecycleService), "HandlePostRaidPmc");

    [PatchPostfix]
    private static void Postfix(MongoId sessionId) => SeasonPatches.Restarts.StartOver(sessionId);
}

// the server takes the found in raid status off everything after a death, in two places. what was in an Epsilon X gets it back
[IgnoreAutoPatch]
internal sealed class EpsilonPatch : AbstractPatch
{
    private static readonly MongoId EpsilonX = new("6ae8889b37e592dba70fb8c3");

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LocationLifecycleService), "HandlePostRaidPmc");

    [PatchPrefix]
    private static void Prefix(EndLocalRaidRequestData request, out HashSet<MongoId> __state)
    {
        __state = [];
        var items = request?.Results?.Profile?.Inventory?.Items;
        var box = items?.Find(item => item.SlotId == "SecuredContainer" && item.Template == EpsilonX);
        if (box == null) return;
        foreach (var item in items.GetItemWithChildren(box.Id))
            if (item.Upd?.SpawnedInSession == true) __state.Add(item.Id);
    }

    [PatchPostfix]
    private static void Postfix(SptProfile fullServerProfile, HashSet<MongoId> __state)
    {
        if (__state.Count == 0) return;
        foreach (var item in fullServerProfile.CharacterData.PmcData.Inventory.Items)
            if (item.Upd != null && __state.Contains(item.Id)) item.Upd.SpawnedInSession = true;
    }
}

// it calls itself for skills that learn from another one: those points carry the bonus already, but a blocked skill gets none.
// quest rewards come without the progress rate and stay what the quest promised
[IgnoreAutoPatch]
internal sealed class SkillGainPatch : AbstractPatch
{
    [ThreadStatic] private static int _depth;

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ProfileHelper), nameof(ProfileHelper.AddSkillPointsToPlayer), [typeof(PmcData), typeof(SkillTypes), typeof(double), typeof(bool), typeof(bool)]);

    [PatchPrefix]
    private static void Prefix(PmcData pmcProfile, SkillTypes skill, ref double pointsToAddToSkill, bool useSkillProgressRateMultiplier)
    {
        bool first = _depth++ == 0;
        if (first && !useSkillProgressRateMultiplier) return;
        double gain = SeasonPatches.Perks.SkillGain(pmcProfile, skill);
        if (first || gain == 0) pointsToAddToSkill *= gain;
    }

    [PatchFinalizer]
    private static void Finalizer() => _depth--;
}
