using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace IdeoligionPlanner;

internal static class Ui
{
    public static readonly Color Muted = new(0.72f, 0.79f, 0.85f);
    public static readonly Color Accent = new(0.58f, 0.86f, 0.91f);
    public static readonly Color Gold = new(1f, 0.81f, 0.46f);
    public static readonly Color Bad = new(1f, 0.55f, 0.49f);

    public static void Line(Rect rect, string text, Color? color = null, GameFont font = GameFont.Small)
    {
        if (string.IsNullOrEmpty(text)) return;
        var old = Text.Font;
        var anchor = Text.Anchor;
        var tint = GUI.color;
        Text.Font = font;
        Text.Anchor = TextAnchor.MiddleLeft;
        GUI.color = color ?? Color.white;
        string shortText = text.Truncate(rect.width);
        Widgets.Label(rect, shortText);
        if (text != shortText) TooltipHandler.TipRegion(rect, text);
        GUI.color = tint;
        Text.Anchor = anchor;
        Text.Font = old;
    }

    public static void Note(string message) => Find.WindowStack.Add(new Dialog_MessageBox(message));

    public static void Confirm(string text, Action action, bool destructive = false) =>
        Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(text, () => Try(action), destructive));

    public static void Try(Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            Log.Warning("[Ideoligion Planner] " + ex);
            Note("Ideoligion Planner\n\n" + ex.Message);
        }
    }

    public static void PickType(IEnumerable<FactionDef> defs, Action<FactionDef> select)
    {
        var options = defs.OrderByDescending(f => f.isPlayer).ThenBy(f => f.label).Select(f =>
            new FloatMenuOption((f.isPlayer ? "Player: " : "") + f.LabelCap,
                () => Try(() => select(f))) { tooltip = f.description }).ToList();
        if (options.Count == 0) Note("No more factions of this kind can be added.");
        else Find.WindowStack.Add(new FloatMenu(options));
    }

    public static void Scroll(Rect rect, ref Vector2 scroll, int rows, float rowHeight, Action<int, Rect> draw)
    {
        var view = new Rect(0, 0, rect.width - 18, rows * rowHeight);
        scroll.y = Mathf.Clamp(scroll.y, 0, Mathf.Max(0, view.height - rect.height));
        Widgets.BeginScrollView(rect, ref scroll, view);
        try
        {
            for (int j = 0; j < rows; j++)
            {
                var row = new Rect(0, j * rowHeight, view.width, rowHeight - 3);
                if (row.yMax >= scroll.y && row.y <= scroll.y + rect.height)
                    draw(j, row);
            }
        }
        finally { Widgets.EndScrollView(); }
    }
}

internal sealed class NameDialog : Window
{
    private string name;
    private readonly string title;
    private readonly Action<string> accept;
    public override Vector2 InitialSize => new(490, 180);

    public NameDialog(string title, string name, Action<string> accept)
    {
        this.title = title;
        this.name = name;
        this.accept = accept;
        closeOnAccept = false;
        absorbInputAroundWindow = true;
    }

    public override void DoWindowContents(Rect r)
    {
        Ui.Line(new Rect(0, 0, r.width, 36), title, null, GameFont.Medium);
        name = Widgets.TextField(new Rect(0, 47, r.width, 32), name, 96);
        if (Widgets.ButtonText(new Rect(0, r.height - 36, 124, 36), "Cancel")) Close();
        if (Widgets.ButtonText(new Rect(r.width - 124, r.height - 36, 124, 36), "Save"))
            Ui.Try(() => {
                Storage.CheckName(name.Trim());
                accept(name.Trim());
                Close();
            });
    }
}

internal sealed class Editor : Window
{
    public readonly Studio Studio;
    private readonly string key;
    private readonly Plan plan;
    private readonly Action<string> finished;
    private readonly bool setup;
    private Vector2 scroll;
    private float height;
    public override Vector2 InitialSize => new(Mathf.Min(1020, UI.screenWidth), Mathf.Min(900, UI.screenHeight));

