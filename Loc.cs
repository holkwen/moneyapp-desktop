using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows.Data;
using System.Windows.Markup;

namespace MoneyAppDesktop;

public sealed record UiLanguage(string Code, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// UI localization for 18 European languages (excluding Russian).
/// Translations live in embedded JSON files under locales/{code}.json, keyed by the English text.
/// </summary>
public static class L
{
    private static readonly string SettingPath = MainWindow.SettingsFile("ui-language.txt");
    private static Dictionary<string, string> _strings = [];

    public static readonly UiLanguage[] Languages =
    [
        new("en", "English"),
        new("de", "Deutsch"),
        new("fr", "Français"),
        new("es", "Español"),
        new("it", "Italiano"),
        new("pt", "Português"),
        new("nl", "Nederlands"),
        new("pl", "Polski"),
        new("uk", "Українська"),
        new("cs", "Čeština"),
        new("sv", "Svenska"),
        new("da", "Dansk"),
        new("no", "Norsk"),
        new("fi", "Suomi"),
        new("ro", "Română"),
        new("hu", "Magyar"),
        new("el", "Ελληνικά"),
        new("tr", "Türkçe"),
    ];

    private static readonly HashSet<string> Supported = Languages.Select(l => l.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Active two-letter language code (always one of <see cref="Languages"/>).</summary>
    public static string Code { get; private set; } = "en";

    /// <summary>Saved user choice: "" for automatic (Windows language), or a code in <see cref="Languages"/>.</summary>
    public static string SavedChoice { get; private set; } = "";

    public static event Action? Changed;

    public static string Detect(CultureInfo? culture = null)
    {
        string iso = (culture ?? CultureInfo.CurrentUICulture).TwoLetterISOLanguageName.ToLowerInvariant();
        if (iso is "nb" or "nn") iso = "no";
        return Supported.Contains(iso) ? iso : "en";
    }

    private static bool _initialized;

    public static void EnsureInit()
    {
        if (!_initialized) Init();
    }

    public static void Init()
    {
        _initialized = true;
        string? env = Environment.GetEnvironmentVariable("MONEYAPP_DESKTOP_LANGUAGE");
        if (!string.IsNullOrWhiteSpace(env))
        {
            Set(env.Trim(), save: false);
            return;
        }
        string saved = "";
        try { if (File.Exists(SettingPath)) saved = File.ReadAllText(SettingPath).Trim().ToLowerInvariant(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Set(saved, save: false);
    }

    /// <summary>Switches the UI language. Pass "" or "auto" to follow the Windows UI language.</summary>
    public static void Set(string choice, bool save = true)
    {
        string norm = choice.Trim().ToLowerInvariant();
        if (norm == "auto") norm = "";
        if (norm.Length > 0 && !Supported.Contains(norm)) norm = "";
        SavedChoice = norm;
        string active = norm.Length > 0 ? norm : Detect();
        Code = active;
        _strings = Load(active);

        if (save)
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(SettingPath)!); File.WriteAllText(SettingPath, SavedChoice); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        LocSource.Instance.NotifyAll();
        Changed?.Invoke();
    }

    public static Dictionary<string, string> Load(string code)
    {
        if (code == "en") return [];
        string res = $"MoneyAppDesktop.locales.{code}.json";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(res);
        if (stream == null) return [];
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [];
    }

    public static string T(string en) => _strings.TryGetValue(en, out var value) && value.Length > 0 ? value : en;

    public static string F(string en, params object[] args) => string.Format(CultureInfo.CurrentCulture, T(en), args);
}

public sealed class LocSource : INotifyPropertyChanged
{
    public static LocSource Instance { get; } = new();
    public int Tick { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;
    public void NotifyAll() { Tick++; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Tick))); }
}

public sealed class LocConverter : IValueConverter
{
    public static LocConverter Instance { get; } = new();
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => L.T((string)parameter);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>WPF markup extension for live-updating localized strings: {local:T 'Overview'}.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension(string key) : MarkupExtension
{
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding(nameof(LocSource.Tick))
        {
            Source = LocSource.Instance,
            Mode = BindingMode.OneWay,
            Converter = LocConverter.Instance,
            ConverterParameter = Key,
        }.ProvideValue(serviceProvider);
}
