using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace IdeoligionPlanner;

internal sealed class Planner : Window
{
    private readonly List<FactionDef> source;
    private readonly Scenario scenario;
    private readonly FactionDef player;
    private readonly Library library = new();
    private List<FactionDef> roster;
    private Plan plan;
    private Browser browser;
    private Vector2 scroll, futureScroll;
    private bool lineup, future, hidden, dirty;
    private string choosing, status;

    public override Vector2 InitialSize => new(Mathf.Min(UI.screenWidth, 1180), Mathf.Min(UI.screenHeight, 860));

    public Planner(List<FactionDef> factions = null)
    {
        closeOnAccept = false;
        absorbInputAroundWindow = true;
        source = factions;
        scenario = source == null ? null : Find.Scenario;
        player = Plan.PlayerType(scenario);
        roster = source?.ToList() ?? Plan.Defaults();
        lineup = source != null;
        plan = (source == null ? new Plan() : Integration.CurrentPlan(source) ?? new Plan()).Matched(roster);
        Refresh();
    }

    private void Refresh()
    {
        library.Refresh(plan);
        browser = new Browser(library, plan);
        choosing = null;
    }

    private void Changed()
    {
        dirty = true;
        status = null;
    }

    private void Back()
    {
        if (choosing != null) { Refresh(); return; }
        if (dirty)
            Ui.Confirm("Discard changes to this setup? Files you explicitly saved will be kept.", () => Close(), true);
        else Close();
    }

    public override void OnCancelKeyPressed()
    {
        Back();
        Event.current.Use();
    }

    public override void DoWindowContents(Rect r)
    {
        Text.Font = GameFont.Small;
        float w = r.width;
        Ui.Line(new Rect(0, 0, w - 370, 38), choosing ?? "Ideoligion Planner", null, GameFont.Medium);
        if (choosing == null)
        {
            if (Tab(new Rect(w - 300, 0, 145, 36), "Library", !lineup)) lineup = false;
            if (Tab(new Rect(w - 145, 0, 145, 36), "Lineups", lineup)) lineup = true;
        }
        else if (Widgets.ButtonText(new Rect(w - 155, 0, 155, 36), "Back to lineup")) Refresh();
        Widgets.DrawLineHorizontal(0, 47, w);
        var body = new Rect(0, 60, w, r.height - 120);
        if (!lineup || choosing != null) browser.Draw(body);
        else DrawLineup(body);
        float y = r.height - 38;
        Widgets.DrawLineHorizontal(0, y - 11, w);
        if (Widgets.ButtonText(new Rect(0, y, 122, 38), choosing != null ? "Back" : source == null ? "Close" : "Cancel"))
            Back();
        Ui.Line(new Rect(140, y, w - 366, 38), status ?? (choosing != null ? "Choose a preset or design a new one." :
            (plan.Name ?? "Untitled lineup") + (dirty ? "  ·  Unsaved changes" : "")), Ui.Muted);
        if (source != null && choosing == null && Widgets.ButtonText(new Rect(w - 210, y, 210, 38), "Apply to world"))
            Ui.Try(Apply);
        if (source == null && choosing == null && lineup && Widgets.ButtonText(new Rect(w - 210, y, 210, 38), "Review lineup"))
            Ui.Try(() => {
                plan.Review(library.Ready, player, out var errors, out var warnings);
                Ui.Note(errors.Count + " errors, " + warnings.Count + " notes.\n\n" + string.Join("\n", errors.Concat(warnings)));
            });
    }

    private static bool Tab(Rect r, string label, bool active)
    {
        if (active) Widgets.DrawBoxSolid(r, new Color(0.2f, 0.37f, 0.43f));
        return Widgets.ButtonText(r, label, drawBackground: !active, overrideTextAnchor: TextAnchor.MiddleCenter);
    }

