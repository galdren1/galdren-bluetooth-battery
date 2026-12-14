using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

internal sealed class DesktopSettings
{
    public string Language { get; set; } = "system";
    public string Theme { get; set; } = "system";
    public bool Taskbar { get; set; } = true;
    public bool Alerts { get; set; } = true;
    public int Low { get; set; } = 20;
    public int Critical { get; set; } = 10;

    public bool Russian => Language == "ru" ||
        (Language != "en" && CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru");
    public string Text(string en, string ru) => Russian ? ru : en;
    public bool Dark => Theme == "dark" || (Theme != "light" &&
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme", 1) is 0);

    private static string PathFor(string product) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GALDREN STUDIO", product, "settings.json");

    internal static DesktopSettings Load(string product)
    {
        try { return JsonSerializer.Deserialize<DesktopSettings>(File.ReadAllText(PathFor(product))) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    internal void Save(string product)
    {
        string path = PathFor(product);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this));
        File.Move(temporary, path, overwrite: true);
    }

    internal static bool StartsWithWindows(string product) => File.Exists(StartupLink(product));

    internal static void SetStartWithWindows(string product, bool enable)
    {
        string path = StartupLink(product);
        if (!enable)
        {
            File.Delete(path);
            return;
        }
        if (File.Exists(path)) return;
        var shellType = Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!;
        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic link = shell.CreateShortcut(path);
            try
            {
                link.TargetPath = Environment.ProcessPath!;
                link.WorkingDirectory = Path.GetDirectoryName(Environment.ProcessPath!)!;
                link.Arguments = "--background";
                link.Save();
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    private static string StartupLink(string product) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Startup), product + ".lnk");
}

internal static class Releases
{
    internal static Version Current => Assembly.GetExecutingAssembly().GetName().Version ?? new(1, 0, 0);
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    internal static async Task<Version?> LatestAsync(string repository, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.github.com/repos/galdren1/{repository}/releases/latest");
        request.Headers.UserAgent.ParseAdd("GaldrenDesktop/" + Current.ToString(3));
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: deadline.Token);
        var release = document.RootElement;
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return null;
        return ParseTag(release.GetProperty("tag_name").GetString());
    }

    internal static Version? ParseTag(string? tag) =>
        tag is { Length: > 1 } && tag[0] == 'v' && Version.TryParse(tag[1..], out var version) &&
        version.Build >= 0 && version.Revision < 0 && tag == $"v{version.ToString(3)}"
            ? new Version(version.Major, version.Minor, version.Build, 0) : null;

    internal static void Open(string repository) => Process.Start(new ProcessStartInfo(
        $"https://github.com/galdren1/{repository}/releases/latest") { UseShellExecute = true });
}
