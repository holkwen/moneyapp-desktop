using System.Globalization;
using System.Windows;
using System.Windows.Markup;

namespace MoneyAppDesktop;

public partial class App : Application
{
    static App() =>
        // WPF formats bindings as en-US unless told to use the Windows regional settings
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag)));

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        L.Init();
        Theme.Apply(this);
        var window = new MainWindow();
        window.Show();
        window.OpenInitial(e.Args.FirstOrDefault());
    }
}
