using System.Text.Json.Nodes;
using System.Threading.Tasks;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Utils;

namespace UntarControl.Server;

// after the backport's router, which reads the answer into types that don't know the new names
[Injectable(InjectionType.Singleton, typePriority: OnLoadOrder.Routers + 2)]
public sealed class DifficultyRouter(JsonUtil json, ModData data, Headless headless) : DynamicRouter(json,
[
    new RouteAction<EmptyRequestData>("/singleplayer/settings/bot/difficulties", (_, _, session, output, _) => ValueTask.FromResult(Change(output, headless.MayBeSeason(session), data)))
])
{
    private static string Change(string output, bool season, ModData data)
    {
        if (string.IsNullOrEmpty(output) || JsonNode.Parse(output) is not JsonObject all) return output;
        foreach (var (role, levels) in data.LoadNode("difficulties.json").AsObject())
            all[role.ToLowerInvariant()] = levels.DeepClone();

        // "always enemies" here would win over the per squad odds
        if (season)
            foreach (string pmc in new[] { "pmcusec", "pmcbear" })
                foreach (var (_, level) in all[pmc]?.AsObject() ?? [])
                    if (level?["Mind"] is JsonObject mind)
                    {
                        mind["DEFAULT_USEC_BEHAVIOUR"] = "Neutral";
                        mind["DEFAULT_BEAR_BEHAVIOUR"] = "Neutral";
                    }
        return all.ToJsonString();
    }
}
