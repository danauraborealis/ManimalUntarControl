using System;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using Fika.Core.Main.Utils;
using UnityEngine;
using UntarControl.Client;

namespace UntarControl.Fika;

// a player whose bots are on another pc. his own end shows and plays what the rules over there decide
internal static class Guest
{
    private static LocalEnd _here;
    private static GlobalEventDispatcher.SoundDelegate _onSound;
    private static string _standsAt = "";
    private static bool _linked, _shut, _shot, _allowed;

    private static Player Me => Singleton<GameWorld>.Instance?.MainPlayer;

    internal static void Tick()
    {
        var here = FikaBackendUtils.IsServer ? null : UnTicker.Here;
        if (_here != here)
        {
            _here = here;
            (_standsAt, _linked, _shut, _shot) = ("", false, false, false);
            _onSound ??= new Action<IPlayer, Vector3, float, AISoundType>(OnSound);
            var sounds = Singleton<GlobalEventDispatcher>.Instance;
            sounds?.remove_OnSoundPlayed(_onSound);
            if (here != null) sounds?.add_OnSoundPlayed(_onSound);
        }
        if (_here == null || !_linked || Me is not { } me || !me) return;

        // the radio borrows its lines from a soldier
        foreach (var player in Singleton<GameWorld>.Instance.AllAlivePlayersList)
            if (player && !player.IsYourPlayer && player.Profile?.Info?.Settings is { } settings && UnRoles.Contains(settings.Role)) _here.LearnVoice(player.Speaker);

        if (_shot) Link.Send(Message.Shot, Link.IdOf(me));
        _shot = false;
        string at = Link.NameOf(_here.WaitsAt);
        if (at == _standsAt) return;
        _standsAt = at;
        Link.Send(Message.StandsAt, Link.IdOf(me), text: at);
    }

    private static void OnSound(IPlayer person, Vector3 position, float power, AISoundType type)
    {
        if (type != AISoundType.step && person != null && Me is { } me && me && person.Pointer == me.Pointer) _shot = true;
    }

    // only the other pc knows whether a guard is around. the exit stays shut until it answers
    private static bool MustWait(ExfiltrationPoint exit)
    {
        if (_allowed) return false;
        _standsAt = Link.NameOf(exit);
        Link.Send(Message.MayLeave, Link.IdOf(Me), text: _standsAt);
        return true;
    }

    internal static void Hear(UntarPacket packet)
    {
        if (packet.Player != UntarPacket.Everyone && packet.Player != Link.IdOf(Me)) return;
        var message = (Message)packet.Message;
        switch (message)
        {
            case Message.Voice:
                Soldiers.Say(Link.Find(packet.Who), (UnLine)packet.Value, packet.Recording);
                return;
            case Message.Gesture:
                Link.Find(packet.Who)?.SetInteractInHands((EInteraction)packet.Value);
                return;
            case Message.Shelling:
                Alarm.Warn(Me, packet.Text);
                return;
            case Message.Alarm:
                Alarm.SetStage(Me, packet.Text);
                return;
        }

        if (_here == null || _here != UnTicker.Here) return;
        switch (message)
        {
            case Message.Exits:
                if (!_linked)
                {
                    _linked = true;
                    _here.MustWait = MustWait;
                    _here.Looted = (box, luck) => Link.Send(Message.Loot, Link.IdOf(Me), number: luck, text: box);
                    Plugin.Logger.LogInfo("The host runs the UN rules for this player.");
                }
                if (_shut == (packet.Value == 1)) return;
                _shut = !_shut;
                _here.ShutExits(_shut);
                break;
            case Message.Text:
                _here.Show(packet.Text, packet.Value == 1);
                break;
            case Message.Relay:
                if (Link.Find(packet.Who) is { } soldier) _here.Relay(soldier, (UnLine)packet.Value, Soldiers.Pick(soldier, (UnLine)packet.Value, packet.Recording));
                break;
            case Message.Verdict:
                _here.Report((UnLine)packet.Value);
                break;
            case Message.Hostile:
                _here.ReportHostile();
                break;
            case Message.Proceed:
                // he may have walked off in the meantime
                if (_here.WaitsAt is not { } exit || Link.NameOf(exit) != packet.Text) return;
                _allowed = true;
                try { _here.Proceed(exit); }
                finally { _allowed = false; }
                break;
        }
    }
}