    private void DrawLineup(Rect r)
    {
        float w = r.width;
        float y = r.y;
        if (Tab(new Rect(0, y, 175, 34), "Starting factions", !future)) future = false;
        if (Tab(new Rect(182, y, 175, 34), "Future groups", future)) future = true;
        if (Widgets.ButtonText(new Rect(w - 397, y, 106, 34), "New..."))
            Ui.Confirm("Start a blank lineup using the current roster? This clears assignments and local edits.", () => {
                plan = new Plan().Matched(roster);
                Changed();
                Refresh();
            });
        if (Widgets.ButtonText(new Rect(w - 283, y, 137, 34), "Load lineup..."))
            Ui.Try(() => Find.WindowStack.Add(new LineupPicker(roster, scenario, Load)));
        if (Widgets.ButtonText(new Rect(w - 138, y, 138, 34), "Save lineup..."))
            Find.WindowStack.Add(new NameDialog("Save lineup", plan.Name ?? "", Save));
        y += 48;
        if (future)
        {
            Ui.Line(new Rect(0, y, w, 26), "Each new group draws from its compatible presets. Quest rules take priority.", Ui.Accent);
            Ui.Line(new Rect(0, y + 26, w, 26), plan.Pools.Values.Any(p => p.Count > 0)
                ? "No match: reuse a compatible fixed faith in this world, then let RimWorld generate one."
                : "No pools configured. Future factions will use RimWorld’s normal selection.", Ui.Muted);
            DrawFuture(new Rect(0, y + 65, w, r.yMax - y - 65));
            return;
        }

        int gaps = plan.Slots.Count(s => s.Key == null);
        int errors = plan.Keys.Count(k => !library.Ready.ContainsKey(k));
        Ui.Line(new Rect(0, y, w - 474, 34), $"{plan.Slots.Count} factions   ·   {gaps} unassigned   ·   {errors} missing",
            errors > 0 ? Ui.Bad : gaps > 0 ? Ui.Gold : Ui.Accent);
        if (Widgets.ButtonText(new Rect(w - 466, y, 136, 34), "Fill gaps"))
        {
            plan.FillGaps(library.Ready);
            Changed();
            status = "Filled compatible gaps. Review the assignments below.";
        }
        if (Widgets.ButtonText(new Rect(w - 322, y, 157, 34), "Vanilla for gaps"))
        {
            foreach (var s in plan.Slots.Where(s => s.Key == null)) s.Key = "";
            Changed();
        }
        if (Widgets.ButtonText(new Rect(w - 157, y, 157, 34), "Add faction..."))
            Ui.PickType(FactionGenerator.ConfigurableFactions.Where(f => Rules.Eligible(f) && f.displayInFactionSelection &&
                (f.hidden || roster.Count(d => !d.hidden) < 12) && roster.Count(d => d == f) < f.maxConfigurableAtWorldCreation),
                f => {
                    roster.Add(f);
                    plan.Slots.Add(new Slot { Type = f.defName });
                    Changed();
                });
        y += 44;
        var normal = plan.Slots.Where(s => s.Def.displayInFactionSelection).ToList();
        var special = plan.Slots.Where(s => !s.Def.displayInFactionSelection).ToList();
        int unresolved = special.Count(s => s.Key == null || s.Key.Length > 0 && !library.Ready.ContainsKey(s.Key));
        Widgets.CheckboxLabeled(new Rect(0, y, 325, 29), $"Show hidden factions ({special.Count})", ref hidden);
        if (!hidden && unresolved > 0)
            Ui.Line(new Rect(350, y, w - 350, 29), $"{unresolved} hidden assignments need review", Ui.Gold);
        else Ui.Line(new Rect(350, y, w - 350, 29), "Using the same preset shares one faith. Edit to split a branch.", Ui.Muted);
        y += 38;
        if (hidden) normal.AddRange(special);
        var list = new Rect(0, y, w, r.yMax - y);
        Ui.Scroll(list, ref scroll, normal.Count + 1, 68, (index, row) =>
        {
            if (index % 2 == 0) Widgets.DrawLightHighlight(row);
            if (index == 0) DrawSlot(row, null);
            else DrawSlot(row, normal[index - 1]);
        });
    }

