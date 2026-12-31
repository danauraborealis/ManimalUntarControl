using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using Fika.Core.Main.Utils;
using UnityEngine;
using UntarControl.Client;

namespace UntarControl.Fika;

// a player on another pc. what he reads and hears goes over there, and his exits are looked after there too
internal sealed class FarEnd(int id) : PlayerEnd
{
    private bool _shut;
    private float _nextState;

    internal string StandsAt = "";

    internal override void Show(string text, bool bad = false) => Link.Send(Message.Text, id, value: bad ? 1 : 0, text: text);
    internal override void Relay(Player soldier, UnLine line, int recording) => Link.Send(Message.Relay, id, Link.IdOf(soldier), (int)line, recording);
    internal override void Report(UnLine line) => Link.Send(Message.Verdict, id, value: (int)line);
    internal override void ReportHostile() => Link.Send(Message.Hostile, id);
    internal override void Proceed(ExfiltrationPoint exit) => Link.Send(Message.Proceed, id, text: Link.NameOf(exit));
    internal override ExfiltrationPoint WaitsAt => _shut ? null : Link.FindExit(Singleton<GameWorld>.Instance, StandsAt);

    internal override void ShutExits(bool shut)
    {
        // open already, so the rules broke down. he may be waiting for a soldier who never checks him now
        if (!shut && !_shut && WaitsAt is { } exit) Proceed(exit);
        _shut = shut;
        _nextState = 0f;
        // right away, nobody ticks this again after a breakdown
        Tick(Time.time);
    }

    // again every few seconds, whoever reconnects has forgotten it
    internal void Tick(float now)
    {
        if (now < _nextState) return;
        _nextState = now + 5f;
        Link.Send(Message.Exits, id, value: _shut ? 1 : 0);
    }
}

// where the bots are: gives everyone who joined his own set of rules
internal static class Host
{
    private sealed record Joined(Player Player, UnPlayer Rules, FarEnd End);

    private static readonly Dictionary<int, Joined> Players = [];
    private static UnRaid _raid;

    internal static void Tick(float now)
    {
        if (_raid != UnTicker.Raid)
        {
            _raid = UnTicker.Raid;
            Players.Clear();
        }
        if (_raid == null || !FikaBackendUtils.IsServer || FikaGlobals.NetworkManager?.CoopHandler is not { HumanPlayers: { } humans } handler) return;

        foreach (var (id, joined) in Players.ToArray())
        {
            // whoever dies is dropped by the raid itself. fika takes the ones who extracted off this list
            if (joined.Player && humans.Exists(h => h && h.Pointer == joined.Player.Pointer)) continue;
            Players.Remove(id);
            if (joined.Player is not null) _raid.Remove(joined.Player);
            Plugin.Logger.LogInfo($"Player {id} is out of the raid.");
        }
        // the player at this pc stays on that list after he extracted, alive and far above the map
        if (Singleton<GameWorld>.Instance?.MainPlayer is { } me && handler.ExtractedPlayers.Contains(Link.IdOf(me))) _raid.Remove(me);
        foreach (var human in humans)
        {
            if (!human || human.IsYourPlayer || human.IsAI || human.Side == EPlayerSide.Savage || !human.HealthController.IsAlive || Players.ContainsKey(human.NetId)) continue;
            var end = new FarEnd(human.NetId);
            Players[human.NetId] = new Joined(human, _raid.Add(human, end), end);
        }
        foreach (var joined in Players.Values) joined.End.Tick(now);
    }

    internal static void Hear(UntarPacket packet)
    {
        if ((Message)packet.Message == Message.Padlock)
        {
            Locks.OpenFor(Link.Find(packet.Player), packet.Text);
            return;
        }
        if (UnTicker.Raid == null && (Message)packet.Message == Message.MayLeave)
        {
            // the rules broke down, nobody is left to check him
            Link.Send(Message.Proceed, packet.Player, text: packet.Text);
            return;
        }
        if (_raid == null || _raid != UnTicker.Raid || !Players.TryGetValue(packet.Player, out var from) || !from.Rules.IsHere) return;
        switch ((Message)packet.Message)
        {
            case Message.StandsAt:
                from.End.StandsAt = packet.Text;
                break;
            case Message.MayLeave:
                from.End.StandsAt = packet.Text;
                if (Link.FindExit(Singleton<GameWorld>.Instance, packet.Text) is { } exit && !from.Rules.MustWait(exit)) from.End.Proceed(exit);
                break;
            case Message.Loot:
                from.Rules.OnLoot(packet.Text, packet.Number);
                break;
            case Message.Shot:
                from.Rules.OnShot();
                break;
        }
    }
}
