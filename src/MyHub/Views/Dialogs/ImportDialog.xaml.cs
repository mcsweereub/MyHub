using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using MyHub.Services;

namespace MyHub.Views.Dialogs;

public partial class ImportDialog : Window
{
    readonly ObservableCollection<ImportItem> _items = new();
    ICollectionView? _view;

    public record Pick(string Name, string Path, string Category);
    public List<Pick> Selected { get; private set; } = new();

    public ImportDialog()
    {
        InitializeComponent();
        ThemeService.Attach(this);
        List.ItemsSource = _items;
        Loaded += async (_, _) => await LoadAsync();
    }

    async Task LoadAsync()
    {
        var found = await AppScanner.ScanAsync();
        var apps = ConfigService.Current.Apps;
        var paths = new HashSet<string>(apps.Select(a => a.Path), StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(apps.Select(a => a.Name), StringComparer.OrdinalIgnoreCase);

        foreach (var f in found)
        {
            if (paths.Contains(f.Path) || names.Contains(f.Name)) continue;
            var item = new ImportItem(f.Name, f.Path, f.Detail);
            item.PropertyChanged += (_, _) => UpdateButton();
            _items.Add(item);
        }

        _view = CollectionViewSource.GetDefaultView(_items);
        _view.Filter = o => o is ImportItem i &&
            (FilterBox.Text.Length == 0 || i.Name.Contains(FilterBox.Text.Trim(), StringComparison.OrdinalIgnoreCase));

        StatusText.Text = _items.Count == 0
            ? "Everything in your Start Menu is already in MyHub."
            : $"Found {_items.Count} apps not yet in MyHub. Tick the ones you want.";
        FilterBox.Focus();
    }

    void UpdateButton()
    {
        int n = _items.Count(i => i.Selected);
        AddButton.IsEnabled = n > 0;
        AddButton.Content = n > 0 ? $"Add {n} app{(n == 1 ? "" : "s")}" : "Add selected";
    }

    void FilterBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => _view?.Refresh();

    IEnumerable<ImportItem> VisibleItems => _view?.Cast<ImportItem>() ?? _items;

    void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var i in VisibleItems) i.Selected = true;
    }

    void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var i in _items) i.Selected = false;
    }

    void Add_Click(object sender, RoutedEventArgs e)
    {
        var cat = string.IsNullOrWhiteSpace(CategoryBox.Text) ? "General" : CategoryBox.Text.Trim();
        Selected = _items.Where(i => i.Selected).Select(i => new Pick(i.Name, i.Path, cat)).ToList();
        DialogResult = true;
    }
}

public class ImportItem : INotifyPropertyChanged
{
    bool _selected, _iconLoaded;
    ImageSource? _icon;

    public ImportItem(string name, string path, string detail)
    {
        Name = name;
        Path = path;
        Detail = detail;
    }

    public string Name { get; }
    public string Path { get; }
    public string Detail { get; }

    /// <summary>Loaded on first display, so only visible rows pay for icon extraction.</summary>
    public ImageSource? Icon
    {
        get
        {
            if (!_iconLoaded) { _iconLoaded = true; _icon = IconService.GetShellIcon(Path, 64); }
            return _icon;
        }
    }

    public bool Selected
    {
        get => _selected;
        set { if (_selected != value) { _selected = value; OnChanged(); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnChanged([CallerMemberName] string? p = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
}
