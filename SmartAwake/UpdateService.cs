using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace SmartAwake;

/// <summary>A release advertised by the update feed.</summary>
public sealed record UpdateInfo(Version Version, Uri DownloadUrl, string Sha256, string Notes, Uri? PageUrl);

/// <summary>
/// Checks <see cref="FeedUrl"/> for a newer release, downloads its installer
/// with SHA-256 verification, and launches it for an in-place upgrade.
/// Feed format: <c>{ "version": "3.0.0", "url": "https://…/Setup.exe",
/// "sha256": "…", "notes": "…", "page": "https://…", "signature": "…" }</c> (notes/page optional).
/// The signature is an ECDSA P-256 signature (see <see cref="GetSignedPayload"/>) made
/// offline by SmartAwake.FeedSigner, so a compromised web server can't point
/// the app at a different installer: the hash is only trusted once the signature is.
/// </summary>
public static class UpdateService
{
    public static readonly Uri FeedUrl = new("https://holostack.in/smartawake/latest.json");

    // SubjectPublicKeyInfo (base64 DER) of the release signing keys. Add the new key
    // here before retiring an old one, so feeds signed with either stay valid.
    internal static readonly string[] TrustedFeedKeys =
    [
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEKlfiD1uNhoIGs4qemxOgfeLYzNM7F+O9XnAuOxQ7cdEKKlt3P88CE/Adlw6kjWyfU71jxo45OvVqTYzMWSyTgg=="
    ];

    // Inno Setup's uninstall key is "<AppId>_is1"; AppId is pinned in installer.iss.
    private const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Smart Awake_is1";

