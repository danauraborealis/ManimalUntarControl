#if TESTING
using System;
using System.IO;
using System.Linq;
using EFT.UI;
using EFT.UI.Screens;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

namespace UntarControl.Client;

// only in test builds: presses menu buttons by name, so a test runs without the mouse
public sealed class MenuTest(IntPtr pointer) : MonoBehaviour(pointer)
{
    private static readonly string CommandFile = Environment.GetEnvironmentVariable("UNTAR_TEST") + ".menu";

    private void Update()
    {
        Application.runInBackground = true;
        if (!File.Exists(CommandFile)) return;
        var lines = File.ReadAllLines(CommandFile);
        File.Delete(CommandFile);
        foreach (string line in lines)
            try { Run(line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries)); }
            catch (Exception e) { Plugin.Logger.LogError($"[menu] {line}: {e.Message}"); }
    }

    private static string _map;

    // maps the screen doesn't offer, like the labyrinth
    internal static void PickMap(EFT.MatchmakerOperation op)
    {
        if (string.IsNullOrEmpty(_map)) return;
        foreach (var way in op._session.Cast<EFT.IClientSession>().LocationSettings.locations)
            if (string.Equals(way.Value.Id, _map, StringComparison.OrdinalIgnoreCase))
            {
                op._raidSettings.SelectedLocation = way.Value;
                op._offlineRaidSettings.SelectedLocation = way.Value;
                Plugin.Logger.LogInfo($"[menu] going to {way.Value.Id}");
            }
    }

    private static void Run(string[] a)
    {
        if (a.Length == 0) return;
        string what = a.Length > 1 ? a[1] : "";
        // what the season card's info button does, it doesn't listen to a plain click
        if (a[0] == "intro")
        {
            var data = what == "leagues" ? EFTHardSettings.Instance.SeasonsLeaguesCarouselData : EFTHardSettings.Instance.SeasonsIntroCarouselData;
            new SeasonsIntroScreen.SeasonsIntroScreenController(data.Pages).ShowScreen(EScreenState.Queued);
            return;
        }
        if (a[0] == "tip")
        {
            // the tooltip of a skill as the season character sees it
            var tip = Resources.FindObjectsOfTypeAll<SkillTooltip>().First(t => t.gameObject.scene.IsValid());
            foreach (var skill in SPTushonka.Reflection.Utils.ClientAppUtils.GetClientApp().GetClientBackEndSession().Profile.Skills.DisplayList)
            {
                if (what != "" && !what.Split(',').Contains(skill.Id.ToString())) continue;
                tip.Show(skill);
                string text = tip._description.text;
                int bullet = text.IndexOf('\u2022');
                Plugin.Logger.LogInfo($"[menu] {skill.Id}: {(bullet < 0 ? "no modifiers" : text[Math.Max(0, text.LastIndexOf("<color", bullet))..].Replace("\r", "").Replace('\n', '|'))}");
            }
            tip.Close();
            return;
        }
        if (a[0] == "hover")
        {
            foreach (var over in FindObjectsOfType<MonoBehaviour>().Where(b => b && b.isActiveAndEnabled && b.TryCast<IPointerEnterHandler>() != null && PathOf(b.transform).Contains(what, StringComparison.OrdinalIgnoreCase)).Take(1))
                Plugin.Logger.LogInfo($"[menu] over {PathOf(over.transform)} {ExecuteEvents.Execute(over.gameObject, new PointerEventData(EventSystem.current), ExecuteEvents.pointerEnterHandler)}");
            return;
        }
        if (a[0] == "map") { _map = what; return; }
        if (a[0] == "home")
        {
            // home | home <action> | home episode
            var now = PerkTicker.Now;
            Plugin.Logger.LogInfo($"[menu] hideout modifiers {(now == null ? "off" : $"on for {now.Me.name}, raid {PerkTicker.Raid != null}")}");
            if (what == "episode") now.Phantoms.Begin(Time.time);
            else if (what != "") now.Happened(what);
            return;
        }
        if (a[0] == "shot") { ScreenCapture.CaptureScreenshot(what); return; }
        if (a[0] == "flea") { Flea(what.Split(' ')); return; }
        if (a[0] == "luck") { RaidPerks.Luck = float.Parse(what); return; }
        if (a[0] == "repair")
        {
            // the window a right click on the item opens
            var view = FindObjectsOfType<EFT.UI.DragAndDrop.ItemView>().First(v => v && v.isActiveAndEnabled && v.Item?.StringTemplateId.StartsWith(what) == true);
            var ui = ItemUiContext.Instance;
            ui.OpenRepairWindow(ui.Session.Cast<EFT.Repairing.IRepairController>().RepairController, view.ItemContext);
            Plugin.Logger.LogInfo($"[menu] repairing {view.Item.StringTemplateId} at {view.Item.GetItemComponent<EFT.InventoryLogic.RepairableComponent>().Durability}");
            return;
        }
        if (a[0] == "gym")
        {
            var gym = FindObjectsOfType<EFT.Hideout.HideoutArea>().First(h => h.Data?.Template?.Type == EFT.EAreaType.Gym);
            var bench = gym.Data.Template.AreaBehaviour.Cast<EFT.Hideout.WorkoutBehaviour>();
            if (what is "" or "start")
                foreach (var way in EFT.InteractionContextHelper.GetAvailableHideoutActions(FindObjectsOfType<EFT.HideoutPlayerOwner>().First(), gym.Cast<EFT.IInteractive>()).Actions)
                {
                    Plugin.Logger.LogInfo($"[menu] gym offers '{way.Name}' disabled {way.Disabled}");
                    if (what == "start" && way.Name.Contains("orkout")) way.Action.Invoke();
                }
            else bench.OnSingleQteFinished(what == "hit", bench._qteController._qteResult);
            Plugin.Logger.LogInfo($"[menu] gym {what}");
            return;
        }
        if (a[0] == "pics")
        {
            foreach (var g in FindObjectsOfType<UnityEngine.UI.Graphic>().Where(g => g && g.isActiveAndEnabled && PathOf(g.transform).Contains(what, StringComparison.OrdinalIgnoreCase)))
            {
                string shows = g.TryCast<UnityEngine.UI.Image>()?.sprite?.name ?? g.TryCast<UnityEngine.UI.RawImage>()?.texture?.name;
                if (!g.TryCast<TMP_Text>()) Plugin.Logger.LogInfo($"[menu] {PathOf(g.transform)} {g.GetIl2CppType().Name} '{shows}' {g.rectTransform.rect.size} {ColorUtility.ToHtmlStringRGBA(g.color)} {g.material?.shader?.name}");
            }
            return;
        }
        if (a[0] == "texts")
        {
            foreach (var t in FindObjectsOfType<TMP_Text>().Where(t => t && t.isActiveAndEnabled && PathOf(t.transform).Contains(what, StringComparison.OrdinalIgnoreCase)))
                Plugin.Logger.LogInfo($"[menu] {PathOf(t.transform)} '{t.text?.Replace('\n', ' ')}' {ColorUtility.ToHtmlStringRGBA(t.color)}");
            return;
        }
        var found = FindObjectsOfType<MonoBehaviour>()
            .Where(b => b && b.isActiveAndEnabled && b.TryCast<IPointerClickHandler>() != null)
            .Select(b => (Behaviour: b, Path: PathOf(b.transform), Text: b.GetComponentInChildren<TMP_Text>()?.text?.Replace('\n', ' ') ?? ""))
            .Where(b => (b.Path + " '" + b.Text + "'").Contains(what, StringComparison.OrdinalIgnoreCase))
            .GroupBy(b => b.Behaviour.gameObject.GetInstanceID()).Select(g => g.First()).ToArray();
        if (a[0] == "ui")
        {
            foreach (var b in found) Plugin.Logger.LogInfo($"[menu] {b.Path} '{b.Text}' {b.Behaviour.GetIl2CppType().Name}");
            Plugin.Logger.LogInfo($"[menu] {found.Length} things to press");
        }
        else if (a[0] == "press")
        {
            if (found.Length == 0) { Plugin.Logger.LogInfo($"[menu] nothing called {what}"); return; }
            var data = new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left };
            bool done = ExecuteEvents.Execute(found[0].Behaviour.gameObject, data, ExecuteEvents.pointerClickHandler);
            Plugin.Logger.LogInfo($"[menu] pressed {found[0].Path} '{found[0].Text}' {done}, {found.Length} matched");
        }
    }

    // flea | flea pick <template> | flea price <euros> | flea market <roubles> | flea item <template>
    private static void Flea(string[] a)
    {
        var fair = ItemUiContext.Instance.Session.RagFair;
        var now = EFT.UI.Ragfair.RagFair.Settings;
        var window = FindObjectsOfType<EFT.UI.Ragfair.AddOfferWindow>().FirstOrDefault(w => w && w.isActiveAndEnabled);
        if (a[0] == "pick")
            foreach (var item in EFT.InventoryLogic.ItemExtensions.GetAllItems(window._inventoryController.Inventory.Stash).ToArray())
                if (item.StringTemplateId == a[1]) { window._offerContext.SelectItem(item); break; }
        if (a[0] == "price") foreach (var row in window._dynamicRequirementViews) row.SetValue(a[1]);
        if (a[0] == "item")
        {
            bool shut = fair.IsCategoryOrItemLockedByLevelRecursive(a[1], out int level);
            Plugin.Logger.LogInfo($"[menu] {EFT.LocalizationExtensions.Localized(a[1] + " Name", null)} locked {shut} level {level} '{(shut ? EFT.UI.Ragfair.RagFair.GetLocalizedLevelLockHint(level) : "")}'");
        }
        if (a[0] == "hint")
            foreach (var item in EFT.InventoryLogic.ItemExtensions.GetAllItems(window._inventoryController.Inventory.Stash).ToArray())
                if (item.StringTemplateId == a[1]) { Plugin.Logger.LogInfo($"[menu] {a[1]} locked {window._offerContext.IsLockedByLevel(item, out string why)} '{why}'"); break; }
        if (a[0] == "info")
        {
            var view = FindObjectsOfType<EFT.UI.DragAndDrop.ItemView>().First(v => v && v.isActiveAndEnabled && v.Item?.StringTemplateId == a[1]);
            ItemUiContext.Instance.Inspect(view.ItemContext, null);
        }
        if (a[0] == "market") window.PricesPanelOnOnPriceClick(float.Parse(a[1]));
        Plugin.Logger.LogInfo($"[menu] flea on {SeasonFlea.On} closed {SeasonFlea.Closed} status {fair.Status} tax {now.communityItemTax}/{now.communityRequirementTax} level {now.minUserLevel} by category {now.RagfairMinUserLevelByCategory} offers {fair.MyOffersCount}/{fair.MaxOffersCount} text '{fair.GetRawStatusDescription()}'");
        if (window) Plugin.Logger.LogInfo($"[menu] offer rows {string.Join(",", window._requirementViews.Select(r => $"{r.CurrencyType}:{r.gameObject.activeSelf}:{r._quantity}"))} {window._estimatedRequirementsPrice.text} fee '{window._taxPrice.text}' can add {window._addOfferButton.Interactable}");
    }

    private static string PathOf(Transform at)
    {
        string path = at.name;
        for (int i = 0; i < 4 && at.parent; i++) path = (at = at.parent).name + "/" + path;
        return path;
    }
}
#endif
