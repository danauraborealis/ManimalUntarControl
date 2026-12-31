using System.Collections.Generic;
using System.IO;
using Path = System.IO.Path;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Utils;

namespace UntarControl.Server;

public sealed record Settings
{
    [JsonPropertyName("hostilePmcSquadsPercent")] public double HostilePmcSquads { get; init; } = 50;
    [JsonPropertyName("scaleUnSpawnChance")] public double SpawnScale { get; init; } = 1;
    [JsonPropertyName("deadlineWipes")] public bool DeadlineWipes { get; init; } = true;
    // of each kind, for every step of the season's flea market
    [JsonPropertyName("fleaFuelTanks")] public int[] FuelTanks { get; init; } = [];
}

public sealed record BotSettings
{
    [JsonPropertyName("presetBatch")] public Dictionary<string, int> PresetBatch { get; init; }
    [JsonPropertyName("uniqueNames")] public List<string> UniqueNames { get; init; }
    [JsonPropertyName("durability")] public Dictionary<string, DefaultDurability> Durability { get; init; }
    [JsonPropertyName("itemSpawnLimits")] public Dictionary<string, Dictionary<MongoId, double>> SpawnLimits { get; init; }
    [JsonPropertyName("equipment")] public Dictionary<string, EquipmentFilters> Equipment { get; init; }
}

public sealed record MapChanges
{
    [JsonPropertyName("waves")] public List<BossLocationSpawn> Waves { get; init; }
    [JsonPropertyName("soldiers")] public List<AdditionalHostilitySettings> Soldiers { get; init; }
    [JsonPropertyName("others")] public List<AdditionalHostilitySettings> Others { get; init; }
    [JsonPropertyName("exits")] public List<Exit> Exits { get; init; }
}

public sealed record Offer
{
    [JsonPropertyName("quest")] public MongoId Quest { get; init; }
    [JsonPropertyName("phase")] public string Phase { get; init; }
    [JsonPropertyName("trader")] public MongoId Trader { get; init; }
    [JsonPropertyName("level")] public int Level { get; init; }
    [JsonPropertyName("price")] public double Price { get; init; }
    [JsonPropertyName("currency")] public MongoId Currency { get; init; }
    [JsonPropertyName("items")] public List<Item> Items { get; init; }
}

[Injectable(InjectionType.Singleton)]
public sealed class ModData(JsonUtil json)
{
    internal static readonly string[] Roles = ["untarPatrolman", "untarSecurity", "untarQRF", "untarSniper"];

    private readonly string _folder = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
    private Settings _settings;
    private Dictionary<string, MapChanges> _maps;
    private Dictionary<MongoId, Quest> _quests;

    internal Settings Settings => _settings ??= json.Deserialize<Settings>(File.ReadAllText(Path.Combine(_folder, "config.json")));
    internal Dictionary<string, MapChanges> Maps => _maps ??= Load<Dictionary<string, MapChanges>>("maps.json");
    internal Dictionary<MongoId, Quest> Quests => _quests ??= Load<Dictionary<MongoId, Quest>>("quests.json");

    internal T Load<T>(string name) => json.Deserialize<T>(Read(name));
    internal JsonNode LoadNode(string name) => JsonNode.Parse(Read(name));
    internal IEnumerable<string> Files(string folder, string kind = "*.json") => Directory.EnumerateFiles(Path.Combine(_folder, "data", folder), kind);
    private string Read(string name) => File.ReadAllText(Path.Combine(_folder, "data", name));
}
