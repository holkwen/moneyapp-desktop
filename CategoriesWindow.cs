using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;

namespace MoneyAppDesktop;

/// <summary>A category or subcategory in the editor.</summary>
public sealed class CategoryLine(string key, CategoryInfo before, string group, int count) : INotifyPropertyChanged
{
    private readonly string _guess = group;
    private string _english = before.English, _german = before.German;
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Key => key;
    public string Category => CategoryBook.Split(key).Category;
    public string Sub => CategoryBook.Split(key).Sub;
    public bool IsMain => Sub.Length == 0;
    public string Title => IsMain ? Category : "        " + Sub;
    public FontWeight Weight => IsMain ? FontWeights.SemiBold : FontWeights.Normal;
    public Visibility GroupVisibility => IsMain ? Visibility.Visible : Visibility.Collapsed;
    public int Count => count;
    public string Group { get; set; } = group;
    public string Name { get; set; } = before.Name;
    public string English { get => _english; set { _english = value; PropertyChanged?.Invoke(this, new(nameof(English))); } }
    public string German { get => _german; set { _german = value; PropertyChanged?.Invoke(this, new(nameof(German))); } }
    public bool Hidden { get; set; } = before.Hidden;
    public bool IsNew { get; init; }

    public CategoryChange? Change()
    {
        string name = Name.Trim();
        // a group that was only guessed from the entries is not written, so translating changes no totals
        var after = new CategoryInfo(!IsMain ? "" : IsNew || Group != _guess ? Group : before.Group, name == (IsMain ? Category : Sub) ? "" : name, English.Trim(), German.Trim(), Hidden);
        return IsNew || after != before ? new(key, before, after) : null;
    }
}

/// <summary>Sets the group, names and translations of categories, and adds new ones.</summary>
public sealed class CategoriesWindow : Window
{
    private static Dictionary<string, string> GroupNames() => new()
    {
        [CategoryBook.Expense] = L.T("Expense"), [CategoryBook.Income] = L.T("Income"), [CategoryBook.Transfer] = L.T("Transfer"),
        [CategoryBook.Investment] = L.T("Investment"), [CategoryBook.Refund] = L.T("Refund"), [CategoryBook.Correction] = L.T("Correction"),
    };
    private readonly List<CategoryLine> _lines;
    private readonly DataGrid _grid;
    private readonly CheckBox _subs = new() { Content = L.T("Show subcategories"), IsChecked = true, VerticalAlignment = VerticalAlignment.Center };

    public IReadOnlyList<CategoryChange> Changes => _lines.Select(l => l.Change()).OfType<CategoryChange>().ToList();

