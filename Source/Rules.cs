using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace IdeoligionPlanner;

internal static class Rules
{
    private static string Label(Def d) => string.IsNullOrEmpty(d?.label) ? d?.defName ?? "missing definition" : d.label;

    private static string Describe(Precept p) => p switch
    {
        Precept_Apparel a => $"{Label(a.apparelDef)}: {Label(p.def)}",
        Precept_Weapon w => $"{Label(w.noble)} noble / {Label(w.despised)} despised",
        Precept_ThingDef t => Label(t.ThingDef),
        Precept_Ritual or Precept_Role => string.IsNullOrEmpty(p.Label) ? Label(p.def) : p.Label,
        _ => $"{Label(p.def.issue)}: {Label(p.def)}"
    };

    internal static string Invalid(Ideo i)
    {
        if (i == null) return "No ideoligion was loaded.";
        if (i.classicMode || i.createdFromNoExpansionGame) return "This preset has Ideology disabled.";
        if (i.solid) return "This ideoligion is locked to its faction.";
        if (i.hidden) return "A hidden ideoligion cannot be used as a preset.";
        if (string.IsNullOrWhiteSpace(i.name)) return "Give the ideoligion a name.";
        if (i.memes == null || i.memes.Any(m => m?.exclusionTags == null))
            return "A meme is missing. Check the required mods.";
        if (i.memes.Count(m => m.category == MemeCategory.Structure) != 1)
            return "Choose exactly one structure.";
        int count = i.memes.Count(m => m.category == MemeCategory.Normal);
        if (count == 0) return "Choose at least one meme besides the structure.";
        if (count > IdeoFoundation.MemeCountRangeAbsolute.max)
            return $"Choose at most {IdeoFoundation.MemeCountRangeAbsolute.max} memes besides the structure.";

        for (int a = 0; a < i.memes.Count; a++)
        {
            var first = i.memes[a];
            for (int b = 0; b < a; b++)
            {
                var second = i.memes[b];
                if (first == second) return $"Duplicate meme: {Label(first)}.";
                if (first.exclusionTags.Any(second.exclusionTags.Contains))
                    return $"Conflicting memes: {Label(first)} and {Label(second)}.";
            }
        }

        if (i.foundation?.def == null) return "The ideoligion's foundation is missing.";
        if (i.foundation is IdeoFoundation_Deity d && (d.DeitiesListForReading == null || d.DeitiesListForReading.Contains(null)))
            return "Deity data is missing.";
        if (i.culture == null) return "The culture is missing.";
        if (i.style == null || i.thingStyleCategories == null || i.thingStyleCategories.Any(s => s?.category == null))
            return "Style data is missing. Check the required mods.";
        if (i.PreceptsListForReading is not { Count: > 0 }) return "The preset has no precepts.";
        foreach (var p in i.PreceptsListForReading)
            if (Damaged(p) is string problem) return problem;

        // The same three checks as Page_ConfigureIdeo.CanDoNext. Don't re-run the
        // generator's CanAdd on existing precepts: it checks for duplicates, too.
        var pair = i.FirstIncompatiblePreceptPair();
        if (pair.First != null)
            return $"Conflicting precepts: {Describe(pair.First)} and {Describe(pair.Second)}.";
        var missing = i.FirstRitualMissingTarget();
        if (missing != null)
            return $"The ritual “{Describe(missing.Item1)}” needs a target: {string.Join(" or ", missing.Item2)}.";
        var building = i.FirstConsumableBuildingMissingRitual();
        if (building != null) return $"Add a ritual that uses the {Describe(building)}.";
        return null;
    }

