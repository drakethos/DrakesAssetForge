using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DrakesForge.App.Services;
using DrakesForge.Valheim;

namespace DrakesForge.App.ViewModels;

public sealed partial class VanillaTile : ObservableObject
{
    private readonly BrowseViewModel _owner;

    public VanillaTile(VanillaEntry entry, BrowseViewModel owner)
    {
        Entry = entry;
        _owner = owner;
    }

    public VanillaEntry Entry { get; }
    public string Name => Entry.Name;
    // A creature's folder is its own name ("Boar"), so say what it is instead.
    public string Subtitle => Entry.Kind == VanillaKind.Character ? "Creature" : Entry.Category.Length == 0 ? Entry.Kind.ToString() : Entry.Category;

    [ObservableProperty] private Bitmap? _icon;
    [ObservableProperty] private bool _inList;
    private bool _iconKnown;

    public string ToggleGlyph => InList ? "✓" : "+";
    partial void OnInListChanged(bool value) => OnPropertyChanged(nameof(ToggleGlyph));

    /// <summary>Asks again each time the tile is shown, which bumps it to the front of the icon queue.</summary>
    public void EnsureIcon(Services.VanillaService vanilla)
    {
        if (_iconKnown)
            return;
        vanilla.RequestIcon(Entry, bitmap =>
        {
            _iconKnown = true;
            Icon = bitmap;
        });
    }

    [RelayCommand]
    private void Toggle() => _owner.Toggle(this);
}

public sealed partial class CategoryOption : ObservableObject
{
    public required string Label { get; init; }
    public VanillaKind? Kind { get; init; }
    public string? Category { get; init; }
    public bool IsHeader { get; init; }
    /// <summary>The section header this row sits under (its Label), or the header's own label.</summary>
    public string? Section { get; init; }
    public int Count { get; init; }
    public string CountText => Count.ToString("N0");

    /// <summary>Headers: whether the section's rows are shown. Click the header to fold or unfold it.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Arrow))] private bool _expanded = true;
    public string Arrow => IsHeader ? (Expanded ? "▾" : "▸") : "";
}

/// <summary>Step 1: browse the player's Valheim, preview anything, shortlist what to build from.</summary>
public sealed partial class BrowseViewModel : ObservableObject
{
    private const int MaxResults = 240;

    private readonly MainViewModel _main;
    private readonly Dictionary<string, VanillaTile> _tiles = new();

    public BrowseViewModel(MainViewModel main) => _main = main;

    public ObservableCollection<CategoryOption> Categories { get; } = new();
    public ObservableCollection<VanillaTile> Results { get; } = new();
    public ObservableCollection<VanillaTile> WorkingList { get; } = new();

    [ObservableProperty] private CategoryOption? _selectedCategory;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _resultNote = "";
    [ObservableProperty] private VanillaTile? _selected;
    [ObservableProperty] private VanillaPreviewViewModel? _preview;

    public string ImportLabel => $"Import {WorkingList.Count} into {_main.Pack?.Manifest.Name ?? "pack"}…";
    public bool HasWorkingList => WorkingList.Count > 0;

    /// <summary>Every category row, headers included; <see cref="Categories"/> shows the unfolded ones.</summary>
    private readonly List<CategoryOption> _allCategories = new();

    public void Reload()
    {
        _allCategories.Clear();
        Categories.Clear();
        Results.Clear();
        WorkingList.Clear();
        _tiles.Clear();
        Preview?.Player.Stop();
        Preview = null;
        var vanilla = _main.Vanilla;
        if (vanilla == null)
            return;

        var entries = vanilla.Catalog.Entries;
        var all = _allCategories;
        all.Add(new CategoryOption { Label = "Everything", Count = entries.Count });
        foreach (var kind in new[] { VanillaKind.Piece, VanillaKind.Item })
        {
            var ofKind = entries.Where(e => e.Kind == kind).ToList();
            var section = kind == VanillaKind.Piece ? "PIECES" : "ITEMS";
            all.Add(new CategoryOption { Label = section, Section = section, IsHeader = true, Count = ofKind.Count });
            all.Add(new CategoryOption { Label = kind == VanillaKind.Piece ? "All pieces" : "All items", Kind = kind, Section = section, Count = ofKind.Count });
            foreach (var g in ofKind.Where(e => e.Category.Length > 0).GroupBy(e => e.Category, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()))
                all.Add(new CategoryOption { Label = Capitalize(g.Key), Kind = kind, Category = g.Key, Section = section, Count = g.Count() });
        }

        // Creatures: one folder per creature, so a single list (no sub-categories). Browse, preview and export .glb;
        // borrow their meshes and materials like any other prefab.
        var creatures = entries.Count(e => e.Kind == VanillaKind.Character);
        if (creatures > 0)
        {
            all.Add(new CategoryOption { Label = "CREATURES", Section = "CREATURES", IsHeader = true, Count = creatures });
            all.Add(new CategoryOption { Label = "All creatures", Kind = VanillaKind.Character, Section = "CREATURES", Count = creatures });
        }

        foreach (var header in all.Where(c => c.IsHeader))
            header.Expanded = !AppSettings.CollapsedBrowseSections.Contains(header.Label);
        ShowCategories();

        foreach (var name in _main.Pack?.WorkingList ?? new List<string>())
            if (vanilla.Catalog.ByName.TryGetValue(name, out var entry))
            {
                var tile = Tile(entry);
                tile.InList = true;
                WorkingList.Add(tile);
            }

        // Start on the first unfolded section's "All …" (pieces unless folded), else Everything.
        SelectedCategory = Categories.FirstOrDefault(c => !c.IsHeader && c.Kind != null && c.Category == null) ?? Categories[0];
        NotifyList();
    }

