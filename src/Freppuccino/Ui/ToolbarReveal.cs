using System.Reflection;
using Rhino;
using Rhino.PlugIns;
using Rhino.UI;

namespace Freppuccino.Ui;

static class ToolbarReveal
{
    const string ShownKey = "ToolbarShown";
    const int OpenAfter = 10;
    const int MaxAttempts = 200;
    static readonly Guid RuiId = new("cb46b9ee-3bcf-d9a2-3617-1219543432b2");
    static readonly Guid GroupId = new("0993f4a2-d8bf-591d-498c-d50a5e4b938e");
    static readonly Guid ToolbarId = new("de6e6a34-a315-9c8e-be60-3f4c87d91bd5");
    static readonly Guid DefaultRui = new("c7da84fc-2991-4824-832a-4f2509bd0ede");
    static readonly Guid Standard = new("4bb9c817-d19f-45fd-8af2-39e9805f3e9f");

    public static void Show(RhinoDoc doc)
    {
        try
        {
            var file = Find();
            if (file == null && FreppuccinoPlugin.Instance is { } plugin && InstalledRui(plugin) is { } path)
                file = RhinoApp.ToolbarFiles.Open(path);
            if (file == null) { RhinoApp.WriteLine("Freppuccino: toolbar file not found."); return; }
            if (TryActivateTab(doc) || Reveal(file))
                FreppuccinoPlugin.Instance?.Settings.SetBool(ShownKey, true);
            else RhinoApp.WriteLine("Freppuccino: unable to show the toolbar.");
        }
        catch (Exception ex) { RhinoApp.WriteLine($"Freppuccino: {ex.GetBaseException().Message}"); }
    }

    static bool TryActivateTab(RhinoDoc doc)
    {
        try { return ActivateTab(doc); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex.GetBaseException().Message);
            return false;
        }
    }

    static bool ActivateTab(RhinoDoc doc)
    {
        const string ns = "Rhino.UI.Internal.TabPanels.";
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var ui = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Rhino.UI");
        var tabs = ui?.GetType(ns + "TabPanelCollections");
        var files = ui?.GetType(ns + "ToolBarFileController");
        var type = ui?.GetType(ns + "TabPanelCollection");
        var lookup = type?.GetMethod("ToolBarItemFromId", all);
        var collections = tabs?.GetProperty("Collections", all)?.GetValue(null);
        if (type == null || lookup == null || files == null || collections is not System.Collections.IDictionary open) return false;
        object? container = null;
        foreach (var candidate in open.Values)
        {
            if (lookup.Invoke(candidate, [DefaultRui, Standard]) == null) continue;
            container = candidate;
            break;
        }
        if (container == null) return false;
        var show = type.GetMethod("Show", all, [typeof(RhinoDoc), typeof(bool)]);
        var window = type.GetProperty("WinCollectionState", all);
        if (show == null || window == null) return false;
        var item = lookup.Invoke(container, [RuiId, ToolbarId]);
        if (item == null)
        {
            var file = files.GetMethod("FromFileId", all)?.Invoke(null, [RuiId]);
            var bar = file == null ? null : files.GetMethod("ToolBarFromName", all)?.Invoke(file, ["Freppuccino"]);
            if (bar == null) return false;
            var add = type.GetMethod("AddToolBar", all, [bar.GetType(), typeof(Guid), typeof(Guid), typeof(Guid), typeof(bool)]);
            item = add?.Invoke(container, [bar, Guid.Empty, Guid.Empty, Guid.Empty, false]);
            if (item == null) return false;
        }
        show.Invoke(container, [doc, true]);
        var state = window.GetValue(container);
        var selected = state?.GetType().GetProperty("SelectedItem", all);
        if (selected?.CanWrite != true) return false;
        selected.SetValue(state, item);
        if (!Equals(selected.GetValue(state), item)) return false;

        try
        {
            var count = type.GetProperty("Count", all);
            var visible = state!.GetType().GetProperty("IsVisible", all);
            foreach (var other in open.Values.Cast<object>().ToArray())
            {
                if (ReferenceEquals(other, container) || count?.GetValue(other) is not 1 ||
                    lookup.Invoke(other, [RuiId, ToolbarId]) == null) continue;
                if (window.GetValue(other) is { } w && visible?.GetValue(w) is true)
                    show.Invoke(other, [doc, false]);
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetBaseException().Message); }
        return true;
    }

    public static void Install(PlugIn plugin)
    {
        var installed = InstalledRui(plugin);
        var attempts = 0;
        string? failure = installed == null ? "Freppuccino.rui is missing next to the plug-in" : null;
        void OnIdle(object? sender, EventArgs e)
        {
            attempts++;
            var done = false;
            try
            {
                var file = Find();
                if (file == null && installed != null && attempts % OpenAfter == 0)
                {
                    file = RhinoApp.ToolbarFiles.Open(installed);
                    if (file == null) failure = $"opening {installed} failed";
                    else RhinoApp.WriteLine("Freppuccino: toolbar file was not loaded; opened it.");
                }
                if (file != null)
                {
                    failure = null;
                    done = plugin.Settings.GetBool(ShownKey, false);
                    if (!done)
                    {
                        done = (RhinoDoc.ActiveDoc is { } doc && TryActivateTab(doc)) || Reveal(file);
                        if (done) plugin.Settings.SetBool(ShownKey, true);
                    }
                }
            }
            catch (Exception ex)
            {
                failure = ex.Message;
            }
            if (!done && attempts >= MaxAttempts)
            {
                done = true;
                if (failure != null) RhinoApp.WriteLine($"Freppuccino: toolbar file not loaded ({failure}).");
            }
            if (done) RhinoApp.Idle -= OnIdle;
        }
        RhinoApp.Idle += OnIdle;
    }

    static string? InstalledRui(PlugIn plugin)
    {
        var dir = Path.GetDirectoryName(plugin.Assembly.Location);
        if (string.IsNullOrEmpty(dir)) return null;
        var path = Path.Combine(dir, "Freppuccino.rui");
        return File.Exists(path) ? path : null;
    }

    static ToolbarFile? Find()
    {
        foreach (var file in RhinoApp.ToolbarFiles)
            if (file.Id == RuiId) return file;
        return null;
    }

    static bool Reveal(ToolbarFile file)
    {
        for (var i = 0; i < file.GroupCount; i++)
        {
            var group = file.GetGroup(i);
            if (group?.Id != GroupId) continue;
            if (!group.Visible) group.Visible = true;
            return group.Visible;
        }
        return false;
    }
}
