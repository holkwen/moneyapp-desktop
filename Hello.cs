using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Win32.SafeHandles;

namespace MoneyAppDesktop;

/// <summary>A key that Windows only uses after a fingerprint, face or PIN. Encrypting for it needs no confirmation.</summary>
public interface IHelloKey
{
    bool Available { get; }
    /// <summary>Makes a new key in place of an old one. Asks the user.</summary>
    void Create(nint window, string message);
    byte[] Encrypt(byte[] data);
    /// <summary>Asks the user every time.</summary>
    byte[] Decrypt(byte[] data, nint window, string message);
    void Delete();
}

public sealed class HelloCancelledException() : Exception("Windows Hello was cancelled.");

/// <summary>The key is kept by Windows itself, where possible in the PC's security chip (TPM). It cannot be exported.</summary>
public sealed partial class WindowsHelloKey : IHelloKey
{
    private const int Cancelled = unchecked((int)0x80090036), CancelledToo = unchecked((int)0x800704C7), NotSupported = unchecked((int)0x80090029), Pkcs1 = 2;
    private const string AlwaysAsk = "NgcCacheType", AlwaysAskOld = "NgcCacheTypeProperty"; // the name depends on the Windows version
    private static readonly int[] WorthRetrying = [unchecked((int)0x8028008B), unchecked((int)0x80280095), unchecked((int)0x80280159), unchecked((int)0x80098046)];
    private static readonly CngProvider Provider = new("Microsoft Passport Key Storage Provider");

