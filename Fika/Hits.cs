using System;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Networking.Packets.Player.Common.SubPackets;
using UntarControl.Client;

namespace UntarControl.Fika;

internal static class Hits
{
    // for a hit from another pc fika takes the health first and notes the attacker afterwards,
    // so whoever dies from the first one has no killer
    internal static void Before(FikaPlayer __instance, DamagePacket packet, out bool __state)
    {
        __state = false;
        try
        {
            if (UnTicker.Raid is not { } raid || !FikaBackendUtils.IsServer || !__instance.IsAI || __instance is ObservedPlayer || !__instance.HealthController.IsAlive) return;
            __state = true;
            raid.BeforeHit(__instance);
            Note(__instance, packet);
        }
        catch (Exception e) { Plugin.Logger.LogError($"Noting the attacker failed: {e}"); }
    }

    internal static void After(FikaPlayer __instance, DamagePacket packet, bool __state)
    {
        try
        {
            if (__state && !__instance.HealthController.IsAlive && __instance.LastAggressor == null) Note(__instance, packet);
        }
        catch (Exception e) { Plugin.Logger.LogError($"Noting the killer failed: {e}"); }
    }

    private static void Note(FikaPlayer victim, DamagePacket packet)
    {
        if ((object)packet.ProfileId == null) return;
        if (Singleton<GameWorld>.Instance.GetAlivePlayerBridgeByProfileID(packet.ProfileId)?.iPlayer is { } attacker) victim.LastAggressor = attacker;
    }

    // hits on someone who belongs to another pc are sent there, and the game here never hears about them
    internal static void AfterShot(DamageInfo damageInfo, PlayerHitInfo __result)
    {
        try
        {
            if (__result == null || PerkTicker.Raid is not { } perks || damageInfo.Player?.iPlayer?.ProfileId != perks.Me.ProfileId) return;
            perks.Happened(damageInfo.DeflectedBy.HasValue ? "ricochet_dealt" : "damage_dealt");
        }
        catch (Exception e) { Plugin.Logger.LogError($"Modifiers on hit failed: {e}"); }
    }
}
