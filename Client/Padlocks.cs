using System;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using EFT.Communications;
using EFT.GameTriggers;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace UntarControl.Client;

// padlocks are shot off: a hit on one sends a trigger that opens the door or box behind it.
// Lockpicker sends the same one after some work with a multitool
internal static class Padlocks
{
    private const string Multitool = "544fb5454bdc2df8738b456a";
    private const float Time = 2f, TorchTime = 10f;

    private static readonly Dictionary<string, TriggerBallistic> Locks = [];
    private static IntPtr _world;

    internal static Dictionary<string, TriggerBallistic> Find(GameWorld world)
    {
        if (_world == world.Pointer) return Locks;
        _world = world.Pointer;
        Locks.Clear();
        var senders = new Dictionary<string, TriggerBallistic>();
        foreach (var trigger in Resources.FindObjectsOfTypeAll<TriggerBallistic>())
        {
            if (!trigger || !trigger.gameObject.scene.IsValid()) continue;
            if (!string.IsNullOrEmpty(trigger._triggerId)) senders[trigger._triggerId] = trigger;
            if (trigger.TryCast<TriggerDoorBallistic>()?._door is { } door && door) Locks[door.Id] = trigger;
        }
        foreach (var handler in Resources.FindObjectsOfTypeAll<HandlerInteractable>())
            if (handler && !string.IsNullOrEmpty(handler._interactableId) && handler._triggerId != null && senders.TryGetValue(handler._triggerId, out var sender))
                Locks[handler._interactableId] = sender;
        Plugin.Logger.LogInfo($"{Locks.Count} padlocked doors and boxes.");
        return Locks;
    }

    internal static void Offer(GamePlayerOwner owner, WorldInteractiveObject thing, ref AvailableInteractionState offered)
    {
        if (PerkTicker.Raid is not { } raid || !raid.Has(Perk.Lockpicker) || !thing || thing.DoorState != EDoorState.Locked) return;
        var me = raid.Me;
        float time = Time;
        Action open;
        if (thing.TryCast<Switch>() is { } spot)
        {
            var flame = Flame(spot);
            if (!flame) return;
            time = TorchTime;
            open = () => Burn(me, spot, flame);
        }
        else
        {
            if (offered?.Actions == null || !Find(Comfort.Common.Singleton<GameWorld>.Instance).TryGetValue(thing.Id, out var padlock) || !padlock || padlock._isDone) return;
            if (thing.TryCast<Door>() is { } door && !OnItsSide(me, door, padlock.transform)) return;
            open = () => { if (padlock && !padlock._isDone) padlock.EmitTrigger(); };
        }
        if (!HasTool(me)) return;

        // without the torch its spot offers nothing at all
        offered ??= new AvailableInteractionState();
        offered.Actions ??= new Il2CppSystem.Collections.Generic.List<InteractionAction>();
        offered.Actions.Add(new InteractionAction { Name = "Perks/OpenPadlock/Button", Action = new Action(() => Plugin.Try("Lockpicker", () => Start(owner, time, open))) });
        offered.Error = null;
        offered.InitSelected();
    }

    // the second kind opens with the gas torch: the Labyrinth has two. Terminal and Icebreaker use the same flame, but not on padlocks
    internal static Transform Flame(Switch spot)
    {
        var set = spot.transform.parent;
        if (!set || string.IsNullOrEmpty(spot.KeyId)) return null;
        bool padlock = false;
        for (int i = 0; i < set.childCount; i++) padlock |= set.GetChild(i).name.StartsWith("padlock", StringComparison.Ordinal);
        return padlock ? set.Find("RezakVFX") : null;
    }

    // same as putting the torch on it, just without the flame
    internal static void Burn(Player me, Switch spot, Transform flame)
    {
        if (!spot || spot.DoorState != EDoorState.Locked) return;
        for (int i = 0; i < flame.childCount; i++) flame.GetChild(i).gameObject.SetActive(false);
        spot.InteractingPlayer = me.Cast<IPlayer>(); // the trigger goes out in his name
        spot.Interact(new InteractionResult(EInteractionType.Unlock));
    }

    // no reaching through a door, same as live
    private static bool OnItsSide(Player me, Door door, Transform padlock)
    {
        var box = door.GetComponent<BoxCollider>();
        if (!box) return true;
        var size = Vector3.Scale(box.size, door.transform.lossyScale);
        int thin = Mathf.Abs(size.x) < Mathf.Abs(size.y) ? 0 : 1;
        if (Mathf.Abs(size.z) < Mathf.Abs(size[thin])) thin = 2;
        float side = door.transform.InverseTransformPoint(padlock.position)[thin] - box.center[thin];
        return Mathf.Abs(side) < 0.01f || side * (door.transform.InverseTransformPoint(me.Position)[thin] - box.center[thin]) > 0f;
    }

    private static bool HasTool(Player me)
    {
        var carried = new Il2CppSystem.Collections.Generic.List<Item>();
        me.Inventory.GetPlayerItemsNonAlloc(carried);
        foreach (var item in carried)
            if (item.StringTemplateId == Multitool) return true;
        return false;
    }

    private static void Start(GamePlayerOwner owner, float time, Action open)
    {
        var me = owner.Player;
        if (me.CurrentStateName != EPlayerState.Idle)
        {
            NotificationManager.DisplayWarningNotification("Perks/OpenPadlock/Move".Localized());
            return;
        }
        owner.ShowObjectivesPanel("Perks/OpenPadlock/Timer", time);
        me.CurrentManagedState.Plant(true, true, time, new Action<bool>(done => Plugin.Try("Lockpicker", () =>
        {
            owner.CloseObjectivesPanel();
            if (done) open();
            owner.ClearInteractionState();
        })));
    }
}

internal sealed class PadlockPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(InteractionContextHelper), nameof(InteractionContextHelper.GetAvailableActions), [typeof(GamePlayerOwner), typeof(IInteractive)]);

    [PatchPostfix]
    private static void Postfix(GamePlayerOwner owner, IInteractive interactive, ref AvailableInteractionState __result)
    {
        try { Padlocks.Offer(owner, interactive?.TryCast<WorldInteractiveObject>(), ref __result); }
        catch (Exception e) { Plugin.Logger.LogError($"Padlock check failed: {e}"); }
    }
}