    // Check saved references before asking vanilla to dereference them. Some
    // rituals have only one kind of target filter; others have neither.
    internal static string Damaged(Precept p)
    {
        if (p?.def?.issue == null) return "A precept is missing. Check the required mods.";
        if (p.def.preceptClass?.IsInstanceOfType(p) != true) return $"Wrong precept type for {Label(p.def)}.";
        if (p is Precept_ThingDef { ThingDef: null }) return $"Missing item for {Label(p.def)}.";
        if (p is Precept_Building b && b.presenceDemand?.minExpectation == null)
            return $"Missing building requirements for {Describe(b)}.";
        if (p is Precept_Apparel a && a.apparelDef?.apparel == null) return "An apparel item is missing.";
        if (p is Precept_Weapon w && (w.noble == null || w.despised == null)) return "A weapon class is missing.";
        if (p is Precept_Xenotype { xenotype: null, customXenotype: null }) return "A preferred xenotype is missing.";
        if (p is Precept_Role role && role.apparelRequirements?.Any(req =>
                req?.requirement?.bodyPartGroupsMatchAny == null || req.anyMemeRequired?.Contains(null) == true ||
                !req.requirement.IsValid) == true)
            return $"Missing apparel for the {Describe(role)} role.";
        if (p is Precept_Ritual r)
        {
            if (r.sourcePattern == null || r.behavior?.def == null)
                return $"Missing ritual definition for “{Describe(r)}”.";
            if (r.obligationTriggers == null || r.obligationTriggers.Contains(null))
                return $"Missing trigger settings for “{Describe(r)}”.";
            var filter = r.obligationTargetFilter;
            if ((filter != null && (filter.def == null || filter.parent?.ideo == null)) ||
                (filter is RitualObligationTargetWorker_ConsumableBuilding &&
                    (filter.def.thingDefs == null || filter.def.thingDefs.Contains(null))) ||
                r.targetFilter is { def: null } ||
                (r.sourcePattern.ritualObligationTargetFilter != null && filter == null) ||
                (r.sourcePattern.ritualTargetFilter != null && r.targetFilter == null))
                return $"Missing target settings for “{Describe(r)}”.";
            if (r.outcomeEffect is { def: null } || (r.sourcePattern.ritualOutcomeEffect != null && r.outcomeEffect == null))
                return $"Missing outcome for “{Describe(r)}”.";
        }
        return null;
    }

    // Manual assignments follow Dialog_IdeoList_Load, not the stricter rules
    // for automatically choosing an existing ideoligion.
    internal static string Block(Ideo i, FactionDef f)
    {
        if (Invalid(i) is string problem) return problem;
        if (f == null) return "The faction type is missing.";
        if (!f.humanlikeFaction) return "This faction does not use ideoligions.";
        if (f.fixedIdeo) return "This faction has a fixed ideoligion.";
        if (f.isPlayer)
        {
            if (!i.Fluid) return null;
            if (i.memes.Count(m => m.category == MemeCategory.Normal) > IdeoFoundation.MemeCountRangeFluidAbsolute.max)
                return "A fluid ideoligion starts with just one meme besides its structure.";
            var high = i.memes.FirstOrDefault(m => !IdeoUtility.IsMemeAllowedForInitialFluidIdeo(m));
            return high == null ? null : $"A fluid ideoligion cannot start with the high-impact meme {Label(high)}.";
        }
        if (i.Fluid) return "Only your colony can start with a fluid ideoligion.";

        var problems = new List<string>();
        var required = f.requiredMemes?.Where(m => !i.HasMeme(m)).Select(Label).ToList();
        if (required is { Count: > 0 }) problems.Add("Required: " + string.Join(", ", required) + ".");
        var forbidden = i.memes.Where(m => !IdeoUtility.IsMemeAllowedFor(m, f)).Select(Label).ToList();
        if (forbidden.Count != 0) problems.Add("Not allowed: " + string.Join(", ", forbidden) + ".");
        return problems.Count == 0 ? null : string.Join(" ", problems);
    }

    private static bool Excluded(PreceptDef p, FactionDef f) =>
        f.disallowedPrecepts?.Contains(p) == true ||
        (f.classicIdeo && !p.classic && p.impact == PreceptImpact.High);

