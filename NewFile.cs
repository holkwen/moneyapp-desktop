using System.IO;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace MoneyAppDesktop;

/// <summary>Asks for what a new MoneyApp file needs: password, currency and the first account.</summary>
public sealed class NewFileWindow : FormWindow
{
    public const int MinPassword = 12; // as on the phone
    // Amounts are kept in hundredths, so currencies with three decimals are not offered. The same list as in MoneyApp\core.js.
    private static readonly string[] Currencies = ["AUD", "BRL", "CAD", "CHF", "CNY", "CZK", "DKK", "EUR", "GBP", "HKD", "HUF", "ILS", "INR", "JPY", "MXN", "NOK", "NZD", "PLN", "RON", "SEK", "SGD", "TRY", "UAH", "USD", "ZAR"];

    private readonly PasswordBox _password = new(), _again = new();
    private readonly CheckBox _remember = new() { Content = L.T("Remember on this PC"), ToolTip = SavedPassword.HelloOn ? L.T("Protected by Windows Hello") : L.T("Protected by your Windows login"), IsChecked = true };
    private readonly ComboBox _currency = new() { ItemsSource = Currencies, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 100 };
    private readonly TextBox _account = new() { Text = L.T("Bank account") }, _balance = new() { Text = "0" };

    public string Password => _password.Password;
    public bool Remember => _remember.IsChecked == true;
    public string Currency => (string)_currency.SelectedItem;
    public string Account => _account.Text.Trim();
    public decimal Balance { get; private set; }

    public NewFileWindow(Window owner) : base(owner, L.T("New file"), 480)
    {
        _currency.SelectedItem = Currencies.Contains(RegionInfo.CurrentRegion.ISOCurrencySymbol) ? RegionInfo.CurrentRegion.ISOCurrencySymbol : "EUR";
        Intro.Children.Add(Quiet(L.T("The file is encrypted with this password. Nobody can recover it, so keep it in a password manager. If you already use Money on your phone, open its file instead.")));
        Row(L.T("Password"), _password);
        Row(L.T("Again"), _again);
        Row("", _remember);
        Row(L.T("Currency"), _currency);
        Row(L.T("First account"), _account);
        Row(L.T("Balance now"), _balance);
        AddButton(L.T("Cancel"), Dock.Right, null);
        AddButton(L.T("Choose place…"), Dock.Right, (_, _) =>
        {
            if (Password.Length < MinPassword) { Fail(L.F("The password needs at least {0} characters.", MinPassword)); return; }
            if (Password != _again.Password) { Fail(L.T("The two passwords are different.")); return; }
            if (Account.Length == 0) { Fail(L.T("Enter a name for the account.")); return; }
            if (AmountText.ParseSigned(_balance.Text) is not { } balance) { Fail(L.T("Enter the balance, such as 1,234.56 or -20.")); return; }
            Balance = balance;
            DialogResult = true;
        }).IsDefault = true;
        Loaded += (_, _) => _password.Focus();
    }
}

/// <summary>The contents of a new file.</summary>
public static class NewFile
{
    /// <summary>The same categories as on the phone. Without a time of change, so anything the user changes on another device wins.</summary>
    private static readonly (string Name, string Group, string German)[] Starter =
    [
        ("Groceries", "expense", "Lebensmittel"), ("Eating out", "expense", "Essen gehen"), ("Housing", "expense", "Wohnen"), ("Utilities", "expense", "Nebenkosten"),
        ("Transport", "expense", "Verkehr"), ("Health", "expense", "Gesundheit"), ("Clothing", "expense", "Kleidung"), ("Children", "expense", "Kinder"),
        ("Leisure", "expense", "Freizeit"), ("Travel", "expense", "Reisen"), ("Subscriptions", "expense", "Abos"), ("Gifts", "expense", "Geschenke"), ("Other", "expense", "Sonstiges"),
        ("Salary", "income", "Gehalt"), ("Interest", "income", "Zinsen"), ("Other income", "income", "Sonstige Einnahmen"),
        ("Refunds", "refund", "Erstattungen"), ("Investments", "investment", "Geldanlage"), ("Transfer", "transfer", "Umbuchung"),
    ];

    public static JsonObject Create(string currency, string account, decimal balance, string modified) => new()
    {
        ["schema"] = 2, ["currency"] = currency, ["deleted"] = new JsonObject(),
        ["categories"] = new JsonObject(Starter.Select(c => KeyValuePair.Create(c.Name, (JsonNode?)new JsonObject
            { ["group"] = c.Group, ["names"] = new JsonObject { ["de"] = c.German }, ["hidden"] = false, ["modified"] = "" }))),
        ["entries"] = new JsonArray(new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(), ["n"] = 1, ["date"] = "", ["time"] = "", ["cents"] = (long)(Math.Abs(balance) * 100), ["category"] = "", ["subcategory"] = "",
            ["from"] = balance < 0 ? account : "", ["to"] = balance < 0 ? "" : account, ["note"] = "", ["modified"] = modified, ["opening"] = true,
        }),
    };
}
