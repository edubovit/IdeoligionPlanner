using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace IdeoligionPlanner;

internal sealed class Browser
{
    private readonly Library library;
    private readonly Plan plan;
    private readonly FactionDef target;
    private readonly Action<string> assign;
    private readonly bool pool;
    private readonly Dictionary<Ideo, string> reasons = new();
    private string selected;
    private string search = "";
    private bool showBlocked;
    private Vector2 listScroll, detailsScroll;
    private float detailsHeight;

    public Browser(Library library, Plan plan, FactionDef target = null, Action<string> assign = null, bool pool = false)
    {
        this.library = library;
        this.plan = plan;
        this.target = target;
        this.assign = assign;
        this.pool = pool;
        showBlocked = target == null;
    }

    private Dictionary<string, Ideo> Entries => target == null ? library.Presets : library.Ready;

    private string Reason(Ideo i)
    {
        if (reasons.TryGetValue(i, out var cached)) return cached;
        if (target == null) return reasons[i] = Rules.Invalid(i);
        string reason = Rules.Block(i, target);
        if (reason == null && pool && !Rules.Allows(i, target, Rules.Parameters(target)))
            reason = Rules.Warning(i, target) ?? "This preset cannot be used for future groups.";
        return reasons[i] = reason;
    }

    private void Select(string key)
    {
        if (key == selected) return;
        detailsScroll = Vector2.zero;
        detailsHeight = 0;
        selected = key;
    }