    internal static string Warning(Ideo i, FactionDef f)
    {
        if (f == null || f.isPlayer || Block(i, f) != null) return null;
        var reasons = new List<string>();
        if (f.allowedCultures != null && !f.allowedCultures.Contains(i.culture))
            reasons.Add($"Expected culture: {string.Join(" or ", f.allowedCultures.Select(Label))}. Preset: {Label(i.culture)}.");
        if (f.forcedMemes != null && !i.memes.Any(f.forcedMemes.Contains))
            reasons.Add("Expected a meme from: " + string.Join(", ", f.forcedMemes.Select(Label)) + ".");
        var style = f.styles?.FirstOrDefault(s => !i.thingStyleCategories.Any(c => c.category == s));
        if (style != null) reasons.Add($"Missing style: {Label(style)}.");
        var excluded = i.PreceptsListForReading.FirstOrDefault(p => Excluded(p.def, f));
        if (excluded != null) reasons.Add($"Normally excluded: {Describe(excluded)}.");
        var ritual = i.PreceptsListForReading.OfType<Precept_Ritual>().FirstOrDefault(r =>
            !RitualPatternDef.CanUseWithTechLevel(f.techLevel, r.minTechLevel, r.maxTechLevel));
        if (ritual != null)
        {
            string limit = f.techLevel < ritual.minTechLevel ? $"at least {ritual.minTechLevel}" : $"at most {ritual.maxTechLevel}";
            reasons.Add($"“{Describe(ritual)}” needs {limit} tech. Faction: {f.techLevel}.");
        }
        foreach (var role in i.PreceptsListForReading.OfType<Precept_Role>())
        {
            var req = role.apparelRequirements?.FirstOrDefault(r => !r.Compatible(i, f));
            if (req == null) continue;
            string item = req.requirement.groupLabel ?? Label(req.requirement.AllRequiredApparel().First());
            reasons.Add($"Incompatible apparel for {Describe(role)}: {item}.");
            break;
        }
        return reasons.Count == 0 ? null : string.Join(" ", reasons);
    }

    // FactionGenerator.CreateFactionAndAddToManager passes these same fields.
    // In particular, quest-specific exclusions are NOT part of these defaults.
    internal static IdeoGenerationParms Parameters(FactionDef f) => new(f,
        forcedMemes: f.forcedMemes, fixedIdeo: f.fixedIdeo, name: f.ideoName,
        styles: f.styles, deities: f.deityPresets, hidden: f.hiddenIdeo,
        description: f.ideoDescription, requiredPreceptsOnly: f.requiredPreceptsOnly);

    internal static bool Allows(Ideo i, FactionDef f, IdeoGenerationParms parms)
    {
        if (!Customizable(f) || f.hiddenIdeo || f.requiredPreceptsOnly ||
            parms.fixedIdeo || parms.hidden || parms.forceNoExpansionIdeo || parms.classicExtra ||
            parms.forNewFluidIdeo || parms.requiredPreceptsOnly ||
            (parms.forFaction != null && parms.forFaction != f)) return false;
        if (i == null || i.Fluid || Invalid(i) != null) return false;
        if (!ModsConfig.IdeologyActive || Find.World?.ideoManager?.classicMode == true) return false;
        if (i.PreceptsListForReading.Any(p => Excluded(p.def, f) || (parms.forceNoWeaponPreference && p is Precept_Weapon)))
            return false;

        // Quests can supply their own bans and omit the faction's usual styles
        // or forced memes. Keep both sets of constraints without editing either.
        if (!IdeoUtility.CanUseIdeo(f, i, parms)) return false;
        return (parms.styles == f.styles && parms.forcedMemes == f.forcedMemes) ||
            IdeoUtility.CanUseIdeo(f, i, Parameters(f));
    }

    private static bool Customizable(FactionDef f) =>
        f is { humanlikeFaction: true, isPlayer: false, fixedIdeo: false };

    internal static bool Eligible(FactionDef f) =>
        Customizable(f) && (f.maxConfigurableAtWorldCreation > 0 || f.requiredCountAtGameStart > 0);

    internal static IEnumerable<FactionDef> FutureTypes() =>
        DefDatabase<FactionDef>.AllDefs
            .Where(f => Customizable(f) && !f.hiddenIdeo && !f.requiredPreceptsOnly)
            .Where(f => (f.hidden && !Eligible(f)) || CanMakeWorkSite(f))
            .OrderBy(f => f.label).ThenBy(f => f.defName);

    // QuestNode_Root_WorkSite checks group makers, not canGenerateQuestSites,
    // when it creates a fresh faction rather than borrowing an existing one.
    private static bool CanMakeWorkSite(FactionDef f) =>
        f.pawnGroupMakers?.Any(g => g.kindDef == PawnGroupKindDefOf.Settlement) == true &&
        f.pawnGroupMakers.Any(g => g.kindDef == PawnGroupKindDefOf.Miners || g.kindDef == PawnGroupKindDefOf.Farmers ||
                                   g.kindDef == PawnGroupKindDefOf.Loggers || g.kindDef == PawnGroupKindDefOf.Hunters);
}