    [LibraryImport("cryptngc.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int NgcGetDefaultDecryptionKeyName(string sid, int reserved1, int reserved2, out string name);
    [LibraryImport("ncrypt.dll")]
    private static partial int NCryptDecrypt(SafeNCryptKeyHandle key, byte[] input, int inputLength, nint padding, byte[] output, int outputLength, out int length, int flags);

    private static string Sid => WindowsIdentity.GetCurrent().User!.Value;
    private static string Name => $"{Sid}//MoneyAppDesktop//backup-password";

    public bool Available
    {
        get
        {
            try { return NgcGetDefaultDecryptionKeyName(Sid, 0, 0, out string name) == 0 && !string.IsNullOrEmpty(name); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
        }
    }

    private static CngProperty Number(string name, int value) => new(name, BitConverter.GetBytes(value), CngPropertyOptions.None);
    private static CngProperty Message(string text) => new("Use Context", Encoding.Unicode.GetBytes(text + "\0"), CngPropertyOptions.None);
    private static CngProperty Window(nint handle) => new("HWND Handle", BitConverter.GetBytes((long)handle), CngPropertyOptions.None);

    public void Create(nint window, string message)
    {
        Translate(() =>
        {
            try { CngKey.Create(CngAlgorithm.Rsa, Name, Settings(AlwaysAsk, window, message)).Dispose(); }
            catch (CryptographicException ex) when (ex.HResult == NotSupported) { CngKey.Create(CngAlgorithm.Rsa, Name, Settings(AlwaysAskOld, window, message)).Dispose(); }
        });
    }

    /// <summary>The usage is given as a plain property: .NET's own setting for it adds a flag that Windows Hello refuses.</summary>
    internal static CngKeyCreationParameters Settings(string alwaysAsk, nint window, string message)
    {
        var settings = new CngKeyCreationParameters { Provider = Provider, KeyCreationOptions = CngKeyCreationOptions.OverwriteExistingKey, KeyUsage = null, ExportPolicy = null };
        foreach (var p in new[] { Number("Length", 2048), Number("Key Usage", (int)(CngKeyUsages.Decryption | CngKeyUsages.Signing)), Number(alwaysAsk, 1), Window(window), Message(message) }) settings.Parameters.Add(p);
        return settings;
    }

    /// <summary>Opens our key, and refuses one that Windows would use without asking: another program could have put it there.</summary>
    private static CngKey Open()
    {
        var key = CngKey.Open(Name, Provider);
        foreach (string property in new[] { AlwaysAsk, AlwaysAskOld })
            try { if (BitConverter.ToInt32(key.GetProperty(property, CngPropertyOptions.None).GetValue() ?? new byte[4]) == 1) return key; }
            catch (CryptographicException) { /* the other name */ }
        key.Dispose();
        throw new CryptographicException("This key does not ask for Windows Hello.");
    }

    public byte[] Encrypt(byte[] data)
    {
        using var key = Open();
        using var rsa = RSA.Create();
        rsa.ImportParameters(PublicPart(key.Export(CngKeyBlobFormat.GenericPublicBlob)));
        return rsa.Encrypt(data, RSAEncryptionPadding.Pkcs1);
    }

    /// <summary>BCRYPT_RSAKEY_BLOB: magic, bits, length of exponent and modulus, two zeros; then exponent and modulus.</summary>
    private static RSAParameters PublicPart(byte[] blob)
    {
        int e = BitConverter.ToInt32(blob, 8), n = BitConverter.ToInt32(blob, 12);
        return new() { Exponent = blob[24..(24 + e)], Modulus = blob[(24 + e)..(24 + e + n)] };
    }

    public byte[] Decrypt(byte[] data, nint window, string message) => Translate(() =>
    {
        for (int attempt = 1; ; attempt++)
        {
            using var key = Open();
            foreach (var p in new[] { Window(window), Message(message), Number("PinCacheIsGestureRequired", 1) }) key.SetProperty(p);
            using var handle = key.Handle;
            var output = new byte[data.Length * 2];
            int status = NCryptDecrypt(handle, data, data.Length, 0, output, output.Length, out int length, Pkcs1);
            if (status == 0) { var result = output[..length]; CryptographicOperations.ZeroMemory(output); return result; }
            if (attempt == 3 || !WorthRetrying.Contains(status)) throw new CryptographicException(status); // the security chip is busy at times
            Thread.Sleep(200);
        }
    });

    public void Delete()
    {
        try { if (CngKey.Exists(Name, Provider)) { using var key = CngKey.Open(Name, Provider); key.Delete(); } }
        catch (CryptographicException) { /* without the file it protects nothing any more */ }
    }

    private static void Translate(Action run) => Translate(() => { run(); return 0; });
    private static T Translate<T>(Func<T> run)
    {
        try { return run(); }
        catch (CryptographicException ex) when (ex.HResult is Cancelled or CancelledToo) { throw new HelloCancelledException(); }
    }
}

/// <summary>Remembers the backup password: encrypted by Windows for the current user, or so that only Windows Hello can open it.</summary>
public static class SavedPassword
{
    /// <summary>Tests replace this, as nobody can confirm there.</summary>
    public static IHelloKey Hello { get; set; } = new WindowsHelloKey();

    private static string Plain => MainWindow.SettingsFile("backup-password.bin");
    private static string Guarded => MainWindow.SettingsFile("backup-password-hello.bin");
    public static bool HelloOn => File.Exists(Guarded);

    private static bool IsExpected(Exception ex) => ex is IOException or UnauthorizedAccessException or CryptographicException;

    /// <summary>The password saved without Windows Hello.</summary>
    public static string? Read()
    {
        try { return !HelloOn && File.Exists(Plain) ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(Plain), null, DataProtectionScope.CurrentUser)) : null; }
        catch (Exception ex) when (IsExpected(ex)) { return null; }
    }

    /// <summary>The saved password, after Windows Hello if that is on. Null if there is none or it was not confirmed; then the user types it.</summary>
    public static string? Read(Window owner)
    {
        if (!HelloOn) return Read();
        try
        {
            string password = Unlock(owner, L.T("Open your MoneyApp data"));
            File.Delete(Plain); // in case turning it on was interrupted just before this
            return password;
        }
        catch (Exception ex) when (IsExpected(ex) || ex is HelloCancelledException) { return null; }
    }

    private static string Unlock(Window owner, string message)
    {
        var data = ProtectedData.Unprotect(File.ReadAllBytes(Guarded), null, DataProtectionScope.CurrentUser);
        return HelloWindow.Run(owner, window => Open(data, window, message));
    }

    /// <summary>While Windows Hello is on, a password is never saved in the weaker way.</summary>
    public static void Write(string password)
    {
        try { if (HelloOn) Save(Guarded, Seal(password)); else Save(Plain, Encoding.UTF8.GetBytes(password)); }
        catch (Exception ex) when (IsExpected(ex)) { /* it will be asked for again */ }
    }

    /// <summary>Encrypted by Windows for the current user.</summary>
    internal static void Save(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path + ".new", ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser));
        File.Move(path + ".new", path, true);
    }

    // version 1: length of the encrypted key (2 bytes), that key, nonce (12), tag (16), and the password encrypted with the key
    private static byte[] Seal(string password)
    {
        byte[] key = RandomNumberGenerator.GetBytes(32), nonce = RandomNumberGenerator.GetBytes(12), tag = new byte[16], text = Encoding.UTF8.GetBytes(password), sealedText = new byte[text.Length];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, text, sealedText, tag);
        var wrapped = Hello.Encrypt(key);
        return [1, .. BitConverter.GetBytes((ushort)wrapped.Length), .. wrapped, .. nonce, .. tag, .. sealedText];
    }

    private static string Open(byte[] data, nint window, string message)
    {
        if (data.Length < 3 || data[0] != 1 || data.Length < 31 + BitConverter.ToUInt16(data, 1)) throw new CryptographicException("The saved password is damaged.");
        int at = 3 + BitConverter.ToUInt16(data, 1);
        var key = Hello.Decrypt(data[3..at], window, message);
        if (key.Length != 32) throw new CryptographicException("The saved password is damaged.");
        var text = new byte[data.Length - at - 28];
        using (var aes = new AesGcm(key, 16)) aes.Decrypt(data.AsSpan(at, 12), data.AsSpan(at + 28), data.AsSpan(at + 12, 16), text);
        return Encoding.UTF8.GetString(text);
    }

    /// <summary>Asks twice: to make the key, and to prove that it opens the password. Only then is the old copy deleted.</summary>
    public static void TurnOn(Window owner, string password)
    {
        try
        {
            var data = HelloWindow.Run(owner, window =>
            {
                string step = "making the key";
                try
                {
                    Hello.Create(window, "Protect your MoneyApp password");
                    step = "encrypting the password";
                    var made = Seal(password);
                    step = "checking that it can be opened";
                    return Open(made, window, "Confirm once more to check that it works") == password ? made : throw new CryptographicException("The check did not give back the password.");
                }
                catch (CryptographicException ex) { throw new CryptographicException($"Problem while {step}: {ex.Message} ({ex.HResult:X8})"); }
            });
            Save(Guarded, data);
            File.Delete(Plain);
        }
        catch { File.Delete(Guarded); Hello.Delete(); throw; }
    }

    /// <summary>Needs a confirmation, too, so that nobody else can turn it off.</summary>
    public static void TurnOff(Window owner)
    {
        string password = Unlock(owner, L.T("Turn off Windows Hello for MoneyApp"));
        Save(Plain, Encoding.UTF8.GetBytes(password));
        Forget();
    }

    /// <summary>For a key that no longer works, for example after Windows Hello was set up again. The password has to be typed next time.</summary>
    public static void Forget()
    {
        File.Delete(Guarded);
        Hello.Delete();
    }
}

