using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using EFT;
using EFT.InventoryLogic;
using EFT.Quests;
using EFT.Trading;
using EFT.UI.Ragfair;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using UnityEngine.UI;

namespace UntarControl.Client;

// the season's flea market: traders only until Peacekeeper has his fuel, then in steps and in euros
internal static class SeasonFlea
{
    internal sealed class Goal
    {
        public string Quest { get; set; }
        public int Offers { get; set; }
        public float Commission { get; set; }
        public int ItemLevel { get; set; }
    }

    private static Goal[] _goals;
    private static RagFair _fair;
    private static int _reached;

    // both characters can end up with the same settings object
    private static RagfairSettings _settings;
    private static float _itemTax, _requirementTax;
    private static int _level;
    private static bool _levels;
    private static Il2CppReferenceArray<RagfairSettings.OfferCount> _limits;

    internal static bool On { get; private set; }
    internal static bool Closed => On && _reached == 0;

    private static Goal[] Goals
    {
        get
        {
            if (_goals != null) return _goals;
            using var stream = typeof(SeasonFlea).Assembly.GetManifestResourceStream("flea.json");
            return _goals = JsonSerializer.Deserialize<Goal[]>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
    }

    internal static void Begin(RagFair fair, RagfairSettings settings, Profile profile)
    {
        if (_settings == null || _settings.Pointer != settings.Pointer)
        {
            _settings = settings;
            (_itemTax, _requirementTax, _level, _levels, _limits) = (settings.communityItemTax, settings.communityRequirementTax, settings.minUserLevel, settings.RagfairMinUserLevelByCategory, settings.maxActiveOfferCount);
        }
        else (settings.communityItemTax, settings.communityRequirementTax, settings.minUserLevel, settings.RagfairMinUserLevelByCategory, settings.maxActiveOfferCount) = (_itemTax, _requirementTax, _level, _levels, _limits);

        _fair = fair;
        _reached = 0;
        On = fair._session?.TryCast<IClientSession>()?.GameModeDescriptor?.IsSeasonal == true;
        if (!On) return;
        while (_reached < Goals.Length && Done(profile, Goals[_reached].Quest)) _reached++;
        settings.minUserLevel = 1;
        SetTerms();
    }

    private static bool Done(Profile profile, string quest)
    {
        if (profile.QuestsData == null) return false;
        foreach (var data in profile.QuestsData)
            if (data.Id == quest) return data.Status == EQuestStatus.Success;
        return false;
    }

    private static void SetTerms()
    {
        var goal = Goals[Math.Max(_reached, 1) - 1];
        _settings.RagfairMinUserLevelByCategory = _levels && _reached > 0;
        _settings.communityItemTax = _settings.communityRequirementTax = goal.Commission;
        _settings.maxActiveOfferCount = new RagfairSettings.OfferCount[] { new(-2147483600f, 2147483600f, goal.Offers, goal.Offers) };
    }

    internal static void Finished(string quest)
    {
        int goal = On ? Array.FindIndex(Goals, g => g.Quest == quest) + 1 : 0;
        if (goal <= _reached) return;
        _reached = goal;
        SetTerms();
        _fair.UpdateRagfairStatus();
    }

    // items keep their normal levels, the tasks stand in for the player's
    internal static int ItemLevel => _reached == 0 ? 0 : Goals[_reached - 1].ItemLevel;
    internal static int TaskFor(int level) => Array.FindIndex(Goals, g => g.ItemLevel >= level) + 1;
    internal static string TaskLabel(int level) => $"{"Task".Localized()} {TaskFor(level)}";
    internal static string LockHint(int level) =>
        $"{"ragfair/This item will be available with the quest completion".Localized().TrimEnd('.', '\u3002')}: {(Goals[TaskFor(level) - 1].Quest + " name").Localized()}";

    internal static float Course(EFT.HandBook.Handbook handbook) => handbook.StructuredItems[CurrencyUtil.GetCurrencyId(ECurrencyType.EUR).ToString()].Data.Price;

    // rounded like on the server
    internal static int InEuros(double roubles, EFT.HandBook.Handbook handbook) => (int)Math.Ceiling(Math.Round(Math.Round(roubles) / Course(handbook), 6));

    internal static bool CanPay(int euros, InventoryController inventory) =>
        euros > 0 && InventoryExtension.GetMoneySums(ItemExtensions.GetAllItems(inventory.Inventory.Stash))[ECurrencyType.EUR] >= euros;

    internal static string Text(int euros) => LocalizationExtensions.FormatSeparate(euros, " ") + " \u20ac";
}

internal sealed class FleaSettingsPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(RagFair), nameof(RagFair.UpdateSettings));

    [PatchPrefix]
    private static void Prefix(RagFair __instance, RagfairSettings settings, Profile profile)
    {
        try { SeasonFlea.Begin(__instance, settings, profile); }
        catch (Exception e) { Plugin.Logger.LogError($"The season's flea market failed: {e}"); }
    }
}

