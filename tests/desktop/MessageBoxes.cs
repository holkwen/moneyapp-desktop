// Part of every test program. Nobody can answer a message box in a test, so one that stays open is reported with its text and ends the test.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

static class MessageBoxes
{
    private delegate bool Each(nint window, nint data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Each each, nint data);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, Each each, nint data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder text, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder text, int size);

    private static string Read(Func<nint, StringBuilder, int, int> what, nint window) { var s = new StringBuilder(2000); what(window, s, s.Capacity); return s.ToString(); }

    private static nint Open()
    {
        nint found = 0;
        EnumWindows((w, _) => { GetWindowThreadProcessId(w, out int process); if (process == Environment.ProcessId && Read(GetClassName, w) == "#32770") found = w; return found == 0; }, 0);
        return found;
    }

    [ModuleInitializer]
    internal static void Watch() => new Thread(() =>
    {
        for (nint before = 0; ; Thread.Sleep(5000))
        {
            nint now = Open();
            if (now != 0 && now == before)
            {
                var texts = new List<string>();
                EnumChildWindows(now, (c, _) => { if (Read(GetWindowText, c) is { Length: > 0 } t) texts.Add(t); return true; }, 0);
                Console.WriteLine("FAIL a message box stayed open: " + string.Join(" | ", texts).ReplaceLineEndings(" "));
                Environment.Exit(1);
            }
            before = now;
        }
    }) { IsBackground = true }.Start();
}