    public CategoriesWindow(Window owner, CategoryBook book)
    {
        _lines = book.Keys.Select(k => new CategoryLine(k, book.Info(k), CategoryBook.Split(k).Sub.Length > 0 ? "" : book.Effective(k), book.Count(k))).ToList();
        (Owner, Title, Width, Height, MinWidth, MinHeight, WindowStartupLocation, ShowInTaskbar, FontFamily, FontSize) =
            (owner, L.T("Categories"), 1180, 720, 900, 400, WindowStartupLocation.CenterOwner, false, owner.FontFamily, owner.FontSize);
        SetResourceReference(BackgroundProperty, "Viz.Page");
        Style Find(string name) => (Style)owner.FindResource(name);

        _grid = new DataGrid { Style = Find("Table"), IsReadOnly = false, CanUserAddRows = false, CanUserDeleteRows = false, CanUserSortColumns = false, RowHeight = 36 };
        void Column(string header, double width, FrameworkElementFactory content, bool star = false) => _grid.Columns.Add(new DataGridTemplateColumn
            { Header = header, Width = new(width, star ? DataGridLengthUnitType.Star : DataGridLengthUnitType.Pixel), CellTemplate = new DataTemplate { VisualTree = content } });
        Binding Live(string path) => new(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged };
        Binding Once(string path) => new(path) { Mode = BindingMode.OneWay };
        FrameworkElementFactory Box(string path)
        {
            var f = new FrameworkElementFactory(typeof(TextBox));
            f.SetBinding(TextBox.TextProperty, Live(path));
            f.SetValue(MarginProperty, new Thickness(4, 1, 4, 1));
            return f;
        }
        var title = new FrameworkElementFactory(typeof(TextBlock));
        title.SetValue(StyleProperty, Find("Cell"));
        title.SetBinding(TextBlock.TextProperty, Once("Title"));
        title.SetBinding(TextBlock.FontWeightProperty, Once("Weight"));
        var group = new FrameworkElementFactory(typeof(ComboBox));
        group.SetValue(ItemsControl.ItemsSourceProperty, GroupNames());
        group.SetValue(ItemsControl.DisplayMemberPathProperty, "Value");
        group.SetValue(Selector.SelectedValuePathProperty, "Key");
        group.SetBinding(Selector.SelectedValueProperty, Live("Group"));
        group.SetBinding(VisibilityProperty, Once("GroupVisibility"));
        group.SetValue(MarginProperty, new Thickness(4, 1, 4, 1));
        var count = new FrameworkElementFactory(typeof(TextBlock));
        count.SetValue(StyleProperty, Find("Num"));
        count.SetBinding(TextBlock.TextProperty, new Binding("Count") { Mode = BindingMode.OneWay, StringFormat = "N0" });
        var hide = new FrameworkElementFactory(typeof(CheckBox));
        hide.SetBinding(ToggleButton.IsCheckedProperty, Live("Hidden"));
        hide.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        hide.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        hide.SetValue(MinWidthProperty, 0.0);

        Column(L.T("Category"), 1.2, title, star: true);
        Column(L.T("Group"), 140, group);
        Column(L.T("New name"), 1, Box("Name"), star: true);
        Column(L.T("English"), 1, Box("English"), star: true);
        Column(L.T("German"), 1, Box("German"), star: true);
        Column(L.T("Entries"), 75, count);
        Column(L.T("Hide"), 55, hide);
        Fill(null);

        var intro = new TextBlock
        {
            Style = Find("Quiet"), TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 10),
            Text = L.T("The group decides what entries count as, including past ones. Money between two of your accounts is always a transfer. Money received in an expense category reduces that expense. A correction changes the balance but is neither income nor an expense. Names only change what is shown; your entries stay as they are. Hidden categories keep their entries but are no longer offered for new ones."),
        };
        Button Make(string text, Action run)
        {
            var b = new Button { Content = text, MinWidth = 90, Margin = new(0, 0, 8, 0) };
            b.Click += (_, _) => run();
            return b;
        }
        _subs.Click += (_, _) => Fill(_grid.SelectedItem as CategoryLine);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Children = { Make(L.T("Save"), () => DialogResult = true), new Button { Content = L.T("Cancel"), IsCancel = true, MinWidth = 90 } } };
        DockPanel.SetDock(right, Dock.Right);
        var buttons = new DockPanel { LastChildFill = false, Margin = new(0, 12, 0, 0) };
        buttons.Children.Add(right);
        buttons.Children.Add(Make(L.T("Add category…"), () => Add(null)));
        buttons.Children.Add(Make(L.T("Add subcategory…"), () =>
        {
            if (_grid.SelectedItem is CategoryLine l) Add(l.Category);
            else MessageBox.Show(this, L.T("Select a category in the list first."), Title);
        }));
        buttons.Children.Add(Make(L.T("Fill in translations"), Translate));
        buttons.Children.Add(_subs);
        DockPanel.SetDock(intro, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        Content = new DockPanel { Margin = new(16), Children = { intro, buttons, _grid } };
    }

    private void Fill(CategoryLine? selected)
    {
        _grid.ItemsSource = _lines.Where(l => l.IsMain || _subs.IsChecked == true).ToList();
        if (selected == null) return;
        _grid.SelectedItem = selected;
        _grid.ScrollIntoView(selected);
    }

    private void Add(string? parent)
    {
        string KeyFor(string name) => parent == null ? name : CategoryBook.KeyOf(parent, name);
        var window = new NewCategoryWindow(this, parent, GroupNames(), name => _lines.Any(l => l.Key == KeyFor(name)));
        if (window.ShowDialog() != true) return;
        var line = new CategoryLine(KeyFor(window.CategoryName), CategoryInfo.Empty, window.Group, 0) { IsNew = true };
        _lines.Insert(parent == null ? 0 : _lines.FindLastIndex(l => l.Category == parent) + 1, line);
        if (parent != null) _subs.IsChecked = true;
        Fill(line);
    }

    /// <summary>Uses the built-in word list, and leaves everything that was typed as it is.</summary>
    private void Translate()
    {
        foreach (var l in _lines)
            if (Translations.Find(l.IsMain ? l.Category : l.Sub) is { } t)
            {
                if (l.English.Length == 0) l.English = t.English;
                if (l.German.Length == 0) l.German = t.German;
            }
    }
}

public sealed class NewCategoryWindow : FormWindow
{
    private readonly TextBox _name = new();
    private readonly ComboBox _group;
    public string CategoryName { get; private set; } = "";
    public string Group { get; private set; } = "";

    public NewCategoryWindow(Window owner, string? parent, Dictionary<string, string> groups, Func<string, bool> exists)
        : base(owner, parent == null ? L.T("Add category") : L.F("Add subcategory to {0}", parent), 420)
    {
        _group = new ComboBox { ItemsSource = groups, DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedIndex = 0 };
        Row(L.T("Name"), _name);
        if (parent == null) Row(L.T("Group"), _group);
        AddButton(L.T("Cancel"), Dock.Right, null);
        AddButton(L.T("Add"), Dock.Right, (_, _) =>
        {
            string name = _name.Text.Trim();
            if (name.Length == 0) { Fail(L.T("Enter a name.")); return; }
            if (exists(name)) { Fail(L.T("That name already exists.")); return; }
            (CategoryName, Group) = (name, parent == null ? (string)_group.SelectedValue : "");
            DialogResult = true;
        }).IsDefault = true;
        Loaded += (_, _) => _name.Focus();
    }
}
