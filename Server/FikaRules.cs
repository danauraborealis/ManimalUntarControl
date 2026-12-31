using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using HarmonyLib;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;

namespace UntarControl.Server;

// who may play with whom. fika has no rule for either of these, so they go into its own answers
[Injectable(InjectionType.Singleton)]
public sealed class FikaRules(IServiceProvider services, Season season, Characters characters, ISptLogger<FikaRules> log)
{
    private static readonly string[] Needed = [BuildInfo.Guid, BuildInfo.Guid + ".fika"];
    private readonly Lazy<object> _raids = new(() => Headless.Service(services, "FikaServer.Services.MatchService"));

    internal void Enable()
    {
        if (AppDomain.CurrentDomain.GetAssemblies().All(a => a.GetName().Name != "FikaServer")) return;
        SeasonPatches.Fika = this;
        foreach (var patch in new AbstractPatch[] { new FikaModsPatch(), new FikaJoinPatch() })
            try { patch.Enable(); }
            catch (Exception e) { log.Error($"[{BuildInfo.DisplayName}] {patch.GetType().Name} doesn't fit this Fika version: {e.Message}"); }
    }

    // a pc without the mod or its addon can't read what the others send it, and fika loses packets over that
    internal void CheckMods(Dictionary<string, uint> mods, object answer)
    {
        if (Traverse.Create(answer).Property("MissingRequired").GetValue() is not List<string> missing) return;
        var gone = Needed.Where(mod => !mods.ContainsKey(mod)).ToList();
        if (gone.Count == 0) return;
        missing.AddRange(gone.Except(missing));
        log.Warning($"[{BuildInfo.DisplayName}] turned away a player without {string.Join(" and ", gone)}");
    }

    // season characters play with season characters. null lets them in
    internal string Refuse(MongoId player, string raid)
    {
        var raids = Traverse.Create(_raids.Value).Property("Matches").GetValue() as IDictionary;
        if (raids?[new MongoId(raid)] is not { } match || Traverse.Create(match).Property("LocationData").GetValue() is not LocationBase map) return null;
        bool seasonRaid = season.IsSeasonRaid(map);
        if (seasonRaid == characters.IsSeason(player)) return null;
        return seasonRaid ? "This is a season raid, only season characters can join it." : "Season characters can only join season raids.";
    }
}

[IgnoreAutoPatch]
internal sealed class FikaModsPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(Headless.Find("FikaServer.Services.ClientService"), "GetCheckModsResponse");

    [PatchPostfix]
    private static void Postfix(Dictionary<string, uint> request, object __result) => SeasonPatches.Fika.CheckMods(request, __result);
}

[IgnoreAutoPatch]
internal sealed class FikaJoinPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(Headless.Find("FikaServer.Callbacks.RaidCallbacks"), "HandleRaidJoin");

    // the game only lets go when the host's version is wrong. the addon shows the reason instead of the version
    [PatchPostfix]
    private static void Postfix(object info, MongoId sessionID, ref ValueTask<string> __result)
    {
        if (SeasonPatches.Fika.Refuse(sessionID, Traverse.Create(info).Property("ServerId").GetValue<string>()) is not { } reason) return;
        var answer = JsonNode.Parse(__result.GetAwaiter().GetResult());
        answer["gameVersion"] = "untarcontrol: " + reason;
        __result = new ValueTask<string>(answer.ToJsonString());
    }
}