// a level nobody has is how the game keeps the page open for trader offers alone
internal sealed class FleaPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(RagFair), nameof(RagFair.UpdateRagfairStatus));

    [PatchPrefix]
    private static void Prefix(out int __state)
    {
        __state = -1;
        if (!SeasonFlea.Closed || RagFair.Settings == null) return;
        __state = RagFair.Settings.minUserLevel;
        RagFair.Settings.minUserLevel = int.MaxValue;
    }

    [PatchFinalizer]
    private static void Finalizer(int __state)
    {
        if (__state >= 0) RagFair.Settings.minUserLevel = __state;
    }
}

internal sealed class FleaTextPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(RagFair), nameof(RagFair.GetStatusDescription));

    [PatchPrefix]
    private static bool Prefix(RagFair __instance, ref string __result)
    {
        if (!SeasonFlea.Closed || __instance.Status != RagFair.ERagFairStatus.LevelCapped) return true;
        __result = "ragfair/LockedByQuest".Localized();
        return false;
    }
}

internal sealed class FleaItemLockPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(RagFair), nameof(RagFair.IsCategoryOrItemLockedByLevel),
        [typeof(string), typeof(int), typeof(EFT.HandBook.Handbook), typeof(int).MakeByRefType()]);

    [PatchPrefix]
    private static void Prefix(ref int playerLevel)
    {
        if (SeasonFlea.On) playerLevel = SeasonFlea.ItemLevel;
    }

    // below zero is the game's own word for never
    [PatchPostfix]
    private static void Postfix(bool __result, ref int level)
    {
        if (SeasonFlea.On && __result && SeasonFlea.TaskFor(level) == 0) level = -1;
    }
}

internal sealed class FleaLockHintPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(RagFair), nameof(RagFair.GetLocalizedLevelLockHint));

    [PatchPrefix]
    private static bool Prefix(ref string __result, int level)
    {
        if (!SeasonFlea.On || level <= 0) return true;
        __result = SeasonFlea.LockHint(level);
        return false;
    }
}

internal sealed class FleaLockLabelPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(RagfairUnlockLevelView), nameof(RagfairUnlockLevelView.SetLockByLevel));

    [PatchPostfix]
    private static void Postfix(RagfairUnlockLevelView __instance, bool locked, int level)
    {
        if (SeasonFlea.On && locked && level > 0) __instance._lockByLevelValue.text = SeasonFlea.TaskLabel(level);
    }
}

// the stash in the offer window writes its own hint
internal sealed class FleaLockStashPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(EFT.UI.RagfairNewOfferContext), nameof(EFT.UI.RagfairNewOfferContext.IsLockedByLevel));

    [PatchPostfix]
    private static void Postfix(EFT.UI.RagfairNewOfferContext __instance, bool __result, Item item, ref string message)
    {
        if (SeasonFlea.On && __result && item.CanSellOnRagfair && __instance._ragfair.IsItemOrChildLockedByLevelRecursive(item, out int level) && level > 0) message = SeasonFlea.LockHint(level);
    }
}

internal sealed class FleaLockInfoPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(EFT.UI.ItemSpecificationPanel), nameof(EFT.UI.ItemSpecificationPanel.TryGetRagfairAttribute));

    [PatchPostfix]
    private static void Postfix(bool __result, ItemAttribute attribute)
    {
        if (!SeasonFlea.On || !__result || attribute?.Name != "ragfair/UnlockAtLevelAttribute") return;
        string label = SeasonFlea.TaskLabel((int)attribute.Base.Invoke());
        attribute.StringValue = (Func<string>)(() => label);
    }
}