    private void DrawSlot(Rect row, Slot slot)
    {
        bool own = slot == null;
        var f = own ? player : slot.Def;
        string key = own ? plan.Player : slot.Key;
        string title = own ? "Your colony" : plan.Label(slot);
        float y = row.y, w = row.width;
        if (f.FactionIcon != null)
        {
            GUI.color = f.DefaultColor;
            GUI.DrawTexture(new Rect(8, y + 15, 32, 32), f.FactionIcon);
            GUI.color = Color.white;
        }
        Ui.Line(new Rect(50, y + 5, 216, 28), title);
        Ui.Line(new Rect(50, y + 32, 216, 23), own ? "Optional suggestion" : !f.displayInFactionSelection ? "Hidden" : f.techLevel.ToString(),
            Ui.Muted, GameFont.Tiny);
        float x = w - 366;
        library.Ready.TryGetValue(key ?? "", out var i);
        string issue = i == null ? null : Rules.Block(i, f);
        string warning = i == null ? null : Rules.Warning(i, f);
        if (i != null) IdeoUIUtility.DoIdeoIcon(new Rect(270, y + 14, 33, 33), i);
        string label = i?.name ?? (own && key == null ? "Choose later" : key == null ? "Unassigned" :
            key.Length == 0 ? "Vanilla" : "Missing: " + key);
        Ui.Line(new Rect(315, y + 5, x - 327, 28), label,
            issue != null || i == null && !string.IsNullOrEmpty(key) ? Ui.Bad :
            !own && key == null || warning != null ? Ui.Gold : Ui.Accent);
        if (i != null)
        {
            string note = issue ?? warning ?? (plan.Drafts.ContainsKey(key) ? "Setup draft" : key + ".rid");
            int count = plan.Users(key).Length;
            if (count > 1) note = $"Shared ×{count}   ·   " + note;
            Ui.Line(new Rect(315, y + 32, x - 327, 23), note, Ui.Muted, GameFont.Tiny);
        }
        if (Widgets.ButtonText(new Rect(x, y + 14, 103, 36), "Choose..."))
            Choose(title, f, Set);
        if (i != null && Widgets.ButtonText(new Rect(x + 110, y + 14, 78, 36), "Edit"))
            Ui.Try(() => Find.WindowStack.Add(new Editor(f, plan, key, true, Set)));
        if (Widgets.ButtonText(new Rect(x + 195, y + 14, 104, 36), own ? "Clear" : "Vanilla"))
            Set(own ? null : "");
        if (!own && f.displayInFactionSelection && !Plan.Required(f, scenario) &&
            Widgets.ButtonText(new Rect(w - 48, y + 14, 41, 36), "−"))
            Ui.Confirm($"Remove {title} from the roster?", () => {
                int n = plan.Slots.TakeWhile(other => other != slot).Count();
                int index = roster.Select((def, pos) => (def, pos)).Where(t => Rules.Eligible(t.def)).ElementAt(n).pos;
                roster.RemoveAt(index);
                plan.Slots.Remove(slot);
                Changed();
            });

        void Set(string value)
        {
            if (own) plan.Player = value;
            else slot.Key = value;
            Changed();
            Refresh();
        }
    }

    private void DrawFuture(Rect rect)
    {
        var types = Rules.FutureTypes().Select(f => f.defName).Concat(plan.Pools.Keys).Distinct().ToList();
        var rows = new List<(string type, string key)>();
        foreach (string type in types)
        {
            rows.Add((type, null));
            if (plan.Pools.TryGetValue(type, out var keys))
                rows.AddRange(keys.Select(k => (type, k)));
        }
        Ui.Scroll(rect, ref futureScroll, rows.Count, 50, (n, row) =>
        {
            var (type, key) = rows[n];
            var f = DefDatabase<FactionDef>.GetNamedSilentFail(type);
            if (key == null)
            {
                Widgets.DrawLightHighlight(row);
                int count = plan.Pools.TryGetValue(type, out var pool) ? pool.Count : 0;
                Ui.Line(new Rect(12, row.y, row.width - 392, 46), f?.LabelCap.ToString() ?? ("Missing faction: " + type));
                Ui.Line(new Rect(row.width - 362, row.y, 186, 46), count == 1 ? "1 preset" : $"{count} presets", Ui.Muted);
                if (f != null && Widgets.ButtonText(new Rect(row.width - 164, row.y + 6, 156, 35), "Add preset..."))
                    Choose("Future: " + f.LabelCap, f, saved => {
                        if (!plan.Pools.TryGetValue(type, out var p)) plan.Pools[type] = p = new();
                        if (!p.Contains(saved)) p.Add(saved);
                        Changed();
                        Refresh();
                    }, true);
            }
            else
            {
                library.Ready.TryGetValue(key, out var i);
                if (i != null) IdeoUIUtility.DoIdeoIcon(new Rect(42, row.y + 9, 28, 28), i);
                bool ok = i != null && f != null && Rules.Allows(i, f, Rules.Parameters(f));
                Ui.Line(new Rect(85, row.y, row.width - 256, 46), i == null ? "Missing: " + key :
                    i.name + (ok ? "" : "   ·   Incompatible"), ok ? Ui.Accent : Ui.Bad);
                if (Widgets.ButtonText(new Rect(row.width - 126, row.y + 6, 118, 35), "Remove"))
                {
                    plan.Pools[type].Remove(key);
                    if (plan.Pools[type].Count == 0) plan.Pools.Remove(type);
                    Changed();
                }
            }
        });
    }

    private void Choose(string label, FactionDef f, Action<string> assign, bool pool = false)
    {
        choosing = "Choose  /  " + label;
        browser = new Browser(library, plan, f, assign, pool);
    }

