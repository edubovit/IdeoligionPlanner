using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace IdeoligionPlanner;

public sealed class PlannerMod : Mod
{
    public PlannerMod(ModContentPack content) : base(content)
    {
        if (ModsConfig.IdeologyActive)
            new Harmony(content.PackageId).PatchAll(typeof(PlannerMod).Assembly);
    }
}

[HarmonyPatch]
internal static class Integration
{
    private sealed record Setup(Plan Plan, Dictionary<string, (long, long)> Files);
    private static readonly ConditionalWeakTable<List<FactionDef>, Setup> Setups = new();

    [HarmonyPrefix, HarmonyPatch(typeof(OptionListingUtility), nameof(OptionListingUtility.DrawOptionListing))]
    private static void Menu(List<ListableOption> optList)
    {
        if (Current.ProgramState != ProgramState.Entry) return;
        int index = optList.FindIndex(o => o.label == "NewColony".Translate().ToString());
        if (index >= 0 && !optList.Any(o => o.label == "Ideoligions"))
            optList.Insert(index + 1, new ListableOption("Ideoligions", () =>
                Ui.Try(() => Find.WindowStack.Add(new Planner()))));
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Page_CreateWorldParams), nameof(Page_CreateWorldParams.DoWindowContents))]
    private static void WorldButton(Rect rect, List<FactionDef> ___factions)
    {
        if (TutorSystem.TutorialMode || Find.GameInitData == null) return;
        var plan = CurrentPlan(___factions);
        string title = plan == null ? "Ideoligions..." : "Ideoligions: " + (plan.Name ?? "Custom");
        var button = new Rect(rect.xMax - 275, rect.y, 275, 34);
        if (Widgets.ButtonText(button, title.Truncate(255)))
            Ui.Try(() => Find.WindowStack.Add(new Planner(___factions)));
        TooltipHandler.TipRegion(button, "Assign each faction’s ideoligion before generating the world.");
    }

    internal static Plan CurrentPlan(List<FactionDef> roster) =>
        Setups.TryGetValue(roster, out var state) ? state.Plan : null;

    private static (long, long) Stamp(string key)
    {
        var file = new FileInfo(Storage.PresetPath(key));
        return file.Exists ? (file.Length, file.LastWriteTimeUtc.Ticks) : (-1, -1);
    }

    internal static void Apply(List<FactionDef> roster, Plan plan)
    {
        var files = plan.Keys.Where(k => !plan.Drafts.ContainsKey(k)).ToDictionary(k => k, Stamp);
        Setups.Remove(roster);
        Setups.Add(roster, new Setup(plan, files));
        Assignments.Clear(roster);
    }

    // Removing the first of two identical rows must not move its choice onto the second.
    [HarmonyPostfix, HarmonyPatch(typeof(WorldFactionsUIUtility), nameof(WorldFactionsUIUtility.DoRow))]
    private static void Removed(bool __result, List<FactionDef> factions, FactionDef factionDef, int index)
    {
        if (!__result || !Rules.Eligible(factionDef) || CurrentPlan(factions) is not Plan plan) return;
        int row = factions.Take(index).Count(Rules.Eligible);
        if (row < plan.Slots.Count && plan.Slots[row].Type == factionDef.defName)
            plan.Slots.RemoveAt(row);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(Page_CreateWorldParams), "CanDoNext")]
    private static bool Generate(List<FactionDef> ___factions, ref bool __result)
    {
        if (!Setups.TryGetValue(___factions, out _) || TutorSystem.TutorialMode) return true;
        __result = false;
        try
        {
            PrepareGeneration(___factions, Current.Game);
            return true;
        }
        catch (Exception ex)
        {
            Assignments.Clear(___factions);
            Ui.Note("Review the lineup in Ideoligions before generating:\n\n" + ex.Message);
            return false;
        }
    }

    internal static void PrepareGeneration(List<FactionDef> roster, Game game)
    {
        Assignments.Clear(roster);
        if (!Setups.TryGetValue(roster, out var setup)) return;
        var plan = setup.Plan.Matched(roster);
        if (plan.Slots.Any(s => s.Key == null)) throw new InvalidDataException("A new faction has no assignment.");
        if (!plan.Keys.Any()) return;
        foreach (var key in plan.Keys.Where(k => !plan.Drafts.ContainsKey(k)))
            if (!setup.Files.TryGetValue(key, out var stamp) || Stamp(key) != stamp)
                throw new InvalidDataException($"Preset changed or removed: {key}.rid");
        var ready = Storage.LoadReady(plan, game);
        plan.Review(ready, Plan.PlayerType(game.Scenario), out var errors, out _);
        if (errors.Count != 0) throw new InvalidDataException(string.Join("\n", errors));
        Assignments.Prepare(roster, plan, ready);
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Page_ChooseIdeoPreset), nameof(Page_ChooseIdeoPreset.DoWindowContents))]
    private static void SuggestionButton(Page_ChooseIdeoPreset __instance, Rect inRect)
    {
        if (TutorSystem.TutorialMode || Assignments.Suggested() is not Ideo i) return;
        var button = new Rect(inRect.center.x - 173, inRect.yMax - 38, 346, 38);
        if (Widgets.ButtonText(button, ("Review lineup: " + i.name).Truncate(325)))
            ReviewPlayer(__instance, i);
        TooltipHandler.TipRegion(button, "Review the lineup suggestion in the normal editor. Choose another option on this page to ignore it.");
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Page_ChooseIdeoPreset), nameof(Page_ChooseIdeoPreset.PostOpen))]
    private static void BackFromReview(Page_ChooseIdeoPreset __instance)
    {
        // DoPreset relies on the existing back link. Don't send the player back
        // into a discarded lineup review after they choose a different preset.
        if (__instance.next?.prev is Page_ConfigureIdeo previous && previous.prev == __instance &&
            Assignments.HasPlan)
            __instance.next.prev = __instance;
    }

    internal static void ReviewPlayer(Page_ChooseIdeoPreset page, Ideo i)
    {
        var manager = Find.IdeoManager;
        manager.classicMode = false;
        foreach (var old in manager.IdeosListForReading) old.initialPlayerIdeo = false;
        if (!manager.IdeosListForReading.Contains(i)) manager.Add(i);
        Faction.OfPlayer.ideos.SetPrimary(i);
        IdeoUIUtility.SetSelected(i);
        Page_ConfigureIdeo editor = i.Fluid ? new Page_ConfigureFluidIdeo() : new Page_ConfigureIdeo();
        editor.prev = page;
        editor.next = page.next;
        page.next.prev = editor;
        Find.WindowStack.Add(editor);
        page.Close();
    }

    [HarmonyPrefix, HarmonyPatch(typeof(Page_ChooseIdeoPreset), "DoNext")]
    private static bool Classic(Page_ChooseIdeoPreset __instance)
    {
        if (!Assignments.HasPlan || Traverse.Create(__instance).Field("presetSelection").GetValue()?.ToString() != "Classic")
            return true;
        Ui.Confirm("Playing with the Ideology system inactive replaces every assigned faith and disables future pools for this world. Continue?",
            () => {
                Assignments.Disable();
                Traverse.Create(__instance).Method("DoNext").GetValue();
            }, true);
        return false;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Dialog_IdeoList_Load), MethodType.Constructor,
        new[] { typeof(Action<Ideo>), typeof(List<Faction>), typeof(bool) })]
    private static void FixedOnly(Dialog_IdeoList_Load __instance, ref Action<Ideo> ___ideoReturner)
    {
        if (Current.ProgramState != ProgramState.Entry || __instance.npcFactions is not { Count: > 0 } || !Assignments.HasPlan) return;
        var callback = ___ideoReturner;
        ___ideoReturner = i => {
            if (!i.Fluid) { callback(i); return; }
            Ui.Confirm("NPCs use fixed ideoligions. Load a fixed copy and keep the original file fluid?", () => {
                i.Fluid = false;
                i.development = null;
                callback(i);
            });
        };
    }
}
