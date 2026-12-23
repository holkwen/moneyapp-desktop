using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace MoneyAppDesktop;

/// <summary>Which version this is, where it runs from, and where to find more.</summary>
public sealed class AboutWindow : FormWindow
{
    private const string Site = "https://github.com/holkwen/moneyapp-desktop";

    /// <summary>The Version of MoneyAppDesktop.csproj.</summary>
    public static string Version { get; } =
        typeof(AboutWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";

    public AboutWindow(Window owner) : base(owner, L.T("About"), 520)
    {
        var name = new TextBlock { Text = "MoneyApp Desktop", FontSize = 20, FontWeight = FontWeights.SemiBold };
        name.SetResourceReference(TextBlock.ForegroundProperty, "Viz.Ink");
        Intro.Children.Add(name);
        var what = Quiet(L.T("It is a private, open-source hobby project. It is not a bank, a payment service or a shop, and not affiliated with one. It cannot move money."));
        what.Margin = new(0, 6, 0, 10);
        Intro.Children.Add(what);

        string settings = Path.GetDirectoryName(MainWindow.SettingsFile("x"))!;
        Row(L.T("Version"), Value(Version));
        Row(L.T("Program"), Value(Environment.ProcessPath ?? ""));
        Row(L.T("Settings folder"), Link(settings, settings));
        Row(L.T("Website"), Link(Site["https://".Length..], Site));
        Row(L.T("Guide"), Link("GUIDE.md", Site + "/blob/main/GUIDE.md"));
        Row(L.T("License"), Link("MIT, © 2026 holkwen", Site + "/blob/main/LICENSE"));
        AddButton(L.T("Close"), Dock.Right, null).IsDefault = true;
    }

    /// <summary>Text that can be selected and copied, for example into a problem report.</summary>
    private static TextBox Value(string text)
    {
        var box = new TextBox { Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new(0), Padding = new(0), MinHeight = 0, Background = null, Style = null };
        box.SetResourceReference(ForegroundProperty, "Viz.Ink");
        return box;
    }

    private static TextBlock Link(string text, string target)
    {
        var link = new Hyperlink(new Run(text));
        link.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        };
        return new TextBlock(link) { TextWrapping = TextWrapping.Wrap };
    }
}
