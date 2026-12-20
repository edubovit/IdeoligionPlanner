using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using RimWorld;
using Verse;

namespace IdeoligionPlanner;

internal static class Storage
{
    private static string DirectoryPath =>
        Directory.CreateDirectory(Path.Combine(GenFilePaths.SaveDataFolderPath, "IdeoligionPlanner")).FullName;

    public static void CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.EndsWith('.') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny(":/\\<>\"|?*".ToCharArray()) >= 0)
            throw new InvalidDataException("Use a file name without path separators or special characters.");
    }

    public static string LineupPath(string name)
    {
        CheckName(name);
        return Path.Combine(DirectoryPath, name + ".xml");
    }

    public static string PresetPath(string key)
    {
        CheckName(key);
        return GenFilePaths.AbsPathForIdeo(key);
    }

    public static IEnumerable<string> Lineups() => Directory.EnumerateFiles(DirectoryPath, "*.xml")
        .Select(Path.GetFileNameWithoutExtension).OrderBy(n => n);

    public static void WritePlan(Plan plan, string name, bool replace)
    {
        Write(LineupPath(name), replace, path => plan.Xml().Save(path));
        plan.Name = name;
    }

    public static void WritePreset(string key, Ideo i, bool replace)
    {
        Write(PresetPath(key), replace, path =>
        {
            SaveNative(i, path);
            var check = LoadNative(path);
            if (check.name != i.name || !check.memes.SequenceEqual(i.memes) || check.culture != i.culture)
                throw new InvalidDataException("The saved preset failed verification. Original file retained.");
        });
    }

    // Both the game and .NET can fail partway through a save. Only rename complete files.
    private static void Write(string path, bool replace, Action<string> save)
    {
        string tmp = Path.Combine(Path.GetDirectoryName(path), Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            save(tmp);
            File.Move(tmp, path, replace);
        }
        finally { File.Delete(tmp); }
    }

    private static void SaveNative(Ideo i, string path)
    {
        if (Scribe.mode != LoadSaveMode.Inactive) throw new InvalidOperationException("Another save is in progress.");
        // 1.7 normally adds this hidden partner on load. Include it when writing
        // a draft so browsing a whole library doesn't repeat the repair on every load.
        var partner = PreceptDefOf.FuneralNoCorpse;
        if (partner?.takeNameFrom != null && !partner.visible && i.HasPrecept(partner.takeNameFrom) &&
            !i.PreceptsListForReading.Any(p => p.def.ritualPatternBase == partner.ritualPatternBase))
            i.AddPrecept(PreceptMaker.MakePrecept(partner), init: true, fillWith: partner.ritualPatternBase);
        var old = i.fileName;
        try { GameDataSaveLoader.SaveIdeo(i, path); }
        finally { i.fileName = old; }
        if (!File.Exists(path)) throw new IOException("RimWorld could not save this ideoligion.");
    }

    private static Ideo LoadNative(string path)
    {
        if (Scribe.mode != LoadSaveMode.Inactive) throw new InvalidOperationException("Another save is in progress.");
        if (!File.Exists(path)) throw new FileNotFoundException("Preset file is missing.");
        // Avoid handing a malformed or incomplete file to Scribe, which may silently repair it.
        var data = XElement.Load(path).Element("ideo");
        if (data?.Element("foundation") == null || data.Element("memes") == null || data.Element("precepts") == null)
            throw new InvalidDataException("Incomplete ideoligion file.");
        foreach (var m in data.Element("memes").Elements())
            if (DefDatabase<MemeDef>.GetNamedSilentFail(m.Value) == null)
                throw new InvalidDataException("Missing meme: " + m.Value);
        foreach (var p in data.Element("precepts").Elements().Elements("def"))
            if (DefDatabase<PreceptDef>.GetNamedSilentFail(p.Value) == null)
                throw new InvalidDataException("Missing precept: " + p.Value);
        if (data.Element("culture") is not XElement c || DefDatabase<CultureDef>.GetNamedSilentFail(c.Value) == null)
            throw new InvalidDataException("Missing culture.");
        if (!GameDataSaveLoader.TryLoadIdeo(path, out var i) || i.foundation?.def == null || i.iconDef == null || i.colorDef == null)
            throw new InvalidDataException("RimWorld could not load this preset. Check the active DLC and mods.");
        foreach (var precept in i.PreceptsListForReading)
            if (Rules.Damaged(precept) is string issue) throw new InvalidDataException(issue);
        return IdeoGenerator.InitLoadedIdeo(i);
    }

    // Native external serialization also refreshes every precept ID. Ideo.CopyTo does
    // not faithfully copy every field, and reusing a preview in a second world is unsafe.
    public static byte[] Snapshot(Ideo i)
    {
        string path = Path.Combine(DirectoryPath, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            SaveNative(i, path);
            return File.ReadAllBytes(path);
        }
        finally { File.Delete(path); }
    }

    public static Ideo Load(string key, Plan plan = null)
    {
        if (plan == null || !plan.Drafts.TryGetValue(key, out var data))
            return LoadNative(PresetPath(key));
        string path = Path.Combine(DirectoryPath, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(path, data);
            var i = LoadNative(path);
            i.fileName = key.StartsWith(':') ? null : key;
            return i;
        }
        finally { File.Delete(path); }
    }

    public static Dictionary<string, Ideo> LoadReady(Plan plan, Game target)
    {
        var studio = new Studio();
        studio.Game.uniqueIDsManager = target.uniqueIDsManager;
        using var entry = studio.Enter();
        var ready = new Dictionary<string, Ideo>();
        foreach (var key in plan.Keys)
        {
            try { ready.Add(key, Load(key, plan)); }
            catch (Exception ex) { throw new InvalidDataException($"Cannot prepare {key}: {ex.Message}", ex); }
        }
        return ready;
    }
}

internal sealed class Library
{
    public readonly Dictionary<string, Ideo> Presets = new();
    public readonly Dictionary<string, string> Errors = new();
    public readonly Dictionary<string, Ideo> Ready = new();
    public readonly Studio Studio = new();
    private readonly Dictionary<string, (long Size, long Time, Ideo Idea)> cache = new();

    public void Refresh(Plan plan)
    {
        using var entry = Studio.Enter();
        Presets.Clear();
        Ready.Clear();
        Errors.Clear();
        foreach (var file in GenFilePaths.AllCustomIdeoFiles)
        {
            string key = Path.GetFileNameWithoutExtension(file.Name);
            try
            {
                if (!cache.TryGetValue(key, out var prior) || prior.Size != file.Length ||
                    prior.Time != file.LastWriteTimeUtc.Ticks)
                    cache[key] = (file.Length, file.LastWriteTimeUtc.Ticks, Storage.Load(key));
                Presets[key] = Ready[key] = cache[key].Idea;
            }
            catch (Exception e) { Errors[key] = e.Message; }
        }
        foreach (string key in plan.Drafts.Keys)
        {
            Ready.Remove(key);
            try { Ready[key] = Storage.Load(key, plan); }
            catch (Exception e) { Errors[key] = e.Message; }
        }
    }
}
