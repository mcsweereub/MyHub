using System.IO;

namespace MyHub.Models;

public static class Defaults
{
    public static HubConfig Create()
    {
        var name = Environment.UserName;
        var c = new HubConfig
        {
            DisplayName = name.Length > 0 ? char.ToUpper(name[0]) + name[1..] : "there",
        };

        string sys = Environment.SystemDirectory;
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        void Add(string n, string path, string cat, bool fav = false) =>
            c.Apps.Add(new AppEntry { Name = n, Path = path, Category = cat, Favourite = fav });

        Add("File Explorer", Path.Combine(win, "explorer.exe"), "System", true);
        Add("Settings", "ms-settings:", "System", true);
        Add("Task Manager", Path.Combine(sys, "Taskmgr.exe"), "System", true);
        Add("Control Panel", Path.Combine(sys, "control.exe"), "System");
        Add("Command Prompt", Path.Combine(sys, "cmd.exe"), "Tools");
        Add("Notepad", Path.Combine(sys, "notepad.exe"), "Tools", true);
        Add("Calculator", Path.Combine(sys, "calc.exe"), "Tools", true);

        c.Widgets = DefaultWidgets();
        return c;
    }

    public static List<WidgetConfig> DefaultWidgets() => new()
    {
        new() { Type = "clock", Size = "Wide" },
        new() { Type = "search", Size = "Wide" },
        new() { Type = "calendar", Size = "Large" },
        new() { Type = "quicklaunch", Size = "Wide" },
        new() { Type = "system", Size = "Small" },
        new() { Type = "weather", Size = "Small" },
        new() { Type = "notes", Size = "Tall" },
        new() { Type = "todo", Size = "Tall" },
        new() { Type = "countdown", Size = "Small" },
    };
}
