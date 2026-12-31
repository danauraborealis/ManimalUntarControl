using System;
using System.Collections.Generic;
using EFT;
using EFT.Communications;
using EFT.Interactive;
using EFT.UI.BattleTimer;
using UnityEngine;

namespace UntarControl.Client;

// one player's end of the rules: what he reads and hears, and which ways out he has. the rules talk to a player through
// this and nothing else, so with several players an add-on can put the real one on another pc
internal abstract class PlayerEnd
{
    internal abstract void Show(string text, bool bad = false);

    // a soldier's words once more, over the radio. everyone around him has heard them already
    internal abstract void Relay(Player soldier, UnLine line, int recording);

    // headquarters on a kill, and on sealed ground or UN property
    internal abstract void Report(UnLine line);
    internal abstract void ReportHostile();

    // shut for as long as he counts as hostile
    internal abstract void ShutExits(bool shut);

    // the open UN exit he stands in, if any
    internal abstract ExfiltrationPoint WaitsAt { get; }

    // it only starts when someone steps in, whoever stands there already needs a nudge
    internal abstract void Proceed(ExfiltrationPoint exit);

    internal virtual void LearnVoice(BaseSpeaker speaker) { }
}

// the player at this pc
internal sealed class LocalEnd : PlayerEnd
{
    private readonly Player _me;
    private readonly Radio _radio;
    private readonly UnExits _exits;
    private readonly Parts _parts = new();
    private float _nextTick;

    // these start on this pc, but the rules decide. does an exit stay shut until a soldier has checked him
    internal Func<ExfiltrationPoint, bool> MustWait;
    // a UN container, and what his modifiers do to the risk
    internal Action<string, float> Looted;

#if TESTING
    internal static bool Stay;
    internal UnExits Exits => _exits;
#endif

    internal LocalEnd(Player me, GameWorld world)
    {
        _me = me;
        _radio = new Radio(me);
        _exits = new UnExits(world);
    }

    internal void Tick(float now)
    {
        if (!_me) return;
        if (!_me.HealthController.IsAlive)
        {
            _exits.Hold();
            return;
        }
        _parts.Run("radio", () => _radio.Tick(now));
        if (now < _nextTick) return;
        _nextTick = now + UnRaid.TickTime;
        _parts.Run("timed exits", () => _exits.OpenTimed(_me));
        _exits.Hold();
    }

    internal override void Show(string text, bool bad = false)
    {
        if (bad) NotificationManager.DisplayWarningNotification(text, ENotificationDurationType.Long);
        else NotificationManager.DisplayMessageNotification(text, ENotificationDurationType.Long);
    }

    internal override void Relay(Player soldier, UnLine line, int recording) => _radio.Relay(Voice.Recording(soldier, line, recording));
    internal override void Report(UnLine line) => _radio.Report(line);
    internal override void ReportHostile() => _radio.ReportHostile();
    internal override void LearnVoice(BaseSpeaker speaker) => _radio.LearnVoice(speaker);

    internal override void ShutExits(bool shut)
    {
        _exits.Set(shut);
        if (!shut && WaitsAt is { } exit) exit.Proceed(_me);
    }

    internal override ExfiltrationPoint WaitsAt => _exits.Around(_me);
    internal override void Proceed(ExfiltrationPoint exit) => exit.Proceed(_me);

    internal void Mark(ExitTimerPanel row) => _exits.Mark(row);
    internal void SwapExits() => _exits.Swap();

    // a countdown or a car that is already paid for runs on
    internal bool MayLeave(ExfiltrationPoint exit, Player player)
    {
        if (!exit || !player || player.Pointer != _me.Pointer || exit.Status is EExfiltrationStatus.NotPresent or EExfiltrationStatus.Countdown) return true;
#if TESTING
        if (Stay) return false;
#endif
        return !_exits.Has(exit) || MustWait?.Invoke(exit) != true;
    }

    internal void OnLoot(LootableContainer box) => Looted?.Invoke(box.Id, Luck());

    private float Luck()
    {
        var perks = Perk.Of(_me.Profile);
        return perks.Contains(Perk.Lucky) ? 0.5f : perks.Contains(Perk.Unlucky) ? 2f : 1f;
    }
}

// the extras may fail without taking the kill rules and exits with them
internal sealed class Parts
{
    private readonly Dictionary<string, int> _faults = [];

    internal bool IsOff(string name) => _faults.GetValueOrDefault(name) >= 3;

    internal void Run(string name, Action run)
    {
        if (IsOff(name)) return;
        try { run(); }
        catch (Exception e)
        {
            _faults[name] = _faults.GetValueOrDefault(name) + 1;
            Plugin.Logger.LogError($"{name} failed{(IsOff(name) ? " and is off for this raid" : "")}: {e}");
        }
    }

#if TESTING
    public override string ToString() => string.Join(",", _faults);
#endif
}
