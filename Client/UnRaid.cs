using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using SPTushonka.Reflection.Utils;
using UnityEngine;

namespace UntarControl.Client;

internal sealed class Tracked
{
    internal Player Player;
    internal BotOwner Owner;
    internal WildSpawnType Role;
    internal IntPtr Squad;
    internal BotsGroup Group;
    internal bool Ours;
}

// what a raid has once, however many people play it: the soldiers and their orders, the reaction teams, the mortars.
// what UNTAR thinks of someone is up to his own UnPlayer
internal sealed class UnRaid : IDisposable
{
    internal const float TickTime = 0.25f;

    internal readonly Dictionary<IntPtr, Tracked> Bots = [];
    internal readonly MapZones Zones;
    internal readonly Duties Duties;

    private readonly GameWorld _world;
    private readonly List<UnPlayer> _players = [];
    private readonly HashSet<IntPtr> _alive = [];
    private readonly SortedSet<string> _calls;
    private readonly List<(float At, Zone Zone, Vector3 Target, Player Player)> _shells = [];
    private readonly HashSet<(IntPtr Squad, int Pmc)> _outlaws = [];
    private readonly List<Player> _wanted = [];
    private readonly GlobalEventDispatcher.SoundDelegate _onSound;
    private readonly Parts _parts = new();
    private float _nextTick, _nextTeam;
    private bool _over;

    internal static int? CountSquads(out SortedSet<string> calls)
    {
        calls = new SortedSet<string>(StringComparer.Ordinal);
        var waves = ClientAppUtils.GetMainApp()?._localRaidSettings?.selectedLocation?.BossLocationSpawn;
        if (waves == null) return null;
        int squads = 0;
        foreach (var wave in waves)
        {
            if (!UnRoles.IsUn(wave?.BossName)) continue;
            if (string.IsNullOrEmpty(wave.TriggerId)) squads++;
            else calls.Add(wave.TriggerId);
        }
#if !TESTING
        if (squads + calls.Count == 0) return null;
#endif
        return squads;
    }

    internal UnRaid(GameWorld world, int squads, SortedSet<string> calls)
    {
        _world = world;
        _calls = calls;
        Zones = MapZones.Load(world.LocationId);
        Duties = new Duties(Zones, MapRoutes.Load(world.LocationId), Announce);
        _onSound = new Action<IPlayer, Vector3, float, AISoundType>(OnSound);
        Singleton<GlobalEventDispatcher>.Instance.add_OnSoundPlayed(_onSound);
        Plugin.Logger.LogInfo($"UN rules on: {squads} squads, {calls.Count} reaction teams, {Zones.Sealed.Count} sealed areas, {Zones.Checkpoints.Count} checkpoints, {Zones.Mortar.Count} mortar areas.");
        _parts.Run("UN duties", Duties.Start);
    }

    internal UnPlayer Add(Player player, PlayerEnd end)
    {
        var rules = new UnPlayer(this, player, end);
        _players.Add(rules);
        _over = false;
        Plugin.Logger.LogInfo($"UNTAR keeps an eye on player #{player.Id}, radio {(Radio.IsEquipped(player) ? "equipped" : "missing")}.");
        return rules;
    }

    // for whoever left the raid while it goes on for the others
    internal void Remove(Player player)
    {
        if (RulesOf(player) is { } rules) Drop(rules, Time.time);
    }

    private void Drop(UnPlayer player, float now)
    {
        _players.Remove(player);
        _wanted.Remove(player.Me);
        Duties.LetGo(player.Me);
        _over = _players.Count == 0;
        if (!_over) _parts.Run("a player's exit", () => player.Leave(now));
    }

    internal UnPlayer RulesOf(Player player) => player is null ? null : _players.Find(p => p.Me.Pointer == player.Pointer);

    public void Dispose()
    {
        Duties.OnDuty.Clear();
        Singleton<GlobalEventDispatcher>.Instance?.remove_OnSoundPlayed(_onSound);
    }

    // for when the rules break down mid raid: nobody should be left with shut exits
    internal void Forgive()
    {
        foreach (var player in _players) Plugin.Try("undoing UN hostility", player.Forgive);
    }

