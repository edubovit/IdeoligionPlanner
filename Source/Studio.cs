using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace IdeoligionPlanner;

// Vanilla's editor asks Find for the owning faction, pawn names, precepts and
// world styles. Give it an isolated context only for the duration of a call.
internal sealed class Studio
{
    public readonly Game Game = new() {
        InitData = new GameInitData(), Scenario = ScenarioDefOf.Crashlanded.scenario,
        World = new World {
            factionManager = new FactionManager(), ideoManager = new IdeoManager(),
            worldPawns = new WorldPawns(), worldObjects = new WorldObjectsHolder(),
            UI = new WorldInterface()
        }
    };
    public Faction Owner { get; private set; }
    public Ideo Draft => Owner?.ideos.PrimaryIdeo;

    public Studio(FactionDef type = null)
    {
        using var entry = Enter();
        var player = Add(type?.isPlayer == true ? type : FactionDefOf.PlayerColony);
        Game.InitData.playerFaction = player;
        Owner = type == null || type.isPlayer ? player : Add(type);
    }

    private static Faction Add(FactionDef type)
    {
        var f = new Faction { def = type, Name = type.LabelCap, hidden = false };
        f.ideos = new FactionIdeosTracker(f);
        Find.FactionManager.Add(f);
        return f;
    }

    public void Set(Ideo i)
    {
        Game.World.ideoManager.IdeosListForReading.Clear();
        Game.World.ideoManager.Add(i);
        Owner.ideos.SetPrimary(i);
    }

    public void Randomize(bool fluid = false)
    {
        using var entry = Enter();
        var p = Rules.Parameters(Owner.def);
        p.forNewFluidIdeo = fluid && Owner.IsPlayer;
        var i = IdeoGenerator.GenerateIdeo(p);
        // GenerateIdeo can omit a style the same faction requires for reuse
        // (e.g. the Traders Guild's Techist style). Seed it on new drafts only.
        if (p.styles is { Count: > 0 } && p.styles.Any(s => !i.thingStyleCategories.Any(x => x.category == s)))
        {
            var styles = p.styles.Concat(i.thingStyleCategories.Select(x => x.category)).Distinct().Take(3).ToList();
            i.thingStyleCategories = styles.Select((s, n) => new ThingStyleCategoryWithPriority(s, 3 - n)).ToList();
            i.style.ResetStylesForThingDef();
            i.style.RecalculateAvailableStyleItems();
        }
        i.Fluid = p.forNewFluidIdeo;
        Set(i);
    }

    public Scope Enter() => new(Game);

    internal readonly struct Scope : IDisposable
    {
        private readonly Game original;
        private readonly bool dev;

        public Scope(Game game)
        {
            original = Current.Game;
            dev = IdeoUIUtility.devEditMode;
            Current.Game = game;
            IdeoUIUtility.devEditMode = false;
        }

        public void Dispose()
        {
            Current.Game = original;
            IdeoUIUtility.devEditMode = dev;
        }
    }
}

[HarmonyPatch]
internal static class EditorContext
{
    internal static Editor Open;

    // Subdialogs (memes, symbols, roles, float menus, etc.) run their own GUI passes.
    // Never leave a partial World installed between frames: Entry polls its renderer.
    // Waylith queues GUI.Window callbacks. The outer WindowOnGUI has already returned
    // when the content and its input handlers actually run.
    [HarmonyPrefix, HarmonyPatch(typeof(Window), "InnerWindowOnGUI")]
    private static void Enter(Window __instance, out Studio.Scope? __state)
    {
        __state = null;
        if (Open != null && __instance.ID >= Open.ID && Current.ProgramState == ProgramState.Entry && Open.IsOpen)
            __state = Open.Studio.Enter();
    }

    [HarmonyFinalizer, HarmonyPatch(typeof(Window), "InnerWindowOnGUI")]
    private static void Restore(Studio.Scope? __state) => __state?.Dispose();

    // The title already names the faction. Vanilla's in-game faction badge would
    // overlap the editor's randomise controls in a standalone window.
    [HarmonyPrefix, HarmonyPatch(typeof(IdeoUIUtility), "DoFactions")]
    private static bool DrawOwners(Ideo ideo) => Open == null || Open.Studio.Draft != ideo;

    // Vanilla skips hidden and player owners when enumerating NPC meme restrictions.
    [HarmonyPostfix, HarmonyPatch(typeof(Dialog_ChooseMemes), "CanUseMeme")]
    private static void Allowed(Ideo ___ideo, MemeDef meme, ref bool __result)
    {
        if (__result && Open != null && Open.Studio.Draft == ___ideo)
            __result = IdeoUtility.IsMemeAllowedFor(meme, Open.Studio.Owner.def);
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Dialog_ChooseMemes), "CanRemoveMeme")]
    private static void Required(Ideo ___ideo, MemeDef meme, ref AcceptanceReport __result)
    {
        if (Open == null || Open.Studio.Draft != ___ideo || !__result.Accepted) return;
        var f = Open.Studio.Owner.def;
        if (f.requiredMemes?.Contains(meme) == true || f.forcedMemes?.Contains(meme) == true)
            __result = $"Required by {f.label}.";
    }

    // Enter/Escape can be dispatched before any window is drawn. A meme dialog
    // may regenerate precepts there, and tooltips can evaluate deferred delegates.
    [HarmonyPatch]
    private static class OutsideDrawing
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(WindowStack), nameof(WindowStack.Notify_PressedAccept));
            yield return AccessTools.Method(typeof(WindowStack), nameof(WindowStack.Notify_PressedCancel));
            yield return AccessTools.Method(typeof(TooltipHandler), nameof(TooltipHandler.DoTooltipGUI));
        }

        private static void Prefix(out Studio.Scope? __state)
        {
            __state = null;
            if (Open != null && Open.IsOpen && Current.ProgramState == ProgramState.Entry)
                __state = Open.Studio.Enter();
        }

        private static void Finalizer(Studio.Scope? __state) => __state?.Dispose();
    }
}