    /// <summary>Shows the headers, and the rows of unfolded sections.</summary>
    private void ShowCategories()
    {
        var folded = _allCategories.Where(c => c.IsHeader && !c.Expanded).Select(c => c.Label).ToHashSet();
        Categories.Clear();
        foreach (var c in _allCategories)
            if (c.IsHeader || c.Section == null || !folded.Contains(c.Section))
                Categories.Add(c);
    }

    /// <summary>The category the results are filtered by (a folded-away one keeps filtering until another is picked).</summary>
    private CategoryOption? _shownCategory;

    partial void OnSelectedCategoryChanged(CategoryOption? value)
    {
        if (value is { IsHeader: true })
        {
            // A header folds or unfolds its section; the results keep the category they had.
            value.Expanded = !value.Expanded;
            AppSettings.CollapsedBrowseSections.RemoveAll(s => s == value.Label);
            if (!value.Expanded)
                AppSettings.CollapsedBrowseSections.Add(value.Label);
            AppSettings.Save();
            ShowCategories();
            Avalonia.Threading.Dispatcher.UIThread.Post(() => SelectedCategory = _shownCategory != null && Categories.Contains(_shownCategory) ? _shownCategory : null);
            return;
        }
        if (value == null)
            return;
        _shownCategory = value;

        Filter();
    }

    partial void OnSearchChanged(string value) => Filter();

    partial void OnSelectedChanged(VanillaTile? value)
    {
        if (value == null || _main.Vanilla == null)
            return;
        Preview?.Player.Stop();
        Preview = new VanillaPreviewViewModel(value.Entry, _main.Vanilla);
    }

    private void Filter()
    {
        var vanilla = _main.Vanilla;
        if (vanilla == null)
            return;

        var cat = _shownCategory;
        var terms = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var matching = vanilla.Catalog.Entries
            .Where(e => terms.All(t => e.Name.Contains(t, StringComparison.OrdinalIgnoreCase) || e.Category.Contains(t, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var matches = matching
            .Where(e => cat?.Kind == null || e.Kind == cat.Kind)
            .Where(e => cat?.Category == null || string.Equals(e.Category, cat.Category, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // Searching in the wrong category shouldn't look like "doesn't exist".
        var widened = matches.Count == 0 && terms.Length > 0 && matching.Count > 0;
        if (widened)
            matches = matching;

        Results.Clear();
        foreach (var entry in matches.Take(MaxResults))
        {
            var tile = Tile(entry);
            Results.Add(tile);
            tile.EnsureIcon(vanilla);
        }

        ResultNote = matches.Count > MaxResults
            ? $"Showing {MaxResults} of {matches.Count:N0}. Type to narrow it down."
            : widened
                ? $"Nothing in {cat?.Label}; showing {matches.Count:N0} from everything"
                : $"{matches.Count:N0} prefabs";
        if (Selected == null && Results.Count > 0)
            Selected = Results[0];
    }

    private VanillaTile Tile(VanillaEntry entry)
    {
        if (!_tiles.TryGetValue(entry.Name, out var tile))
        {
            tile = new VanillaTile(entry, this) { InList = _main.Pack?.WorkingList.Contains(entry.Name) == true };
            _tiles[entry.Name] = tile;
            if (_main.Vanilla != null)
                tile.EnsureIcon(_main.Vanilla);
        }

        return tile;
    }

    public void Toggle(VanillaTile tile)
    {
        var pack = _main.Pack;
        if (pack == null)
            return;

        if (tile.InList)
        {
            pack.WorkingList.Remove(tile.Name);
            WorkingList.Remove(tile);
        }
        else
        {
            pack.WorkingList.Add(tile.Name);
            WorkingList.Add(tile);
        }

        tile.InList = !tile.InList;
        pack.SaveState();
        NotifyList();
    }

    [RelayCommand]
    private void ToggleSelected()
    {
        if (Selected != null)
            Toggle(Selected);
    }

    [RelayCommand]
    private void SetMode(string mode)
    {
        if (Preview != null)
            Preview.Mode = mode;
    }

    [RelayCommand]
    private void StartImport() => _main.GoTo(Step.Import);

    private void NotifyList()
    {
        OnPropertyChanged(nameof(ImportLabel));
        OnPropertyChanged(nameof(HasWorkingList));
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
