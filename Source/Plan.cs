using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace IdeoligionPlanner;

internal sealed class Slot
{
    public string Type;
    // null: awaiting review; empty: explicitly use the game's selection.
    public string Key;
    public FactionDef Def => DefDatabase<FactionDef>.GetNamedSilentFail(Type);
}

internal sealed class Plan
{
    public List<Slot> Slots = new();
    public Dictionary<string, List<string>> Pools = new();
    public string Player;
    public string Name;
    public Dictionary<string, byte[]> Drafts = new();

    public IEnumerable<string> Keys => Slots.Select(s => s.Key)
        .Concat(Pools.Values.SelectMany(p => p)).Append(Player)
        .Where(k => !string.IsNullOrEmpty(k)).Distinct();

    public static List<FactionDef> Defaults()
    {
        var page = new Page_CreateWorldParams();
        page.Reset();
        return Traverse.Create(page).Field<List<FactionDef>>("factions").Value;
    }

    public static FactionDef PlayerType(Scenario scenario)
    {
        var part = scenario?.AllParts.OfType<ScenPart_PlayerFaction>().FirstOrDefault();
        return part == null ? FactionDefOf.PlayerColony : Traverse.Create(part).Field<FactionDef>("factionDef").Value;
    }

    // Match by occurrence within each type. The list also contains non-human factions.
    public Plan Matched(IEnumerable<FactionDef> roster)
    {
        var queues = Slots.GroupBy(s => s.Type).ToDictionary(g => g.Key, g => new Queue<Slot>(g));
        var copy = new Plan {
            Name = Name, Player = Player, Drafts = new(Drafts),
            Pools = Pools.ToDictionary(pair => pair.Key, pair => pair.Value.ToList())
        };
        foreach (var f in roster.Where(Rules.Eligible))
        {
            string key = queues.TryGetValue(f.defName, out var queue) && queue.TryDequeue(out var old) ? old.Key : null;
            copy.Slots.Add(new Slot { Type = f.defName, Key = key });
        }
        return copy;
    }

    public static bool Required(FactionDef f, Scenario scenario) =>
        scenario != null && scenario.AllParts.Any(p => p?.def?.preventRemovalOfFaction == f);

    public List<FactionDef> Restore(List<FactionDef> current, Scenario scenario, out List<string> notes)
    {
        notes = new();
        var roster = current.Where(f => !Rules.Eligible(f)).ToList();
        // Never omit an implicit faction or a faction protected by this scenario.
        foreach (var f in current.Where(Rules.Eligible).Distinct())
            if (!f.displayInFactionSelection || Required(f, scenario))
                roster.AddRange(current.Where(c => c == f));

        var reserved = roster.Where(Rules.Eligible).ToList();
        var ordered = new List<FactionDef>();
        foreach (var slot in Slots)
        {
            var f = slot.Def;
            if (f != null && reserved.Remove(f))
            {
                ordered.Add(f);
                continue;
            }
            if (f == null || !Rules.Eligible(f) || !f.displayInFactionSelection ||
                roster.Count(d => d == f) >= f.maxConfigurableAtWorldCreation ||
                (!f.hidden && roster.Count(d => !d.hidden) >= 12))
            {
                notes.Add($"Unavailable or over the limit: {slot.Type}");
                continue;
            }
            roster.Add(f);
            ordered.Add(f);
        }
        foreach (var kept in reserved)
            notes.Add($"Kept required faction: {kept.LabelCap}");
        ordered.AddRange(reserved);
        ordered.AddRange(current.Where(f => !Rules.Eligible(f)));
        return ordered;
    }

    public string[] Users(string key)
    {
        if (string.IsNullOrEmpty(key)) return Array.Empty<string>();
        var uses = Slots.Where(s => s.Key == key).Select(Label).ToList();
        if (Player == key) uses.Add("Your colony");
        foreach (var pair in Pools.Where(p => p.Value.Contains(key)))
            uses.Add("Future: " + (DefDatabase<FactionDef>.GetNamedSilentFail(pair.Key)?.label ?? pair.Key));
        return uses.ToArray();
    }

    public string Label(Slot slot)
    {
        string label = slot.Def?.LabelCap.ToString() ?? slot.Type;
        if (Slots.Count(s => s.Type == slot.Type) > 1)
            label += " #" + (1 + Slots.TakeWhile(s => s != slot).Count(s => s.Type == slot.Type));
        return label;
    }