// live's banner is blue there, orange stays for a level that's too low.
// the list fills it in without calling Show, so this hangs on Update
internal sealed class FleaBannerPatch : ModulePatch
{
    // the glow lies over the text and only adds its light
    private static readonly Color Blue = new(0.24f, 0.467f, 0.59f), Light = new(0.05f, 0.215f, 0.315f);
    private static readonly Dictionary<int, (Color Color, Sprite Sprite)> Before = [];
    private static readonly HashSet<int> Painted = [];
    private static Sprite _glow;

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(RagfairAvailabilityWarning), nameof(RagfairAvailabilityWarning.Update));

    [PatchPostfix]
    private static void Postfix(RagfairAvailabilityWarning __instance)
    {
        int banner = __instance.GetInstanceID();
        if (SeasonFlea.Closed ? !Painted.Add(banner) : !Painted.Remove(banner)) return;
        try
        {
            foreach (var image in __instance.GetComponentsInChildren<Image>(true))
            {
                int id = image.GetInstanceID();
                if (!Before.TryGetValue(id, out var was)) Before[id] = was = (image.color, image.sprite);
                image.color = !SeasonFlea.Closed ? was.Color : was.Sprite ? Light : Blue;
                if (was.Sprite) image.sprite = SeasonFlea.Closed ? Glow() : was.Sprite;
            }
        }
        catch (Exception e) { Plugin.Logger.LogError($"The flea market banner failed: {e}"); }
    }

    // the game's own is dark red, no tint turns that blue
    private static Sprite Glow()
    {
        if (_glow) return _glow;
        const int width = 128, height = 32;
        var pixels = new Color32[width * height];
        for (int i = 0; i < pixels.Length; i++)
        {
            float x = (i % width + 0.5f) / width * 2 - 1, y = (i / width + 0.5f) / height * 2 - 1;
            pixels[i] = new Color32(255, 255, 255, (byte)(255 * Mathf.SmoothStep(0, 1, 1 - Mathf.Sqrt(x * x + y * y))));
        }
        var picture = new Texture2D(width, height, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
        picture.SetPixels32(pixels);
        picture.Apply();
        _glow = Sprite.Create(picture, new Rect(0, 0, width, height), new Vector2(0.5f, 0.5f));
        _glow.hideFlags = HideFlags.HideAndDontSave;
        return _glow;
    }
}

internal sealed class FleaGoalPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(QuestControllerClientBackend), nameof(QuestControllerClientBackend.SetConditionalStatus));

    [PatchPostfix]
    private static void Postfix(Quest quest, EQuestStatus status)
    {
        try { if (status == EQuestStatus.Success) SeasonFlea.Finished(quest.Id); }
        catch (Exception e) { Plugin.Logger.LogError($"The flea market's next step failed: {e}"); }
    }
}

internal sealed class FleaOfferWindowPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(AddOfferWindow), nameof(AddOfferWindow.Show),
        [typeof(InventoryController), typeof(Il2CppReferenceArray<CompoundItem>), typeof(RagFair), typeof(EFT.HandBook.Handbook), typeof(EFT.UI.ItemUiContext), typeof(WeaponPreviewPool), typeof(Item)]);

    [PatchPostfix]
    private static void Postfix(AddOfferWindow __instance)
    {
        if (!SeasonFlea.On) return;
        foreach (var row in __instance._requirementViews)
        {
            if (row.CurrencyType == ECurrencyType.EUR) continue;
            __instance._dynamicRequirementViews.Remove(row);
            row.gameObject.SetActive(false);
        }
    }
}

// a click on one of the market prices fills in roubles
internal sealed class FleaPricePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(AddOfferWindow), nameof(AddOfferWindow.PricesPanelOnOnPriceClick));

    [PatchPrefix]
    private static bool Prefix(AddOfferWindow __instance, float priceFloat)
    {
        if (!SeasonFlea.On) return true;
        foreach (var row in __instance._dynamicRequirementViews)
            if (row.CurrencyType == ECurrencyType.EUR) row.SetValue(SeasonFlea.InEuros(priceFloat, __instance._handbook).ToString());
        return false;
    }
}

internal sealed class FleaFeePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(AddOfferWindow), nameof(AddOfferWindow.SetPrices));

    [PatchPostfix]
    private static void Postfix(AddOfferWindow __instance)
    {
        try
        {
            if (!SeasonFlea.On || __instance._selectedItem == null) return;
            int fee = SeasonFlea.InEuros(PriceCalculator.CalculateTaxPrice(__instance._selectedItem, __instance._offerContext.OfferItemCount, __instance._requirementsCost, __instance._sellInOnePiece), __instance._handbook);
            __instance._taxPrice.text = SeasonFlea.Text(fee);
            __instance._addOfferButton.Interactable = SeasonFlea.CanPay(fee, __instance._inventoryController) && !__instance._ragfair.IsItemOrChildLockedByLevelRecursive(__instance._selectedItem, out _);
        }
        catch (Exception e) { Plugin.Logger.LogError($"The flea market fee failed: {e}"); }
    }
}

internal sealed class FleaRenewPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(RenewOfferWindow), nameof(RenewOfferWindow.UpdateInfo));

    [PatchPostfix]
    private static void Postfix(RenewOfferWindow __instance)
    {
        try
        {
            if (!SeasonFlea.On) return;
            var offer = __instance.Offer;
            int fee = SeasonFlea.InEuros((offer.ItemsCost + offer.RequirementsCost) * offer.TotalItemCount * RagFair.Settings.renewPricePerHour / 100 * __instance.HoursCount, EFT.UI.ItemUiContext.Instance.Session.RagFair._handbook);
            __instance._taxPriceLabel.text = SeasonFlea.Text(fee);
            __instance._renewButton.Interactable = SeasonFlea.CanPay(fee, __instance._inventoryController);
        }
        catch (Exception e) { Plugin.Logger.LogError($"The renewal fee failed: {e}"); }
    }
}