    private void OnSound(IPlayer person, Vector3 position, float power, AISoundType type)
    {
        if (type == AISoundType.step || person == null) return;
        foreach (var player in _players)
            if (player.IsMe(person)) player.OnShot();
    }

    // the hit itself makes the squad notice whoever did it, so look at who they were after just before it lands
    internal void BeforeHit(Player victim)
    {
        if (!Bots.TryGetValue(victim.Pointer, out var bot) || bot.Group == null || UnRoles.Contains(bot.Role)) return;
        for (int i = 0; i < bot.Group.MembersCount; i++)
            if (bot.Group.Member(i)?.Memory?.GoalEnemy?.Person is { } enemy)
                foreach (var player in _players) player.OnSeenBy(bot.Group, enemy);
    }

    internal void OnHit(Player victim)
    {
        if (!Bots.TryGetValue(victim.Pointer, out var bot)) return;
        var attacker = victim.LastAggressor?.TryCast<Player>();
        if (UnRoles.Contains(bot.Role) && attacker && !IsSoldier(attacker)) Duties.CallHelp(victim.Position, attacker, bot.Group, Time.time);
        foreach (var player in _players)
            if (player.IsMe(victim.LastAggressor)) player.OnHit(bot);
    }

    internal static bool IsSoldier(Player player) => player.IsAI && UnRoles.Contains(player.Profile.Info.Settings.Role);

    internal void Tick(float now)
    {
        for (int i = _players.Count - 1; i >= 0; i--)
            if (!_players[i].IsHere) Drop(_players[i], now);
        if (_over) return;

        foreach (var player in _players) player.Frame(now);
        if (now < _nextTick) return;
        _nextTick = now + TickTime;

        Look(now);
        _parts.Run("outlaws", MarkOutlaws);
        _parts.Run("UN duties", () => Duties.Tick(OnDuty(), now));
        _parts.Run("reaction force", () => Avenge(now));
        for (int i = 0; i < _players.Count; i++) _players[i].Tick(now);
        _parts.Run("mortars", () => Shell(now));
    }

    private IEnumerable<(BotOwner, WildSpawnType)> OnDuty()
    {
        foreach (var bot in Bots.Values)
            if (bot.Owner && (bot.Role == UnRoles.Qrf || Plugin.Duties.Value && bot.Role is UnRoles.Security or UnRoles.Patrolman or UnRoles.Sniper)) yield return (bot.Owner, bot.Role);
    }

    private void Look(float now)
    {
        _alive.Clear();
        foreach (var player in _world.AllAlivePlayersList)
        {
            if (!player || !player.IsAI) continue;
            _alive.Add(player.Pointer);
            if (!Bots.TryGetValue(player.Pointer, out var bot))
                Bots[player.Pointer] = bot = new Tracked { Player = player, Role = player.Profile.Info.Settings.Role };

            var owner = player.AIData?.BotOwner;
            if (!owner || owner.BotsGroup == null) continue;
            bot.Owner = owner;
            bot.Group = owner.BotsGroup;
            bot.Squad = bot.Group.Pointer;
            if (UnRoles.Contains(bot.Role))
            {
                foreach (var one in _players) one.End.LearnVoice(player.Speaker);
                if (!bot.Ours) bot.Ours = OtherMods.KeepFromOrbit(owner);
                continue;
            }
            foreach (var one in _players) one.Look(bot, now);
        }

        List<IntPtr> gone = null;
        foreach (var (id, bot) in Bots)
            if (!_alive.Contains(id)) (gone ??= []).Add(id);
        if (gone == null) return;
        foreach (var id in gone)
        {
            Bots.Remove(id, out var bot);
            // a reaction team can also just leave
            bool killed = bot.Player && !bot.Player.HealthController.IsAlive;
            if (killed && UnRoles.Contains(bot.Role)) Remember(bot.Player.LastAggressor);
            foreach (var player in _players)
            {
                if (killed && player.IsMe(bot.Player.LastAggressor)) player.OnKill(bot, now);
                player.Forget(id);
            }
        }
    }

