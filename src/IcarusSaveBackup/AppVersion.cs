using System.Reflection;

namespace IcarusSaveBackup;

public static class AppVersion
{
    public static string Display { get; } = Read();

    private static string Read()
    {
        var asm = Assembly.GetExecutingAssembly();
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plus = info.IndexOf('+');
            return plus < 0 ? info.Trim() : info[..plus].Trim();
        }

        var version = asm.GetName().Version;
        return version is null ? "1.1.0" : version.ToString(3);
    }
}
