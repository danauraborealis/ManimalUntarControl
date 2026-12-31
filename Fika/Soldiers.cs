using EFT;
using Fika.Core.Main.Utils;
using UnityEngine;
using UntarControl.Client;

namespace UntarControl.Fika;

// nobody hears or sees a soldier on a headless, so he speaks and waves on the players' pcs instead
internal static class Soldiers
{
    internal static bool BeforeSay(Player soldier, UnLine line, ref int __result)
    {
        if (!FikaBackendUtils.IsHeadless) return true;
        __result = -1;
        if (!soldier || !soldier.HealthController.IsAlive) return false;
        // any number will do, see Pick
        __result = Random.Range(0, 1000);
        Link.Send(Message.Voice, UntarPacket.Everyone, Link.IdOf(soldier), (int)line, __result);
        return false;
    }

    internal static bool BeforeShow(BotOwner soldier, EInteraction gesture)
    {
        if (!FikaBackendUtils.IsHeadless) return true;
        Link.Send(Message.Gesture, UntarPacket.Everyone, Link.IdOf(soldier.GetPlayer), (int)gesture);
        return false;
    }

    internal static void Say(Player soldier, UnLine line, int number)
    {
        if (soldier && soldier.HealthController.IsAlive && Pick(soldier, line, number) is >= 0 and var recording)
            soldier.Speaker.PlayDirect((EPhraseTrigger)(int)line, recording);
    }

    // a headless may not have the voices loaded, so it doesn't know how many recordings there are
    internal static int Pick(Player soldier, UnLine line, int number) =>
        soldier.Speaker?.PhrasesBanks is { } banks && banks.TryGetValue((EPhraseTrigger)(int)line, out var bank) && bank.Clips.Length > 0 ? number % bank.Clips.Length : -1;
}
