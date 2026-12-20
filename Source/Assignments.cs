using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace IdeoligionPlanner;

internal static class Assignments
{
    private sealed record Preparation(Game Game, GameInitData Setup, Choices Choices);

    private sealed class Choices
    {
        public Dictionary<string, Queue<Ideo>> Starts = new();
        public readonly HashSet<Ideo> Assigned = new();
        public Ideo Player;
        public Dictionary<string, List<Ideo>> Pools = new();

        private List<string> types;
        private List<List<Ideo>> references;

        public void RemoveFromPools(Ideo ideo)
        {
            foreach (var (type, pool) in Pools.ToArray())
            {
                pool?.RemoveAll(i => i == ideo);
                if (pool is not { Count: > 0 }) Pools.Remove(type);
            }
        }

        public void ExposePools(IdeoManager manager)
        {
            // The pool always holds references. Each target has exactly one deep owner:
            // vanilla's manager once registered, otherwise this optional part of the save.
            List<Ideo> dormant = null;
            if (Scribe.mode == LoadSaveMode.Saving)
                dormant = Pools.Values.SelectMany(pool => pool).Except(manager.IdeosListForReading).ToList();

            // Scribe keeps these objects in its load directory until references resolve.
            Scribe_Collections.Look(ref dormant, "dormant", LookMode.Deep);
            Scribe_Collections.Look(ref Pools, "pools", LookMode.Value, LookMode.Reference,
                ref types, ref references);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                Pools ??= new();
                RemoveFromPools(null);
            }
        }
    }

    private static readonly ConditionalWeakTable<List<FactionDef>, Preparation> Pending = new();
    private static readonly ConditionalWeakTable<IdeoManager, Choices> Worlds = new();
    private static readonly AccessTools.FieldRef<IdeoManager, List<Ideo>> QueuedForRemoval =
        AccessTools.FieldRefAccess<IdeoManager, List<Ideo>>("toRemove");

    internal static void Prepare(List<FactionDef> factions, Plan plan, Dictionary<string, Ideo> ready)
    {
        Clear(factions);
        if (ready.Count == 0 || Find.GameInitData == null) return;

        Ideo Resolve(string key) => !string.IsNullOrEmpty(key) && ready.TryGetValue(key, out var i) ? i : null;

        // Layers can generate out of roster order. Occurrence order *within* a type is
        // stable, including null entries where vanilla should make the choice.
        var choices = new Choices {
            Player = Resolve(plan.Player),
            Starts = plan.Slots.GroupBy(s => s.Type)
                .ToDictionary(g => g.Key, g => new Queue<Ideo>(g.Select(s => Resolve(s.Key))))
        };
        foreach (var (type, keys) in plan.Pools)
        {
            var pool = keys.Select(Resolve).Where(i => i != null).Distinct().ToList();
            if (pool.Count != 0) choices.Pools.Add(type, pool);
        }
        Pending.Add(factions, new Preparation(Current.Game, Find.GameInitData, choices));
    }

    internal static void Clear(List<FactionDef> factions) => Pending.Remove(factions);

    private static Choices CurrentChoices =>
        Find.World?.ideoManager is { } manager && Worlds.TryGetValue(manager, out var choices) ? choices : null;

    internal static Ideo Suggested() => CurrentChoices?.Player;

    internal static bool HasPlan => CurrentChoices is { } choices &&
        (choices.Player != null || choices.Assigned.Count != 0 || choices.Pools.Count != 0);

    internal static void Disable()
    {
        if (Find.World?.ideoManager is { } manager) Worlds.Remove(manager);
    }

    private static Ideo Future(Choices choices, IdeoManager manager, FactionDef def, IdeoGenerationParms parms)
    {
        // IdeoManagerTick removes queued ideos without rechecking for new users.
        var retiring = QueuedForRemoval(manager);
        bool Allowed(Ideo i) => !retiring.Contains(i) && Rules.Allows(i, def, parms);

        if (choices.Pools.TryGetValue(def.defName, out var pool) &&
            pool.Where(Allowed).TryRandomElement(out var selected)) return selected;
        if (manager.IdeosListForReading.Where(Allowed).TryRandomElement(out var fallback)) return fallback;

        // The default chooser may reuse a fluid player faith or a queued-for-removal
        // object. Here reuse has already failed, so call the generator directly.
        return IdeoGenerator.GenerateIdeo(parms);
    }

    // Harmony treats a method named Prepare on a patch class as a patch-time callback.
    [HarmonyPatch]
    private static class Patches
    {
        [HarmonyPrefix, HarmonyPatch(typeof(FactionGenerator), nameof(FactionGenerator.GenerateFactionsIntoWorldLayer))]
        private static void BeginGeneration(List<FactionDef> factions)
        {
            var world = Current.CreatingWorld;
            if (factions == null || world == null || world != Find.World || world.info.factions != factions ||
                Current.ProgramState != ProgramState.Entry || Scribe.mode != LoadSaveMode.Inactive ||
                !Pending.TryGetValue(factions, out var pending) ||
                pending.Game != Current.Game || pending.Setup != Find.GameInitData) return;

            // Claim once, even if the only choices are a suggestion or a future pool.
            if (Pending.Remove(factions) && ModsConfig.IdeologyActive && !world.ideoManager.classicMode)
                Worlds.Add(world.ideoManager, pending.Choices);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(FactionIdeosTracker), nameof(FactionIdeosTracker.ChooseOrGenerateIdeo))]
        private static bool Choose(FactionIdeosTracker __instance, Faction ___faction, IdeoGenerationParms parms)
        {
            var world = Find.World;
            if (Scribe.mode != LoadSaveMode.Inactive || !ModsConfig.IdeologyActive ||
                world?.ideoManager is not { } manager || manager.classicMode ||
                !Worlds.TryGetValue(manager, out var choices) ||
                ___faction?.def is not { humanlikeFaction: true, isPlayer: false, fixedIdeo: false } def ||
                parms.fixedIdeo || parms.forceNoExpansionIdeo || parms.forNewFluidIdeo || parms.classicExtra ||
                __instance.PrimaryIdeo != null || world.factionManager.AllFactionsListForReading.Contains(___faction))
                return true;

            Ideo selected;
            if (Current.CreatingWorld != null)
            {
                if (world != Current.CreatingWorld || Current.ProgramState != ProgramState.Entry ||
                    !Rules.Eligible(def) ||
                    !choices.Starts.TryGetValue(def.defName, out var queue) || !queue.TryDequeue(out selected) ||
                    selected == null || Rules.Block(selected, def) != null) return true;
            }
            else
            {
                // Quest factions aren't marked temporary until after their leader is generated.
                // Only choose for the new tracker; quests can still set individual pawn beliefs.
                if (Current.ProgramState != ProgramState.Playing || choices.Pools.Count == 0 ||
                    def.hiddenIdeo || parms.hidden || parms.requiredPreceptsOnly || def.requiredPreceptsOnly)
                    return true;
                selected = Future(choices, manager, def, parms);
                if (selected == null) return true;
            }

            if (!manager.IdeosListForReading.Contains(selected) && !manager.Add(selected)) return true;
            if (Current.CreatingWorld != null) choices.Assigned.Add(selected);
            __instance.RemoveAll();
            __instance.SetPrimary(selected);
            return false;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(IdeoManager), nameof(IdeoManager.Notify_GameStarted))]
        private static void EndSetup(IdeoManager __instance)
        {
            if (!Worlds.TryGetValue(__instance, out var choices)) return;
            choices.Starts.Clear();
            choices.Assigned.Clear();
            choices.Player = null;
            if (choices.Pools.Count == 0) Worlds.Remove(__instance);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(IdeoManager), "CanRemoveIdeo")]
        private static void KeepPoolMember(IdeoManager __instance, Ideo ideo, ref bool __result)
        {
            if (__result && Scribe.mode == LoadSaveMode.Inactive &&
                Current.ProgramState == ProgramState.Playing && !__instance.classicMode &&
                Worlds.TryGetValue(__instance, out var choices) && choices.Pools.Values.Any(pool => pool.Contains(ideo)))
                __result = false;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(IdeoManager), nameof(IdeoManager.Remove))]
        private static void ForgetRemoved(IdeoManager __instance, Ideo ideo, bool __result)
        {
            // Let vanilla clean up or replace starting ideos. A removed object must never
            // become a dormant preset again just because it is no longer in the manager.
            if (!__result || !Worlds.TryGetValue(__instance, out var choices)) return;
            // Going Back from the review page unassigns a player-only suggestion.
            // Keep the draft available for another review and any pending pool.
            if (Current.ProgramState == ProgramState.Entry && choices.Player == ideo &&
                !choices.Assigned.Contains(ideo)) return;
            if (choices.Player == ideo) choices.Player = null;
            choices.Assigned.Remove(ideo);
            choices.RemoveFromPools(ideo);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(IdeoManager), nameof(IdeoManager.ExposeData))]
        private static void Expose(IdeoManager __instance)
        {
            bool loading = Scribe.mode == LoadSaveMode.LoadingVars;
            if (loading) Worlds.Remove(__instance);
            if (!ModsConfig.IdeologyActive || __instance.classicMode) return;
            if (!Worlds.TryGetValue(__instance, out var choices) && !loading) return;
            if (Scribe.mode == LoadSaveMode.Saving && choices.Pools.Count == 0) return;
            if (!Scribe.EnterNode("ideoligionPlanner")) return;
            try
            {
                if (loading)
                {
                    choices = new Choices();
                    Worlds.Add(__instance, choices);
                }
                choices.ExposePools(__instance);
                if (Scribe.mode == LoadSaveMode.PostLoadInit && choices.Pools.Count == 0)
                    Worlds.Remove(__instance);
            }
            finally { Scribe.ExitNode(); }
        }
    }
}