    // the season has soldiers ignore every pmc. the ones out for a player are shot on sight instead
    private void MarkOutlaws()
    {
        foreach (var pmc in Bots.Values)
        {
            if (!_players.Exists(p => p.IsAttackedBy(pmc)) && !_wanted.Contains(pmc.Player)) continue;
            foreach (var soldier in Bots.Values)
            {
                if (soldier.Group == null || !UnRoles.Contains(soldier.Role) || !_outlaws.Add((soldier.Squad, pmc.Player.Id))) continue;
                var rules = soldier.Group.BotGroupHostility;
                rules.InnerHostilityData.EnemiesByWarn.Add(pmc.Player.Id);
                rules.UpdateHostilityStatusForAllPlayers();
            }
        }
    }

    private void Remember(IPlayer killer)
    {
        var player = killer?.TryCast<Player>();
        if (!Plugin.Avengers.Value || !player || _wanted.Contains(player) || IsSoldier(player)) return;
        // a soldier can bleed out after the player who shot him has left
        if (!player.IsAI && RulesOf(player) == null) return;
        _wanted.Add(player);
        Plugin.Logger.LogInfo($"{(player.IsAI ? player.Profile.Info.Settings.Role.ToString() : "A player")} killed a UN soldier.");
    }

    // whoever kills a soldier gets a reaction team after him, as long as the map has one left
    private void Avenge(float now)
    {
        for (int i = _wanted.Count - 1; i >= 0; i--)
        {
            var killer = _wanted[i];
            if (!killer || !killer.HealthController.IsAlive)
            {
                _wanted.RemoveAt(i);
                continue;
            }
            if (Duties.IsHunted(killer, now) || Duties.Redirect(killer)) continue;
            SendTeam(killer, now);
        }
    }

    internal void SendTeam(Player prey, float now)
    {
        if (now < _nextTeam || _calls.Count == 0) return;
        _nextTeam = now + 150f;
        CallTeam(_calls.Min, prey);
    }

    internal void HoldTeams(float seconds) => _nextTeam = Time.time + seconds;

    internal void CallTeam(string call, Player prey, Vector3? place = null)
    {
        if (!_calls.Remove(call)) return;
        Plugin.Logger.LogInfo($"Calling a reaction team: {call}");
        // they come to the place, but don't hunt someone UNTAR has nothing against
        Duties.SendNextAfter(RulesOf(prey) is { IsEnemy: false } ? null : prey, place, Time.time);
        Singleton<GlobalEventDispatcher>.Instance.AnyEvent(call);
    }

    private void Announce(Player prey)
    {
        var hunted = RulesOf(prey);
        foreach (var player in _players) player.End.Show("UNTAR Quick Reaction Forces have arrived on the location.", player == hunted);
    }

    internal void ShellAt(Player player, Zone zone, float at) => _shells.Add((at, zone, player.Position, player));

    private void Shell(float now)
    {
        for (int i = _shells.Count - 1; i >= 0; i--)
        {
            if (now < _shells[i].At) continue;
            var (_, zone, target, player) = _shells[i];
            _shells.RemoveAt(i);
            // they don't shell their own
            foreach (var bot in Bots.Values)
            {
                if (!UnRoles.Contains(bot.Role) || !bot.Player || !zone.Contains(bot.Player.Position, 0f, 5f)) continue;
                zone = null;
                break;
            }
            Plugin.Logger.LogInfo(zone == null ? "No mortars, a UN soldier is in the area." : $"Mortars on {zone.Id}, {(player ? Vector3.Distance(target, player.Position) : -1f):0} m from the player.");
            if (zone != null) _world.ServerShellingController?.StartShellingPosition(target);
        }
    }

    // one soldier can't check or warn two people at once
    internal bool IsTaken(BotOwner soldier, UnPlayer by) => _players.Exists(p => p != by && p.IsDealingWith(soldier));

#if TESTING
    internal GameWorld World => _world;
    internal IReadOnlyList<UnPlayer> Players => _players;
    internal string Describe() => $"players {_players.Count} calls [{string.Join(",", _calls)}] faults [{_parts}]";
    internal string NextCall => _calls.Min;
#endif
}
