using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MyHub.Helpers;
using MyHub.Models;
using MyHub.Services;

namespace MyHub.Views.Dialogs;

public partial class AppEditDialog : Window
{
    public AppEntry Result { get; }
    bool _autoName;
    bool _settingName;

    public AppEditDialog(AppEntry? existing)
    {
        InitializeComponent();
        ThemeService.Attach(this);
        Result = existing?.Clone() ?? new AppEntry();

        bool isNew = existing == null;
        Title = HeaderText.Text = isNew ? "Add application" : "Edit application";
        SaveButton.Content = isNew ? "Add" : "Save";

        PathBox.Text = Result.Path;
        NameBox.Text = Result.Name;
        ArgsBox.Text = Result.Arguments;
        WorkDirBox.Text = Result.WorkingDirectory;
        CategoryBox.Text = isNew ? "General" : Result.Category;
        IconBox.Text = Result.IconPath ?? "";
        FavBox.IsChecked = Result.Favourite;
        AdminBox.IsChecked = Result.RunAsAdmin;
        _autoName = isNew;

        var cats = ConfigService.Current.Apps.Select(a => a.Category)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c);
        foreach (var c in cats)
        {
            var chip = new Button { Content = c, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 6), FontSize = 12 };
            var cat = c;
            chip.Click += (_, _) => CategoryBox.Text = cat;
            CategoryChips.Children.Add(chip);
        }

        UpdatePreview();
        Loaded += (_, _) => (isNew ? PathBox : NameBox).Focus();
    }

    /// <summary>A friendly name for a path: the exe's description, a site's host name, or the file name.</summary>
    public static string GuessName(string path)
    {
        var p = path.Trim().Trim('"');
        if (p.Length == 0) return "";
        if (Uri.TryCreate(p, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https"))
        {
            var host = uri.Host.StartsWith("www.") ? uri.Host[4..] : uri.Host;
            var first = host.Split('.')[0];
            return first.Length > 0 ? char.ToUpper(first[0]) + first[1..] : host;
        }
        if (PathUtil.IsUrl(p)) return p.TrimEnd(':');

        var resolved = PathUtil.Resolve(p) ?? p;
        // Runs on every keystroke: don't probe network paths, just use the text.
        if (PathSafety.IsRemote(resolved)) return Path.GetFileNameWithoutExtension(resolved.TrimEnd('\\', '/'));
        try
        {
            if (resolved.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(resolved))
            {
                var desc = FileVersionInfo.GetVersionInfo(resolved).FileDescription?.Trim();
                if (!string.IsNullOrWhiteSpace(desc) && desc.Length <= 32) return desc;
            }
            if (Directory.Exists(resolved)) return new DirectoryInfo(resolved).Name;
            return Path.GetFileNameWithoutExtension(resolved);
        }
        catch { return p; }
    }

    void PathBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_autoName && IsLoaded)
        {
            _settingName = true;
            NameBox.Text = GuessName(PathBox.Text);
            _settingName = false;
        }
        UpdatePreview();
    }

    void NameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_settingName && IsLoaded) _autoName = NameBox.Text.Length == 0;
        if (IconLetter != null) UpdatePreview();
    }

    void IconBox_TextChanged(object sender, TextChangedEventArgs e) => UpdatePreview();

    void UpdatePreview()
    {
        if (IconPreview == null || NameBox == null) return;
        var probe = new AppEntry
        {
            Name = NameBox.Text,
            Path = PathBox.Text.Trim().Trim('"'),
            IconPath = string.IsNullOrWhiteSpace(IconBox.Text) ? null : IconBox.Text.Trim().Trim('"'),
        };
        bool worthLooking = PathUtil.Resolve(probe.Path) != null || Launcher.IsShellApp(probe) ||
                            (probe.IconPath != null && !PathSafety.IsRemote(probe.IconPath) && File.Exists(probe.IconPath));
        IconPreview.Source = worthLooking ? IconService.GetIcon(probe) : null;
        IconLetter.Text = probe.Initial;
        IconFallback.Visibility = IconPreview.Source == null ? Visibility.Visible : Visibility.Collapsed;
    }

    void BrowseFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose a program or file",
            Filter = "Programs and shortcuts|*.exe;*.lnk;*.bat;*.cmd;*.ps1;*.url;*.appref-ms;*.msc|All files|*.*",
            DereferenceLinks = false,
        };
        if (dlg.ShowDialog(this) == true)
        {
            _autoName = _autoName || NameBox.Text.Length == 0;
            PathBox.Text = dlg.FileName;
        }
    }

    void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Choose a folder" };
        if (dlg.ShowDialog(this) == true)
        {
            _autoName = _autoName || NameBox.Text.Length == 0;
            PathBox.Text = dlg.FolderName;
            if (CategoryBox.Text is "" or "General") CategoryBox.Text = "Folders";
        }
    }

    void BrowseIcon_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose an icon",
            Filter = "Icons and images|*.ico;*.png;*.jpg;*.jpeg;*.bmp;*.exe;*.dll|All files|*.*",
        };
        if (dlg.ShowDialog(this) == true) IconBox.Text = dlg.FileName;
    }

    void ClearIcon_Click(object sender, RoutedEventArgs e) => IconBox.Text = "";

    void Save_Click(object sender, RoutedEventArgs e)
    {
        var path = PathBox.Text.Trim().Trim('"');
        var name = NameBox.Text.Trim();
        if (path.Length == 0) { ShowError("Choose what this app should open."); return; }
        if (name.Length == 0) name = GuessName(path);
        if (name.Length == 0) { ShowError("Give the app a name."); return; }

        Result.Name = name;
        Result.Path = path;
        Result.Arguments = ArgsBox.Text.Trim();
        Result.WorkingDirectory = WorkDirBox.Text.Trim().Trim('"');
        Result.Category = string.IsNullOrWhiteSpace(CategoryBox.Text) ? "General" : CategoryBox.Text.Trim();
        Result.IconPath = string.IsNullOrWhiteSpace(IconBox.Text) ? null : IconBox.Text.Trim().Trim('"');
        Result.Favourite = FavBox.IsChecked == true;
        Result.RunAsAdmin = AdminBox.IsChecked == true;
        DialogResult = true;
    }

    void ShowError(string msg)
    {
        ErrorText.Text = msg;
        ErrorText.Visibility = Visibility.Visible;
    }
}
