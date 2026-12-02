using System.IO;

namespace MyHub.Services;

public record ScannedApp(string Name, string Path, string Detail);

/// <summary>Finds installed apps (desktop and Store) the same way the Start Menu does.</summary>
public static class AppScanner
{
    static readonly string[] SkipExts = { ".chm", ".txt", ".pdf", ".htm", ".html", ".url", ".ini", ".rtf", ".md" };

    public static Task<List<ScannedApp>> ScanAsync()
    {
        var tcs = new TaskCompletionSource<List<ScannedApp>>();
        var t = new Thread(() =>
        {
            List<ScannedApp> result;
            try { result = ScanAppsFolder(); }
            catch { result = new(); }
            if (result.Count == 0)
            {
                try { result = ScanStartMenuFolders(); } catch { }
            }
            tcs.SetResult(result
                .GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList());
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        return tcs.Task;
    }

    static bool Skip(string name, string path)
    {
        if (name.StartsWith("Uninstall", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)) return true;
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return SkipExts.Contains(ext) || path.StartsWith("http", StringComparison.OrdinalIgnoreCase);
    }

    static List<ScannedApp> ScanAppsFolder()
    {
        var list = new List<ScannedApp>();
        var type = Type.GetTypeFromProgID("Shell.Application");
        if (type == null) return list;
        dynamic shell = Activator.CreateInstance(type)!;
        dynamic folder = shell.NameSpace("shell:AppsFolder");
        if (folder == null) return list;
        dynamic items = folder.Items();
        int count = items.Count;
        for (int i = 0; i < count; i++)
        {
            try
            {
                dynamic item = items.Item(i);
                string name = item.Name;
                string id = item.Path;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id) || Skip(name, id)) continue;

                // Plain desktop programs get a real path (so arguments / admin / file location work);
                // everything else (Store apps) launches through the AppsFolder.
                var real = ExpandKnownFolder(id);
                if (real != null && System.IO.Path.IsPathRooted(real) && File.Exists(real))
                    list.Add(new ScannedApp(name, real, real));
                else
                    list.Add(new ScannedApp(name, @"shell:AppsFolder\" + id,
                        id.Contains('!') ? "Microsoft Store app" : id));
            }
            catch { }
        }
        return list;
    }

    static readonly Dictionary<string, Environment.SpecialFolder> KnownFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["{6D809377-6AF0-444B-8957-A3773F02200E}"] = Environment.SpecialFolder.ProgramFiles,
        ["{905E63B6-C1BF-494E-B29C-65B732D3D21A}"] = Environment.SpecialFolder.ProgramFiles,
        ["{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}"] = Environment.SpecialFolder.ProgramFilesX86,
        ["{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}"] = Environment.SpecialFolder.System,
        ["{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}"] = Environment.SpecialFolder.SystemX86,
        ["{F38BF404-1D43-42F2-9305-67DE0B28FC23}"] = Environment.SpecialFolder.Windows,
        ["{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}"] = Environment.SpecialFolder.LocalApplicationData,
        ["{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}"] = Environment.SpecialFolder.ApplicationData,
    };

    /// <summary>"{guid}\Vendor\app.exe" → "C:\Program Files\Vendor\app.exe".</summary>
    static string? ExpandKnownFolder(string id)
    {
        if (!id.StartsWith('{')) return id;
        int end = id.IndexOf('}');
        if (end < 0 || !KnownFolders.TryGetValue(id[..(end + 1)], out var folder)) return null;
        return Environment.GetFolderPath(folder) + id[(end + 1)..];
    }

    static List<ScannedApp> ScanStartMenuFolders()
    {
        var list = new List<ScannedApp>();
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        };
        foreach (var root in roots.Where(Directory.Exists))
        {
            foreach (var f in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
            {
                var name = System.IO.Path.GetFileNameWithoutExtension(f);
                if (!Skip(name, f)) list.Add(new ScannedApp(name, f, System.IO.Path.GetRelativePath(root, f)));
            }
        }
        return list;
    }
}
