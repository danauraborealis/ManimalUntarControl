using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Profile;

namespace UntarControl.Server;

// a fika headless sets up raids with a profile of its own, what counts is the character of the player who sent it there.
// fika is optional, so its services are only looked up by name
[Injectable(InjectionType.Singleton)]
public sealed class Headless(IServiceProvider services, Characters characters)
{
    private readonly Lazy<object> _clients = new(() => Service(services, "FikaServer.Services.Headless.HeadlessService"));
    private readonly Lazy<object> _profiles = new(() => Service(services, "FikaServer.Services.Headless.HeadlessProfileService"));

    internal bool IsSeason(MongoId session) => characters.IsSeason(Raider(session));

    // it loads the map list and the bot difficulties before anyone has asked it for a raid
    internal bool MayBeSeason(MongoId session) => IsSeason(session) || (IsHeadless(session) && Requester(session) == null && characters.AnySeason());

    private MongoId Raider(MongoId session) => Requester(session) is { } player ? characters.Playing(characters.Main(player)) : session;

    private MongoId? Requester(MongoId session)
    {
        var clients = _clients.Value == null ? null : Traverse.Create(_clients.Value).Property("HeadlessClients").GetValue() as IDictionary;
        if (clients?[session] is not { } client) return null;
        string player = Traverse.Create(client).Property("RequesterSessionID").GetValue<string>();
        return string.IsNullOrEmpty(player) ? null : new MongoId(player);
    }

    private bool IsHeadless(MongoId session) =>
        _profiles.Value != null && Traverse.Create(_profiles.Value).Property("HeadlessProfiles").GetValue() is IEnumerable<SptProfile> profiles
        && profiles.Any(p => p.ProfileInfo?.ProfileId == session);

    internal static Type Find(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).FirstOrDefault(t => t != null);

    internal static object Service(IServiceProvider services, string name) => Find(name) is { } type ? services.GetService(type) : null;
}
