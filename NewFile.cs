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
    // The first set of categories in every language of the app: English name|group|then one name per language after English in
    // L.Languages. The same table is in MoneyApp\core.js; tests/phone/new-file.mjs checks that both agree.
    // STARTER TABLE BEGIN
    private const string StarterTable = """
Groceries|expense|Lebensmittel|Courses|Alimentación|Spesa|Supermercado|Boodschappen|Zakupy spożywcze|Продукти|Potraviny|Matvaror|Dagligvarer|Dagligvarer|Ruokaostokset|Alimente|Élelmiszer|Τρόφιμα|Market
Eating out|expense|Essen gehen|Restaurants|Restaurantes|Ristoranti|Restaurantes|Uit eten|Jedzenie na mieście|Кафе й ресторани|Stravování|Restaurang|Restaurant|Spise ute|Ravintolat|Restaurante|Étterem|Φαγητό έξω|Dışarıda yemek
Housing|expense|Wohnen|Logement|Vivienda|Casa|Habitação|Wonen|Mieszkanie|Житло|Bydlení|Boende|Bolig|Bolig|Asuminen|Locuință|Lakhatás|Στέγαση|Konut
Utilities|expense|Nebenkosten|Charges|Suministros|Utenze|Contas da casa|Vaste lasten|Media|Комунальні послуги|Energie|Driftkostnader|Forsyning|Strøm og avgifter|Sähkö ja vesi|Utilități|Rezsi|Λογαριασμοί|Faturalar
Transport|expense|Verkehr|Transport|Transporte|Trasporti|Transportes|Vervoer|Transport|Транспорт|Doprava|Transport|Transport|Transport|Liikenne|Transport|Közlekedés|Μετακινήσεις|Ulaşım
Health|expense|Gesundheit|Santé|Salud|Salute|Saúde|Gezondheid|Zdrowie|Здоров'я|Zdraví|Hälsa|Sundhed|Helse|Terveys|Sănătate|Egészség|Υγεία|Sağlık
Clothing|expense|Kleidung|Vêtements|Ropa|Abbigliamento|Vestuário|Kleding|Odzież|Одяг|Oblečení|Kläder|Tøj|Klær|Vaatteet|Îmbrăcăminte|Ruházat|Ένδυση|Giyim
Children|expense|Kinder|Enfants|Hijos|Figli|Filhos|Kinderen|Dzieci|Діти|Děti|Barn|Børn|Barn|Lapset|Copii|Gyerekek|Παιδιά|Çocuklar
Leisure|expense|Freizeit|Loisirs|Ocio|Tempo libero|Lazer|Vrije tijd|Rozrywka|Дозвілля|Volný čas|Fritid|Fritid|Fritid|Vapaa-aika|Timp liber|Szabadidő|Ψυχαγωγία|Eğlence
Travel|expense|Reisen|Voyages|Viajes|Viaggi|Viagens|Reizen|Podróże|Подорожі|Cestování|Resor|Rejser|Reiser|Matkat|Călătorii|Utazás|Ταξίδια|Seyahat
Subscriptions|expense|Abos|Abonnements|Suscripciones|Abbonamenti|Assinaturas|Abonnementen|Subskrypcje|Підписки|Předplatné|Prenumerationer|Abonnementer|Abonnementer|Tilaukset|Abonamente|Előfizetések|Συνδρομές|Abonelikler
Gifts|expense|Geschenke|Cadeaux|Regalos|Regali|Presentes|Cadeaus|Prezenty|Подарунки|Dárky|Presenter|Gaver|Gaver|Lahjat|Cadouri|Ajándékok|Δώρα|Hediyeler
Other|expense|Sonstiges|Autres|Otros|Altro|Outros|Overig|Inne|Інше|Ostatní|Övrigt|Andet|Annet|Muut|Altele|Egyéb|Άλλα|Diğer
Salary|income|Gehalt|Salaire|Nómina|Stipendio|Salário|Salaris|Wynagrodzenie|Зарплата|Mzda|Lön|Løn|Lønn|Palkka|Salariu|Fizetés|Μισθός|Maaş
Interest|income|Zinsen|Intérêts|Intereses|Interessi|Juros|Rente|Odsetki|Відсотки|Úroky|Ränta|Renter|Renter|Korot|Dobânzi|Kamat|Τόκοι|Faiz
Other income|income|Sonstige Einnahmen|Autres revenus|Otros ingresos|Altre entrate|Outros rendimentos|Overige inkomsten|Inne przychody|Інші доходи|Ostatní příjmy|Övriga inkomster|Anden indkomst|Andre inntekter|Muut tulot|Alte venituri|Egyéb bevétel|Άλλα έσοδα|Diğer gelirler
Refunds|refund|Erstattungen|Remboursements|Reembolsos|Rimborsi|Reembolsos|Terugbetalingen|Zwroty|Повернення|Vratky|Återbetalningar|Refusioner|Refusjoner|Palautukset|Rambursări|Visszatérítések|Επιστροφές|İadeler
Investments|investment|Geldanlage|Investissements|Inversiones|Investimenti|Investimentos|Beleggingen|Inwestycje|Інвестиції|Investice|Investeringar|Investeringer|Investeringer|Sijoitukset|Investiții|Befektetések|Επενδύσεις|Yatırımlar
Transfer|transfer|Umbuchung|Virement|Transferencia|Trasferimento|Transferência|Overboeking|Przelew|Переказ|Převod|Överföring|Overførsel|Overføring|Siirto|Transfer|Átvezetés|Μεταφορά|Transfer
""";
    // STARTER TABLE END

    private static readonly string[][] StarterRows = StarterTable.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => l.Split('|')).ToArray();

    /// <summary>The same categories as on the phone. Without a time of change, so anything the user changes on another device wins.</summary>
    private static readonly (string Name, string Group, string German)[] Starter = StarterRows.Select(r => (r[0], r[1], r[2])).ToArray();

    private static readonly Dictionary<string, Dictionary<string, string>> StarterNames = StarterRows.ToDictionary(r => r[0],
        r => L.Languages.Select((l, i) => (l.Code, Name: i == 0 ? r[0] : r[i + 1])).ToDictionary(x => x.Code, x => x.Name));

    /// <summary>A starter category's name in a language, or null if the category is not one of them.</summary>
    public static string? StarterName(string category, string language) =>
        StarterNames.TryGetValue(category, out var names) && names.TryGetValue(language, out var name) ? name : null;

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