/// <summary>Shown while Windows asks, so that this program stays responsive and the question appears in front of it.</summary>
public sealed class HelloWindow : Window
{
    private bool _done;

    private HelloWindow(Window owner)
    {
        (Owner, Title, Width, SizeToContent, ResizeMode, WindowStartupLocation, ShowInTaskbar) = (owner, "Windows Hello", 380, SizeToContent.Height, ResizeMode.NoResize, WindowStartupLocation.CenterOwner, false);
        Content = new TextBlock { Text = L.T("Waiting for Windows Hello…\n\nIf you cancel there, you can type the password instead."), TextWrapping = TextWrapping.Wrap, Margin = new(20) };
    }

    protected override void OnClosing(CancelEventArgs e) { e.Cancel = !_done; base.OnClosing(e); }

    public static T Run<T>(Window owner, Func<nint, T> work)
    {
        var dialog = new HelloWindow(owner);
        Task<T>? task = null;
        dialog.ContentRendered += async (_, _) =>
        {
            nint handle = new WindowInteropHelper(dialog).Handle;
            task = Task.Run(() => work(handle));
            await Task.WhenAny(task);
            dialog._done = true;
            dialog.Close();
        };
        dialog.ShowDialog();
        return task!.GetAwaiter().GetResult();
    }
}

