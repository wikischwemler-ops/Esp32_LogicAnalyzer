using Microsoft.Win32;

namespace Esp32LogicAnalyzer;

/// <summary>
/// Works with WikiHub, the program that updates all others: while it looks for updates, this
/// program does not look by itself. "--version" prints the version for it, without a window.
/// </summary>
public static class WikiHub
{
    public static bool UpdatesUs => Registry.GetValue(@"HKEY_CURRENT_USER\Software\WikiHub", "Updates", 0) is 1;

    public static bool SayVersion(string[] args)
    {
        if (args is not ["--version", ..]) return false;
        Console.Out.WriteLine(typeof(WikiHub).Assembly.GetName().Version!.ToString(3));
        Console.Out.Flush();
        return true;
    }
}