    public void FillGaps(Dictionary<string, Ideo> presets)
    {
        var candidates = presets.Where(p => !p.Value.Fluid).OrderBy(p => p.Key).ToList();
        foreach (var s in Slots.Where(s => s.Key == null && s.Def != null))
        {
            // Some eligible starting factions, notably Salvagers, are excluded
            // from automatic quest reuse. They can still take a compatible preset.
            var candidatesForType = candidates.Where(p => !p.Key.StartsWith(':') && Rules.Block(p.Value, s.Def) == null &&
                Rules.Warning(p.Value, s.Def) == null);
            s.Key = candidatesForType.OrderBy(p => Slots.Count(other => other.Key == p.Key)).FirstOrDefault().Key;
        }
    }

    public void Review(Dictionary<string, Ideo> ready, FactionDef player,
        out List<string> errors, out List<string> warnings)
    {
        errors = new();
        warnings = new();
        foreach (var key in Keys.Where(k => !ready.ContainsKey(k)))
            errors.Add("Missing or unreadable preset: " + key + " (" + string.Join(", ", Users(key)) + ")");
        foreach (var s in Slots)
        {
            if (s.Def == null) errors.Add("Missing faction: " + s.Type);
            else if (s.Key == null) warnings.Add(Label(s) + ": unassigned; will use vanilla.");
            else if (ready.TryGetValue(s.Key, out var i))
            {
                string block = Rules.Block(i, s.Def);
                if (block != null) errors.Add(Label(s) + ": " + block);
                else if (Rules.Warning(i, s.Def) is string w) warnings.Add(Label(s) + ": " + w);
            }
        }
        if (Player != null && ready.TryGetValue(Player, out var chosen) && Rules.Block(chosen, player) is string why)
            errors.Add("Your colony: " + why);
        foreach (var pair in Pools)
        {
            var f = DefDatabase<FactionDef>.GetNamedSilentFail(pair.Key);
            if (f == null) { errors.Add("Unknown pool: " + pair.Key); continue; }
            foreach (string key in pair.Value)
                if (ready.TryGetValue(key, out var i))
                {
                    if (!Rules.Allows(i, f, Rules.Parameters(f)))
                        errors.Add($"Future {f.label} / {i.name}: " +
                            (Rules.Block(i, f) ?? Rules.Warning(i, f) ?? "Incompatible preset."));
                    else if (f == FactionDefOf.OutlanderRefugee &&
                        i.PreceptsListForReading.Any(p => p.def.proselytizes || p.def.approvesOfCharity))
                        warnings.Add($"Future {f.label}: hospitality quests skip {i.name} because of its charity or proselytizing precepts.");
                }
        }
    }

    public XElement Xml()
    {
        var root = new XElement("lineup", new XAttribute("version", 1));
        if (Player != null) root.SetAttributeValue("player", Player);
        foreach (var slot in Slots)
        {
            var row = new XElement("faction", new XAttribute("type", slot.Type));
            row.SetAttributeValue("preset", slot.Key);
            root.Add(row);
        }
        foreach (var pool in Pools.Where(p => p.Value.Count > 0))
            root.Add(new XElement("pool", new XAttribute("type", pool.Key),
                pool.Value.Select(k => new XElement("preset", k))));
        foreach (var key in Keys.Where(Drafts.ContainsKey))
            root.Add(new XElement("draft", new XAttribute("key", key), Convert.ToBase64String(Drafts[key])));
        return root;
    }

    public static Plan Read(string name)
    {
        var root = XElement.Load(Storage.LineupPath(name));
        if (root.Name != "lineup" || (string)root.Attribute("version") != "1")
            throw new InvalidDataException("Unrecognised lineup version.");
        var plan = new Plan { Name = name, Player = (string)root.Attribute("player") };
        foreach (var row in root.Elements("faction"))
            plan.Slots.Add(new Slot { Type = TypeOf(row), Key = (string)row.Attribute("preset") });
        foreach (var pool in root.Elements("pool"))
            plan.Pools.Add(TypeOf(pool), pool.Elements("preset").Select(p => p.Value).Distinct().ToList());
        foreach (var draft in root.Elements("draft"))
        {
            var key = (string)draft.Attribute("key");
            if (string.IsNullOrEmpty(key)) throw new InvalidDataException("Draft has no key.");
            plan.Drafts.Add(key, Convert.FromBase64String(draft.Value));
        }
        foreach (string k in plan.Keys)
            if (!k.StartsWith(':')) Storage.CheckName(k);
        return plan;

        static string TypeOf(XElement e) => (string)e.Attribute("type") ??
            throw new InvalidDataException("Missing faction type.");
    }
}