    // Declared before Http: static initializers run in order, and the client's User-Agent uses it.
    public static Version CurrentVersion { get; } = Normalize(Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0));

    private static readonly HttpClient Http = CreateClient();

    /// <summary>Returns the advertised release when it is newer than this build, otherwise null.</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));

        string json;
        try
        {
            json = await Http.GetStringAsync(FeedUrl, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("The update server didn't respond in time.");
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException($"Couldn't reach the update server ({ex.StatusCode?.ToString() ?? ex.HttpRequestError.ToString()}).");
        }

        var update = Parse(json);
        return update.Version > CurrentVersion ? update : null;
    }

    public static UpdateInfo Parse(string json) => Parse(json, TrustedFeedKeys);

    internal static UpdateInfo Parse(string json, IReadOnlyList<string> trustedKeys)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            VerifySignature(root, trustedKeys);

            var versionText = root.GetProperty("version").GetString();
            if (!Version.TryParse(versionText, out var version))
                throw new FormatException($"invalid version '{versionText}'");

            var url = RequireHttps(root.GetProperty("url").GetString(), "url");
            var sha256 = root.GetProperty("sha256").GetString() ?? string.Empty;
            if (sha256.Length != 64 || !sha256.All(Uri.IsHexDigit))
                throw new FormatException("sha256 must be 64 hex characters");

            var notes = root.TryGetProperty("notes", out var n) ? n.GetString() ?? string.Empty : string.Empty;
            var page = root.TryGetProperty("page", out var p) && p.GetString() is { Length: > 0 } pageText
                ? RequireHttps(pageText, "page")
                : null;

            return new UpdateInfo(Normalize(version), url, sha256, notes.Trim(), page);
        }
        catch (FeedSignatureException)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidOperationException($"The update information is malformed: {ex.Message}");
        }
    }

    /// <summary>
    /// The exact bytes the feed signature covers: every field the app acts on, one per
    /// line, with free-text notes last so their line breaks can't shift another field.
    /// </summary>
    internal static byte[] GetSignedPayload(JsonElement root)
    {
        static string Field(JsonElement root, string name, bool required)
        {
            var element = required ? root.GetProperty(name) : root.TryGetProperty(name, out var optional) ? optional : default;
            var value = element.ValueKind == JsonValueKind.Undefined ? string.Empty : element.GetString() ?? string.Empty;
            if (name != "notes" && value.AsSpan().IndexOfAny('\r', '\n') >= 0)
                throw new FormatException($"{name} must be a single line");
            return value;
        }

        return Encoding.UTF8.GetBytes(
            "SmartAwake update feed v1\n" +
            $"version={Field(root, "version", true)}\n" +
            $"url={Field(root, "url", true)}\n" +
            $"sha256={Field(root, "sha256", true)}\n" +
            $"page={Field(root, "page", false)}\n" +
            $"notes={Field(root, "notes", false)}");
    }

    private sealed class FeedSignatureException(string message) : InvalidOperationException(message);

    private static void VerifySignature(JsonElement root, IReadOnlyList<string> trustedKeys)
    {
        if (!root.TryGetProperty("signature", out var element) || element.GetString() is not { Length: > 0 } text)
            throw new FeedSignatureException("The update information isn't signed, so it was ignored.");

        var payload = GetSignedPayload(root);
        byte[] signature;
        try { signature = Convert.FromBase64String(text); }
        catch (FormatException) { throw new FeedSignatureException("The update information failed its signature check, so it was ignored."); }

        foreach (var key in trustedKeys)
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
            if (ecdsa.VerifyData(payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                return;
        }

        throw new FeedSignatureException("The update information failed its signature check, so it was ignored.");
    }

    /// <summary>
    /// Downloads the installer to a temp folder, verifying its SHA-256 before
    /// it is given its final name. Returns the verified installer path.
    /// </summary>
    public static async Task<string> DownloadAsync(UpdateInfo update, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(Path.GetTempPath(), "SmartAwake", "Updates");
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, $"SmartAwake_Setup_{update.Version}.exe");
        var partial = target + ".part";

        try
        {
            using var response = await Http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength;

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var destination = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long received = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    received += read;
                    if (total > 0) progress?.Report((double)received / total.Value);
                }
            }

            var actual = Convert.ToHexString(hash.GetHashAndReset());
            if (!actual.Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The downloaded installer failed its integrity check, so it wasn't run.");

            File.Move(partial, target, overwrite: true);
            return target;
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException($"The download failed ({ex.StatusCode?.ToString() ?? ex.HttpRequestError.ToString()}).");
        }
        finally
        {
            try { File.Delete(partial); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Runs the installer silently. It closes this app if still running
    /// (Restart Manager), upgrades in place, and relaunches the app.
    /// The file is re-hashed while held open with write/delete sharing denied,
    /// and stays locked until Windows has started it, so another program can't
    /// swap it between the integrity check and launch.
    /// </summary>
    public static void LaunchInstaller(UpdateInfo update, string installerPath)
    {
        using var locked = new FileStream(installerPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var actual = Convert.ToHexString(SHA256.HashData(locked));
        if (!actual.Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The downloaded installer failed its integrity check, so it wasn't run.");

        using var process = Process.Start(new ProcessStartInfo(installerPath)
        {
            Arguments = "/SILENT /SP- /SUPPRESSMSGBOXES /CLOSEAPPLICATIONS /NORESTART",
            UseShellExecute = true
        });
    }

    /// <summary>
    /// True when this exe lives in the folder the installer registered. Portable
    /// copies are updated by downloading a new zip rather than running setup.
    /// </summary>
    public static bool IsInstalledCopy()
    {
        var running = TrimDirectory(AppContext.BaseDirectory);
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using var key = root.OpenSubKey(UninstallKeyPath);
                if (key?.GetValue("InstallLocation") is string location &&
                    string.Equals(TrimDirectory(location), running, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                // Unreadable hive — fall through and treat as portable.
            }
        }

        return false;
    }

    public static void OpenInBrowser(Uri uri)
    {
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    private static HttpClient CreateClient()
    {
        // No overall timeout: the installer is ~75 MB. The feed request applies its own.
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"SmartAwake/{CurrentVersion}");
        return client;
    }

    private static Uri RequireHttps(string? value, string field)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new FormatException($"{field} must be an https URL");
        return uri;
    }

    // Compare major.minor.build only: assembly versions carry a 4th part ("2.4.0.0")
    // that would otherwise make them sort above the feed's "2.4.0".
    private static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(version.Build, 0));

    private static string TrimDirectory(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
