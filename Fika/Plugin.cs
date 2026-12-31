using System;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using CommonAssets.Scripts.ArtilleryShelling.Client;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Modding;
using Fika.Core.Modding.Events;
using Fika.Core.Networking.Packets.World;
using HarmonyLib;
using UnityEngine;
using UntarControl.Client;

namespace UntarControl.Fika;

// the UN rules run where the bots are. this adds the players who joined from another pc, on a headless as well as on
// a host who plays himself. every pc in the raid needs it
[BepInPlugin(BuildInfo.Guid + ".fika", BuildInfo.DisplayName + ".Fika", BuildInfo.Version)]
[BepInDependency(BuildInfo.Guid)]
[BepInDependency("com.fika.core")]
public sealed class Plugin : BasePlugin
{
    internal static ManualLogSource Logger;

    public override void Load()
    {
        Logger = Log;
        var harmony = new Harmony(BuildInfo.Guid + ".fika");
        void Patch(string what, Type target, string method, HarmonyMethod before = null, HarmonyMethod after = null) =>
            Try(what, () => harmony.Patch(AccessTools.DeclaredMethod(target, method) ?? throw new MissingMethodException(target.Name, method), before, after));

        Try("the UN rules for other players", () =>
        {
            FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerCreatedEvent>(e => Link.Open(e.Manager));
            AddComponent<Runner>();
        });
        Patch("the reason for a refused raid", typeof(FikaBackendUtils), nameof(FikaBackendUtils.JoinMatch), after: new(typeof(Joining), nameof(Joining.After)));
        Patch("exits after a reconnect", typeof(RequestSubPackets.ExfiltrationRequest), nameof(RequestSubPackets.ExfiltrationRequest.HandleRequest), new(typeof(Rejoining), nameof(Rejoining.Swap)), new(typeof(Rejoining), nameof(Rejoining.Swap)));
        Patch("kills by other players", typeof(FikaPlayer), nameof(FikaPlayer.HandleDamagePacket), new(typeof(Hits), nameof(Hits.Before)), new(typeof(Hits), nameof(Hits.After)));
        Patch("modifiers on hits", typeof(ObservedPlayer), nameof(ObservedPlayer.ApplyShot), after: new(typeof(Hits), nameof(Hits.AfterShot)));
        Patch("voices on a headless", typeof(Client.Voice), nameof(Client.Voice.Say), new(typeof(Soldiers), nameof(Soldiers.BeforeSay)));
        Patch("gestures on a headless", typeof(Gestures), nameof(Gestures.Show), new(typeof(Soldiers), nameof(Soldiers.BeforeShow)));
        Patch("the padlock on offer", typeof(Padlocks), nameof(Padlocks.Offer), after: new(typeof(Locks), nameof(Locks.AfterOffer)));
        Patch("padlocks", typeof(Padlocks), "Start", new(typeof(Locks), nameof(Locks.BeforeStart)));
        Patch("the mortar warning", typeof(ArtilleryAlarmLogic), "OnReceiveShellingNotify", new(typeof(Alarm), nameof(Alarm.BeforeWarning)));
        Patch("the mortar alarm", typeof(ArtilleryAlarmLogic), "OnChangePlayerShellingAlertStateEvent", new(typeof(Alarm), nameof(Alarm.BeforeStage)));
    }

    internal static void Try(string what, Action run)
    {
        try { run(); }
        catch (Exception e) { Logger.LogError($"{what} failed: {e}"); }
    }
}

public sealed class Runner(IntPtr pointer) : MonoBehaviour(pointer)
{
    private float _next;

    private void Update()
    {
        if (Time.time < _next) return;
        _next = Time.time + 0.25f;
        try
        {
            Host.Tick(Time.time);
            Guest.Tick();
        }
        catch (Exception e)
        {
            // once every few seconds is enough to read about it
            _next = Time.time + 5f;
            Plugin.Logger.LogError($"Following the raid failed: {e}");
        }
    }
}
