using System;
using System.Collections.Generic;
using CommonAssets.Scripts.Game;
using EFT;
using EFT.Interactive;
using EFT.UI.BattleTimer;
using UnityEngine;

namespace UntarControl.Client;

// live marks these "not hostile to UN". its extra UN car exits don't exist here, so their normal twin takes the rule
internal sealed class UnExits
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "ex_interchange_pmc_emercom", "Nothern_Checkpoint", "Road to Customs", "E7", "UN Roadblock", "ex_customs_pmc_crossroads"
    };

    // the cars, with the text key of their UN name
    private static readonly Dictionary<string, string> Cars = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ex_interchange_pmc_auto"] = "ex_interchange_pmc_auto_UN", ["ex_customs_pmc_auto"] = "ex_customs_pmc_auto_UN",
        [" V-Ex_light"] = " V-Ex_light_UN", ["Sandbox_VExit"] = "Sandbox_VExit_UN", ["Shorl_V-Ex"] = "Shorl_V-Ex_UN",
        ["E7_car"] = "E7_Car_UN", ["South V-Ex"] = "South V-Ex_UN"
    };

    private readonly List<ExfiltrationPoint> _exits = [];
    private readonly Dictionary<IntPtr, EExfiltrationStatus> _before = [];
    private readonly List<(ExfiltrationPoint Exit, ExfiltrationRequirement Timer)> _timed = [];
    private bool _closed;

    internal UnExits(GameWorld world)
    {
        foreach (var exit in world.ExfiltrationController.ExfiltrationPoints)
        {
            if (!exit || exit.Settings == null) continue;
            if (Names.Contains(exit.Settings.Name) || Cars.ContainsKey(exit.Settings.Name)) _exits.Add(exit);
            if (!exit.HasRequirements) continue;
            foreach (var asks in exit.Requirements)
                if (asks != null && asks.Requirement == ERequirementState.Timer) _timed.Add((exit, asks));
        }
    }

    // the game only looks at the clock when someone steps in, this is for whoever waits inside
    internal void OpenTimed(Player player)
    {
        for (int i = _timed.Count - 1; i >= 0; i--)
        {
            var (exit, timer) = _timed[i];
            if (exit && !timer.Met(player, exit)) continue;
            _timed.RemoveAt(i);
            if (exit && exit.InfiltrationMatch(player) && IsInside(exit, player)) exit.Proceed(player);
        }
    }

    private static bool IsInside(ExfiltrationPoint exit, Player player)
    {
        foreach (var inside in exit.Entered)
            if (inside && inside.Pointer == player.Pointer) return true;
        return false;
    }

#if TESTING
    internal string Describe() => string.Join(", ", System.Linq.Enumerable.Select(_exits, e => $"{e.Settings.Name}={e.Status}"));
#endif

    internal ExfiltrationPoint Around(Player player)
    {
        foreach (var exit in _exits)
            if (exit && exit.Status != EExfiltrationStatus.NotPresent && IsInside(exit, player)) return exit;
        return null;
    }

    internal bool Has(ExfiltrationPoint exit) => _exits.Exists(e => e && e.Pointer == exit.Pointer);

    // live's extra line in the exit list. runs right after the game filled the row
    internal void Mark(ExitTimerPanel row)
    {
        var exit = row._point;
        if (!exit || !Has(exit)) return;
        if (Cars.TryGetValue(exit.Settings.Name, out string name)) row._pointName.text = name.Localized();

        string line = (_closed ? "EXFIL_UnEnemy_Became" : "EXFIL_NotUnEnemy").Localized();
        if (_closed)
        {
            line = $"<color=#{ColorUtility.ToHtmlStringRGB(row._lockedTextColor)}>{line}</color>";
            row._pointStatusLabel.color = row._lockedTextColor;
        }
        bool asksForSomething = row._visited == ExitTimerPanel.EVisitedStatus.Visited && exit.HasRequirements && row._itemsObject.activeSelf;
        row._itemsToBringLabel.text = asksForSomething ? row._itemsToBringLabel.text + "\n" + line : line;
        row._itemsObject.SetActive(true);
    }

    internal IEnumerable<ExfiltrationPoint> All => _exits.FindAll(e => e);

    internal void Set(bool closed)
    {
        _closed = closed;
        foreach (var exit in _exits)
        {
            if (!exit) continue;
            if (closed) Close(exit);
            else if (_before.Remove(exit.Pointer, out var status) && exit.Status == EExfiltrationStatus.NotPresent) exit.Status = status;
        }
    }

    // these are only shut for the player here. swaps in what they are for everyone else, and back the second time
    internal void Swap()
    {
        foreach (var exit in _exits)
            if (exit && _before.TryGetValue(exit.Pointer, out var status)) (_before[exit.Pointer], exit._status) = (exit._status, status);
    }

    // the raid can open one by itself later, a car or a timed gate
    internal void Hold()
    {
        if (!_closed) return;
        foreach (var exit in _exits)
        {
            if (!exit || exit.Status == EExfiltrationStatus.NotPresent) continue;
            // someone else is leaving with the car, it wont be there anymore
            bool leaves = exit.Status == EExfiltrationStatus.Countdown && !exit.Reusable;
            Close(exit);
            if (leaves) _before[exit.Pointer] = EExfiltrationStatus.NotPresent;
        }
    }

    private void Close(ExfiltrationPoint exit)
    {
        if (exit.Status == EExfiltrationStatus.NotPresent) return;
        // a countdown that was running starts over once the exit is back
        _before[exit.Pointer] = exit.Status == EExfiltrationStatus.Countdown ? EExfiltrationStatus.UncompleteRequirements : exit.Status;
        exit.Status = EExfiltrationStatus.NotPresent;
    }
}