    public Editor(FactionDef type, Plan plan, string source, bool setup, Action<string> finished,
        bool duplicate = false, bool fixFluid = false)
    {
        this.plan = plan;
        this.setup = setup;
        this.finished = finished;
        key = duplicate ? null : source;
        Studio = new Studio(type);
        using var entry = Studio.Enter();
        if (source == null) Studio.Randomize();
        else
        {
            var i = Storage.Load(source, setup ? plan : null);
            if (duplicate) i.name += " II";
            if (fixFluid) { i.Fluid = false; i.development = null; }
            Studio.Set(i);
        }
        closeOnAccept = false;
        absorbInputAroundWindow = true;
    }

    public override void PostOpen()
    {
        base.PostOpen();
        EditorContext.Open = this;
    }

    public override void PostClose()
    {
        if (EditorContext.Open == this) EditorContext.Open = null;
        base.PostClose();
    }

    public override void DoWindowContents(Rect r)
    {
        var f = Studio.Owner.def;
        var i = Studio.Draft;
        float right = r.width;
        if (Widgets.ButtonText(new Rect(right - 150, 0, 150, 34), "Randomize all"))
            Ui.Confirm("Replace this draft with a new random ideoligion?", () => Studio.Randomize(i.Fluid));
        right -= 160;
        if (f.isPlayer)
        {
            if (Widgets.ButtonText(new Rect(right - 152, 0, 152, 34), i.Fluid ? "Make fixed" : "New fluid draft"))
            {
                if (i.Fluid) { i.Fluid = false; i.development = null; }
                else Ui.Confirm("Start a fresh fluid ideoligion with one eligible meme?", () => Studio.Randomize(true));
            }
            right -= 162;
        }
        Ui.Line(new Rect(0, 0, right, 35), "Design  /  " + f.LabelCap, null, GameFont.Medium);
        var bounds = new Rect(0, 45, r.width, r.height - 124);
        IdeoUIUtility.DoIdeoDetails(bounds, i, ref scroll, ref height, editMode: true, allowLoad: false, allowSave: false);
        string reason = Rules.Block(i, f);
        string warning = reason ?? Rules.Warning(i, f);
        var others = plan.Users(key);
        Ui.Line(new Rect(0, r.height - 72, r.width, 26),
            warning ?? (others.Length > 0 ? "Used by: " + string.Join(", ", others) : "Editing a private draft. Cancel leaves the original intact."),
            reason != null ? Ui.Bad : warning != null ? Ui.Gold : Ui.Muted);
        float y = r.height - 37;
        if (Widgets.ButtonText(new Rect(0, y, 108, 37), "Cancel")) Close();
        float x = r.width;
        if (setup)
        {
            if (Widgets.ButtonText(new Rect(x -= 172, y, 172, 37), "Apply to setup"))
                Validate(() => Local(false));
            x -= 8;
            if (others.Length > 1)
            {
                if (Widgets.ButtonText(new Rect(x -= 146, y, 146, 37), "Split off"))
                    Validate(() => Local(true));
                x -= 8;
            }
        }
        if (Widgets.ButtonText(new Rect(x -= 142, y, 142, 37), "Save as new..."))
            Validate(() => Find.WindowStack.Add(new NameDialog("Save new preset", GenFile.SanitizedFileName(i.name),
                name => Save(name, false))));
        if (key != null && !key.StartsWith(':') && Widgets.ButtonText(new Rect(x - 180, y, 172, 37), "Update library"))
            Validate(() => Ui.Confirm($"Overwrite {key}.rid? Lineups linked to this file will use your changes in new games.",
                () => Save(key, true), true));

        void Validate(Action apply)
        {
            if (reason != null) Ui.Note(reason);
            else Ui.Try(apply);
        }
    }

    private void Save(string name, bool replace)
    {
        using var entry = Studio.Enter();
        Storage.WritePreset(name, Studio.Draft, replace);
        if (setup) plan.Drafts.Remove(name);
        finished(name);
        Close();
    }

    private void Local(bool split)
    {
        var users = plan.Users(key);
        if (!split && users.Length > 1)
            Ui.Confirm("Change this shared faith for " + string.Join(", ", users) + " in this setup?", Commit);
        else Commit();

        void Commit()
        {
            using var entry = Studio.Enter();
            string id = split || key == null ? ":" + Guid.NewGuid().ToString("N") : key;
            plan.Drafts[id] = Storage.Snapshot(Studio.Draft);
            finished(id);
            Close();
        }
    }
}
