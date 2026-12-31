using System;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using Fika.Core.Main.Utils;
using UntarControl.Client;

namespace UntarControl.Fika;

// Lockpicker opens the lock on the player's own pc, but the host decides about the door behind it
internal static class Locks
{
    private static string _offered = "";

    internal static void AfterOffer(WorldInteractiveObject thing)
    {
        if (thing) _offered = thing.Id;
    }

    internal static void BeforeStart(ref Action open)
    {
        if (!FikaBackendUtils.IsClient) return;
        string id = _offered;
        var original = open;
        open = () =>
        {
            original();
            Link.Send(Message.Padlock, Link.IdOf(Singleton<GameWorld>.Instance.MainPlayer), text: id);
        };
    }

    internal static void OpenFor(Player player, string id)
    {
        var world = Singleton<GameWorld>.Instance;
        var thing = world?.FindDoor(id);
        if (!thing || !player) return;
        if (thing.TryCast<Switch>() is { } spot)
        {
            if (Padlocks.Flame(spot) is { } flame && flame) Padlocks.Burn(player, spot, flame);
        }
        else if (Padlocks.Find(world).TryGetValue(id, out var padlock) && padlock && !padlock._isDone) padlock.EmitTrigger();
    }
}