    private void Load(Plan chosen, List<FactionDef> newRoster)
    {
        roster = newRoster;
        plan = chosen.Matched(roster);
        Refresh();
        dirty = source != null;
        status = "Loaded " + chosen.Name + ". Review assignments before applying.";
        future = false;
        scroll = Vector2.zero;
    }

    private void Save(string name)
    {
        bool exists = File.Exists(Storage.LineupPath(name));
        int count = plan.Keys.Count(plan.Drafts.ContainsKey);
        string notice = exists ? $"Replace the lineup “{name}”?\n\n" : "";
        if (count > 0) notice += (count == 1 ? "One local draft" : $"{count} local drafts") +
            " will be saved inside this lineup. Other entries follow the library.";
        if (notice.Length > 0) Ui.Confirm(notice, Commit, exists);
        else Commit();

        void Commit()
        {
            Storage.WritePlan(plan, name, exists);
            dirty = source != null;
            status = "Saved lineup: " + name;
        }
    }

    private void Apply()
    {
        plan.Review(library.Ready, player, out var errors, out var warnings);
        if (errors.Count != 0) { Ui.Note("Resolve these assignments first:\n\n" + string.Join("\n", errors)); return; }
        if (warnings.Count > 0) Ui.Confirm(string.Join("\n", warnings) + "\n\nApply this setup?", Commit);
        else Commit();

        void Commit()
        {
            foreach (var s in plan.Slots.Where(s => s.Key == null)) s.Key = "";
            source.Clear();
            source.AddRange(roster);
            Integration.Apply(source, plan);
            Close();
        }
    }
}

internal sealed class LineupPicker : Window
{
    private readonly List<FactionDef> roster;
    private readonly Scenario scenario;
    private readonly Action<Plan, List<FactionDef>> load;
    private readonly List<string> files = Storage.Lineups().ToList();
    private Vector2 scroll;

    public override Vector2 InitialSize => new(710, Mathf.Min(UI.screenHeight, 570));

    public LineupPicker(List<FactionDef> roster, Scenario scenario, Action<Plan, List<FactionDef>> load)
    {
        this.roster = roster;
        this.scenario = scenario;
        this.load = load;
        closeOnAccept = false;
        doCloseButton = absorbInputAroundWindow = true;
    }

    public override void DoWindowContents(Rect r)
    {
        Ui.Line(new Rect(0, 0, r.width, 40), "Load lineup", null, GameFont.Medium);
        Widgets.Label(new Rect(0, 46, r.width, 50), files.Count == 0 ? "No saved lineups yet." :
            "Apply matches the current factions by type and occurrence. Restore also changes the human roster. Both show a preview.");
        Ui.Scroll(new Rect(0, 103, r.width, r.height - 164), ref scroll, files.Count, 48, (n, row) =>
        {
            string file = files[n];
            Ui.Line(new Rect(0, row.y, row.width - 335, 40), file);
            if (Widgets.ButtonText(new Rect(row.width - 325, row.y, 99, 38), "Apply...")) Ui.Try(() => Preview(file, false));
            if (Widgets.ButtonText(new Rect(row.width - 218, row.y, 110, 38), "Restore...")) Ui.Try(() => Preview(file, true));
            if (Widgets.ButtonText(new Rect(row.width - 100, row.y, 100, 38), "Delete..."))
                Ui.Confirm($"Delete lineup “{file}”? Library files are kept.", () =>
                {
                    File.Delete(Storage.LineupPath(file));
                    files.Remove(file);
                }, true);
        });
    }

    private void Preview(string file, bool restore)
    {
        var line = Plan.Read(file);
        var notes = new List<string>();
        var target = restore ? line.Restore(roster, scenario, out notes) : roster.ToList();
        var proposed = line.Matched(target);
        if (!restore)
            foreach (var group in line.Slots.GroupBy(s => s.Type))
            {
                int skipped = group.Count() - proposed.Slots.Count(s => s.Type == group.Key);
                if (skipped > 0) notes.Add($"Unmatched: {group.Key} ×{skipped}");
            }
        foreach (var s in proposed.Slots)
        {
            string state = s.Key == null ? "unassigned" : s.Key.Length == 0 ? "vanilla" :
                line.Drafts.ContainsKey(s.Key) ? "local draft" :
                File.Exists(Storage.PresetPath(s.Key)) ? s.Key : "missing: " + s.Key;
            notes.Add($"{proposed.Label(s)}: {state}");
        }
        string summary = (restore ? "Restore roster" : "Apply to current roster") + " — " + file +
            "\n\n" + string.Join("\n", notes) + "\n\nThis replaces the current working lineup, including local edits.";
        Ui.Confirm(summary, () => { load(line, target); Close(); });
    }
}
