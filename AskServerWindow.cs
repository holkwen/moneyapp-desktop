using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;

namespace MoneyAppDesktop;

/// <summary>Chooses the program on this PC that runs the language model.</summary>
public sealed class AskServerWindow : FormWindow
{
    private readonly ComboBox _program = new() { ItemsSource = new[] { AssistantSettings.LmStudio, AssistantSettings.Strata } };
    private readonly TextBox _port = new() { Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly PasswordBox _key = new();

    public AskServerWindow(Window owner, AssistantSettings settings) : base(owner, L.T("Language model"), 480)
    {
        Row(L.T("Program"), _program);
        Row(L.T("Port"), _port);
        var keyLabel = Row(L.T("API key"), _key);
        var hint = Quiet(L.T("Strata creates the API key on its Serving page. MoneyApp stores it encrypted by Windows for your user account. Leave it empty if Strata does not ask for one."));
        Row("", hint);
        _key.Password = AssistantSettings.ReadKey();
        _program.SelectionChanged += (_, _) =>
        {
            bool strata = (string)_program.SelectedItem == AssistantSettings.Strata;
            _port.Text = (strata ? settings.StrataPort : settings.Port).ToString(CultureInfo.InvariantCulture);
            keyLabel.Visibility = _key.Visibility = hint.Visibility = strata ? Visibility.Visible : Visibility.Collapsed;
        };
        _program.SelectedItem = settings.Name;

        AddButton(L.T("Cancel"), Dock.Right, null);
        AddButton(L.T("Save"), Dock.Right, (_, _) =>
        {
            if (!int.TryParse(_port.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port is < 1 or > 65535) { Fail(L.T("Enter a port from 1 to 65535.")); return; }
            bool strata = (string)_program.SelectedItem == AssistantSettings.Strata;
            string key = _key.Password.Trim();
            if (strata)
            {
                if (key.Any(c => c is <= ' ' or > '~')) { Fail(L.T("API keys cannot contain spaces.")); return; }
                try { AssistantSettings.SaveKey(key); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { Fail(ex.Message); return; }
                settings.StrataPort = port;
            }
            else settings.Port = port;
            settings.Server = strata ? AssistantSettings.Strata : "";
            DialogResult = true;
        }).IsDefault = true;
    }
}
