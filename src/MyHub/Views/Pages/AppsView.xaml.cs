using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MyHub.Helpers;
using MyHub.Models;
using MyHub.Services;
using MyHub.Views.Dialogs;

namespace MyHub.Views.Pages;

public partial class AppsView : UserControl
{
    const string All = "All", Pinned = "Pinned";
    string _category = All;
    List<AppEntry> _visible = new();

    public AppsView()
    {
        InitializeComponent();
        ConfigService.AppsChanged += Refresh;
        Refresh();
    }

    static List<AppEntry> Apps => ConfigService.Current.Apps;

    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    public void Refresh()
    {
        BuildCategoryBar();
        RefreshList();
    }

    void BuildCategoryBar()
    {
        var cats = Apps.Select(a => string.IsNullOrWhiteSpace(a.Category) ? "General" : a.Category.Trim())
                       .Distinct(StringComparer.OrdinalIgnoreCase)
                       .OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase)
                       .ToList();
        var names = new List<string> { All };
        if (Apps.Any(a => a.Favourite)) names.Add(Pinned);
        names.AddRange(cats);
        if (!names.Contains(_category, StringComparer.OrdinalIgnoreCase)) _category = All;

        CategoryBar.Children.Clear();
        foreach (var name in names)
        {
            var n = name;
            var rb = new RadioButton
            {
                Content = n == Pinned ? "★ Pinned" : n,
                GroupName = "AppCategory",
                IsChecked = string.Equals(n, _category, StringComparison.OrdinalIgnoreCase),
            };
            rb.Styled("ChipButton");
            rb.Checked += (_, _) => { _category = n; RefreshList(); };
            CategoryBar.Children.Add(rb);
        }
        CategoryBar.Visibility = Apps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void RefreshList()
    {
        IEnumerable<AppEntry> q = Apps;
        if (_category == Pinned) q = q.Where(a => a.Favourite);
        else if (_category != All) q = q.Where(a => string.Equals((a.Category ?? "").Trim(), _category, StringComparison.OrdinalIgnoreCase)
                                                   || (string.IsNullOrWhiteSpace(a.Category) && _category == "General"));

        var s = SearchBox.Text.Trim();
        if (s.Length > 0)
            q = q.Where(a => a.Name.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                             a.Category.Contains(s, StringComparison.OrdinalIgnoreCase));

        _visible = q.OrderBy(a => s.Length > 0 && !a.Name.StartsWith(s, StringComparison.OrdinalIgnoreCase))
                    .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
        AppList.ItemsSource = _visible;

        CountText.Text = Apps.Count == 1 ? "1 app" : $"{Apps.Count} apps" + (Apps.Count > 0 ? " · right-click an app for more options" : "");
        EmptyState.Visibility = _visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (Apps.Count == 0)
        {
            EmptyTitle.Text = "No apps yet";
            EmptyText.Text = "Add apps, import them from the Start Menu, or drag files and shortcuts onto this window.";
        }
        else
        {
            EmptyTitle.Text = "No matches";
            EmptyText.Text = "Try a different search or category.";
        }
    }

    void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshList();

    void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _visible.Count > 0)
        {
            Launcher.Launch(_visible[0]);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            SearchBox.Text = "";
            e.Handled = true;
        }
    }

    // ---------- Adding ----------

    void Add_Click(object sender, RoutedEventArgs e) => AddApp();

    public void AddApp()
    {
        var dlg = new AppEditDialog(null) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true) return;
        Apps.Add(dlg.Result);
        ConfigService.NotifyAppsChanged();
    }

    void Import_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new ImportDialog { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true) return;
        foreach (var item in dlg.Selected)
            Apps.Add(new AppEntry { Name = item.Name, Path = item.Path, Category = item.Category });
        ConfigService.NotifyAppsChanged();
    }

    public void AddFiles(IEnumerable<string> files)
    {
        int added = 0;
        foreach (var f in files)
        {
            if (Apps.Any(a => string.Equals(a.Path, f, StringComparison.OrdinalIgnoreCase))) continue;
            string name = Directory.Exists(f) ? new DirectoryInfo(f).Name : AppEditDialog.GuessName(f);
            string cat = Directory.Exists(f) ? "Folders" : "General";
            Apps.Add(new AppEntry { Name = name, Path = f, Category = cat });
            added++;
        }
        if (added > 0) ConfigService.NotifyAppsChanged();
    }

    // ---------- Tile actions ----------

    static AppEntry? AppOf(object sender) => (sender as FrameworkElement)?.DataContext as AppEntry;

    void Tile_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is AppEntry app) Launcher.Launch(app);
    }

    void Menu_Open(object sender, RoutedEventArgs e) { if (AppOf(sender) is { } a) Launcher.Launch(a); }
    void Menu_Admin(object sender, RoutedEventArgs e) { if (AppOf(sender) is { } a) Launcher.Launch(a, forceAdmin: true); }

    void Menu_Location(object sender, RoutedEventArgs e)
    {
        if (AppOf(sender) is not { } a) return;
        if (Launcher.CanOpenLocation(a)) Launcher.OpenLocation(a);
        else HubDialog.Alert(Window.GetWindow(this), "No file location", $"{a.Name} isn't a file on disk (it's a Store app, web link or system page).");
    }

    void Menu_Fav(object sender, RoutedEventArgs e)
    {
        if (AppOf(sender) is not { } a) return;
        a.Favourite = !a.Favourite;
        ConfigService.NotifyAppsChanged();
    }

    void Menu_Edit(object sender, RoutedEventArgs e)
    {
        if (AppOf(sender) is not { } a) return;
        var dlg = new AppEditDialog(a) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true) return;
        int i = Apps.IndexOf(a);
        if (i >= 0) Apps[i] = dlg.Result;
        ConfigService.NotifyAppsChanged();
    }

    void Menu_Remove(object sender, RoutedEventArgs e)
    {
        if (AppOf(sender) is not { } a) return;
        if (!HubDialog.Confirm(Window.GetWindow(this), $"Remove {a.Name}?",
                "This only removes it from MyHub. Nothing is uninstalled.", "Remove")) return;
        Apps.Remove(a);
        ConfigService.NotifyAppsChanged();
    }
}
