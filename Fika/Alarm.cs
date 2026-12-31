using System;
using System.Globalization;
using EFT;
using EFT.GlobalEvents;
using EFT.GlobalEvents.ArtilleryShellingEcents;
using Fika.Core.Main.Utils;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace UntarControl.Fika;

// fika sends the shells to everyone, but the warning and the siren before them only go off on the host,
// and on a headless the game's own handler trips over the missing player
internal static class Alarm
{
    internal static bool BeforeWarning(ShellingNotifyEvent __0)
    {
        if (!FikaBackendUtils.IsServer) return true;
        Plugin.Try("The mortar warning", () =>
        {
            if (__0.PlayersIDs is not { } ids) return;
            foreach (int id in ids)
                if (Find(id) is { } player) Link.Send(Message.Shelling, Link.IdOf(player), text: __0.ZoneId);
        });
        return !FikaBackendUtils.IsHeadless;
    }

    internal static bool BeforeStage(ChangePlayerShellingAlertStateEvent __0)
    {
        if (!FikaBackendUtils.IsServer) return true;
        Plugin.Try("The mortar alarm", () =>
        {
            var at = __0.NearestPoint;
            if (Find(__0.PlayerRaidId) is { } player) Link.Send(Message.Alarm, Link.IdOf(player), text: FormattableString.Invariant($"{at.x}|{at.y}|{at.z}|{__0.ZoneId}"));
        });
        return !FikaBackendUtils.IsHeadless;
    }

    private static Player Find(int id) => FikaGlobals.NetworkManager?.CoopHandler?.HumanPlayers?.Find(p => p && !p.IsYourPlayer && p.Id == id);

    internal static void Warn(Player me, string zone)
    {
        if (me) GlobalEventsController.CreateEvent<ShellingNotifyEvent>().Invoke(new Il2CppStructArray<int>([me.Id]), zone);
    }

    internal static void SetStage(Player me, string text)
    {
        var parts = text.Split('|', 4);
        if (!me || parts.Length < 4) return;
        float Number(int i) => float.Parse(parts[i], CultureInfo.InvariantCulture);
        GlobalEventsController.CreateEvent<ChangePlayerShellingAlertStateEvent>().Invoke(me.Id, parts[3], new Vector3(Number(0), Number(1), Number(2)));
    }
}