    public void Draw(Rect r)
    {
        float w = Mathf.Min(377, r.width - 716);
        float y = r.y;
        GUI.SetNextControlName("IPSearch");
        string query = Widgets.TextField(new Rect(0, y, w - 39, 32), search);
        if (query.Length == 0 && GUI.GetNameOfFocusedControl() != "IPSearch")
            Ui.Line(new Rect(8, y, w - 55, 32), "Search by name or meme", Ui.Muted);
        if (Widgets.ButtonText(new Rect(w - 34, y, 34, 32), "×")) query = "";
        if (query != search) { search = query; listScroll = Vector2.zero; }
        float top = y + 42;
        var choices = Entries.Where(p => Matches(p.Key, p.Value))
            .Select(p => (p.Key, Idea: p.Value, Problem: Reason(p.Value)))
            .OrderBy(p => p.Problem != null).ThenBy(p => p.Idea.name).ToList();
        foreach (var broken in library.Errors.Where(p => !Entries.ContainsKey(p.Key) && Matches(p.Key, null)))
            choices.Add((broken.Key, null, broken.Value));
        if (target != null)
        {
            int blocked = choices.Count(c => c.Problem != null);
            Widgets.CheckboxLabeled(new Rect(0, top, w, 26), $"Show incompatible ({blocked})", ref showBlocked);
            top += 34;
            if (!showBlocked) choices.RemoveAll(c => c.Problem != null);
        }
        if (choices.All(c => c.Key != selected)) Select(choices.FirstOrDefault().Key);
        var left = new Rect(0, top, w, r.yMax - top - 52);
        Widgets.DrawMenuSection(left);
        if (choices.Count == 0)
            Widgets.Label(left.ContractedBy(15), Entries.Count == 0
                ? "No presets yet. Choose New ideoligion, then pick a faction to load its rules."
                : "No matching presets. Try a different search or create a new ideoligion.");

        Ui.Scroll(left.ContractedBy(6), ref listScroll, choices.Count, 85, (index, row) =>
        {
            var (key, i, problem) = choices[index];
            Widgets.DrawOptionBackground(row, key == selected);
            if (i != null) IdeoUIUtility.DoIdeoIcon(new Rect(9, row.y + 9, 31, 31), i, false);
            Ui.Line(new Rect(50, row.y + 4, row.width - 58, 24), i?.name ?? key,
                problem != null ? Ui.Bad : key == selected ? Ui.Accent : Color.white);
            string note = i == null ? "Unreadable" : i.culture.LabelCap + (i.Fluid ? "  ·  Fluid" : "");
            if (target != null && plan.Drafts.ContainsKey(key)) note += "  ·  Local";
            if (plan.Users(key).Length > 0) note += "  ·  In use";
            Ui.Line(new Rect(50, row.y + 27, row.width - 58, 21), note, Ui.Muted, GameFont.Tiny);
            Ui.Line(new Rect(10, row.y + 49, row.width - 20, 23), problem ?? Memes(i), problem == null ? Ui.Muted : Ui.Bad);
            if (Widgets.ButtonInvisible(row)) Select(key);
        });

        float bottom = r.yMax - 38;
        if (Widgets.ButtonText(new Rect(0, bottom, w, 38), "New ideoligion..."))
            Edit(null);
        float x = w + 20;
        float width = r.width - x;
        if (selected == null)
        {
            Ui.Line(new Rect(x, y, width, 34), target == null ? "Your ideoligions" : "Choose for " + target.LabelCap,
                null, GameFont.Medium);
            Widgets.Label(new Rect(x, y + 55, width - 18, 180),
                "Design a new faith under the rules of a faction, or use your existing RimWorld .rid files. " +
                "The full preview appears here when you select one.");
            return;
        }
        var item = choices.First(c => c.Key == selected);
        var chosen = item.Idea;
        var users = plan.Users(selected);
        string filename = selected.StartsWith(':') ? "Setup draft" : selected + ".rid";
        Ui.Line(new Rect(x, y, width, 28), filename + (users.Length > 0 ? "   /   " + string.Join(", ", users) : ""), Ui.Accent);
        string warning = item.Problem ?? (target == null ? null : Rules.Warning(chosen, target));
        Ui.Line(new Rect(x, y + 29, width, 26), warning ?? (target == null
            ? "Choose Edit to pick a faction and open the vanilla editor." : "Compatible with " + target.LabelCap),
            item.Problem != null ? Ui.Bad : warning == null ? Ui.Muted : Ui.Gold);

        if (chosen != null)
        {
            using var entry = library.Studio.Enter();
            IdeoUIUtility.DoIdeoDetails(new Rect(x, y + 62, width, bottom - y - 70), chosen, ref detailsScroll,
                ref detailsHeight, allowLoad: false, allowSave: false);
        }
        else Widgets.Label(new Rect(x, y + 78, width, 90), item.Problem);

        if (target == null)
        {
            if (chosen != null)
            {
                if (Widgets.ButtonText(new Rect(x, bottom, 132, 38), "Edit...")) Edit(selected);
                if (Widgets.ButtonText(new Rect(x + 140, bottom, 132, 38), "Duplicate...")) Edit(selected, true);
            }
            if (Widgets.ButtonText(new Rect(r.xMax - 130, bottom, 130, 38), "Delete..."))
            {
                string file = selected;
                Ui.Confirm($"Delete {file}.rid from the RimWorld library? Lineups linked to it will show a missing preset. " +
                    "Existing colonies keep their copies.", () =>
                    {
                        File.Delete(Storage.PresetPath(file));
                        library.Refresh(plan);
                    }, true);
            }
        }
        else if (chosen != null)
        {
            bool fixedCopy = !target.isPlayer && chosen.Fluid;
            if (Widgets.ButtonText(new Rect(x, bottom, 174, 38), fixedCopy ? "Make fixed copy..." : "Edit a copy..."))
                Edit(selected, true, fixedCopy);
            if (plan.Drafts.ContainsKey(selected) && library.Presets.TryGetValue(selected, out var original) &&
                Widgets.ButtonText(new Rect(x + 182, bottom, 190, 38), "Revert to library..."))
            {
                string key = selected;
                if (Reason(original) is string failure) Ui.Note(failure);
                else Ui.Confirm($"Replace this local draft with {key}.rid for everyone using it in this setup?", () =>
                {
                    plan.Drafts.Remove(key);
                    assign(key);
                }, true);
            }
            if (Widgets.ButtonText(new Rect(r.xMax - 188, bottom, 188, 38), pool ? "Add to pool" : "Assign"))
            {
                string key = selected;
                if (fixedCopy) Edit(key, true, true);
                else if (item.Problem != null) Ui.Note(item.Problem);
                else if (warning != null) Ui.Confirm(warning + "\n\nUse this preset anyway?", () => assign(key));
                else assign(key);
            }
        }
    }

    private static string Memes(Ideo i) => string.Join(", ", i.memes.Select(m => m.label));

    private bool Matches(string key, Ideo i) => string.IsNullOrWhiteSpace(search) ||
        (key + " " + (i == null ? "" : i.name + " " + i.culture.label + " " + Memes(i)))
            .Contains(search.Trim(), StringComparison.OrdinalIgnoreCase);

    private void Edit(string key, bool duplicate = false, bool fixFluid = false)
    {
        if (target != null) Ui.Try(() => Open(target));
        else Ui.PickType(DefDatabase<FactionDef>.AllDefs.Where(f => f.isPlayer || Rules.Eligible(f))
            .Concat(Rules.FutureTypes()).Distinct(), Open);

        void Open(FactionDef type)
        {
            Find.WindowStack.Add(new Editor(type, plan, key, target != null, saved =>
            {
                library.Refresh(plan);
                search = "";
                Select(saved);
                if (target != null)
                {
                    if (!Entries.TryGetValue(saved, out var updated)) Ui.Note("The saved preset could not be loaded.");
                    else if (Reason(updated) is string failure) Ui.Note(failure);
                    else assign(saved);
                }
            }, duplicate, fixFluid));
        }
    }
}