/// <summary>Turns Windows Hello on and off.</summary>
public sealed class SecurityWindow : Window
{
    private readonly string? _password;
    private readonly TextBlock _state = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 10) };
    private readonly TextBlock _problem = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Button _switch = new() { MinWidth = 90, Margin = new(0, 0, 8, 0) };
    private readonly Button _forget = new() { Content = L.T("Forget the saved password"), Margin = new(0, 0, 8, 0), Visibility = Visibility.Collapsed };

    public SecurityWindow(Window owner, string? password)
    {
        _password = password;
        (Owner, Title, Width, SizeToContent, ResizeMode, WindowStartupLocation, ShowInTaskbar, FontFamily, FontSize) =
            (owner, L.T("Security"), 500, SizeToContent.Height, ResizeMode.NoResize, WindowStartupLocation.CenterOwner, false, owner.FontFamily, owner.FontSize);
        _problem.SetResourceReference(TextBlock.ForegroundProperty, "Viz.Bad");
        _switch.Click += (_, _) => Switch();
        _forget.Click += (_, _) => { SavedPassword.Forget(); Say(""); Refresh(); };
        TextBlock Text(string text) { var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 10) }; t.SetResourceReference(TextBlock.ForegroundProperty, "Viz.Ink2"); return t; }
        Content = new StackPanel
        {
            Margin = new(20),
            Children =
            {
                _state,
                Text(L.T("With Windows Hello, opening your data on this PC needs your fingerprint, face or PIN. If that does not work, you can always type the password instead, so keep it in your password manager.")),
                Text(L.T("It protects opening the file. While the app is open, anyone at this PC can see your data, so lock Windows (Windows key + L) when you leave.")),
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 6, 0, 0), Children = { _forget, _switch, new Button { Content = L.T("Close"), IsCancel = true, MinWidth = 90 } } },
                _problem,
            },
        };
        Refresh();
    }

    private void Say(string text) => (_problem.Text, _problem.Visibility) = (text, text.Length > 0 ? Visibility.Visible : Visibility.Collapsed);

    private void Refresh()
    {
        bool on = SavedPassword.HelloOn;
        _state.Text = on ? L.T("Windows Hello is on.") : L.T("Windows Hello is off. A saved password opens without a question while you are signed in to Windows.");
        _switch.Content = on ? L.T("Turn off") : L.T("Turn on");
        _forget.Visibility = Visibility.Collapsed;
        _switch.IsEnabled = on || (_password != null && SavedPassword.Hello.Available);
        if (!on && !SavedPassword.Hello.Available) Say(L.T("Windows Hello is not set up on this PC. You can do that in Windows Settings > Accounts > Sign-in options."));
        else if (!on && _password == null) Say(L.T("Open your MoneyApp file first."));
    }

    private void Switch()
    {
        Say("");
        bool on = SavedPassword.HelloOn, broken = false;
        try { if (on) SavedPassword.TurnOff(this); else SavedPassword.TurnOn(this, _password!); }
        catch (HelloCancelledException) { Say(on ? L.T("Cancelled. Windows Hello stays on.") : L.T("Cancelled. Nothing was changed.")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Say(on ? L.T("Windows Hello could not open the saved password. If it was set up again, forget the saved password; the app then asks for it next time.") + $"\n{ex.Message}" : L.T("Windows Hello could not be turned on. Nothing was changed.") + $"\n{ex.Message}");
            broken = on;
        }
        Refresh();
        if (broken) _forget.Visibility = Visibility.Visible;
    }
}
