using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SmartAwake;

/// <summary>
/// Loads and saves <c>settings.json</c> with an HMAC-SHA256 signature in <c>settings.json.sig</c>.
/// The HMAC key is 32 random bytes kept in <c>settings.key</c>, encrypted with DPAPI for the
/// current Windows user. That rejects settings edited by other programs or accounts, planted
/// in another folder, or copied from another user or PC. It can't stop malware already running
/// as this user (DPAPI decrypts for any of the user's processes), and isn't meant to.
/// </summary>
public sealed class AppSettingsStore
{
    private const string KeyFileName = "settings.key";
    private static readonly byte[] KeyEntropy = Encoding.UTF8.GetBytes("SmartAwake settings HMAC key v2");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string[] _settingsPaths;
    private string _settingsPath;
    private string? _lastSavedJson;

    public AppSettingsStore()
        : this(DefaultDirectories())
    {
    }

    /// <summary>Uses the given folders, in priority order (tests use temporary folders).</summary>
    public AppSettingsStore(IEnumerable<string> directories)
    {
        _settingsPaths = directories
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(d => Path.Combine(Path.GetFullPath(d), "settings.json"))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (_settingsPaths.Length == 0) throw new ArgumentException("At least one settings folder is required.", nameof(directories));
        _settingsPath = _settingsPaths[0];
    }

    /// <summary>
    /// Per-user folders first, then a portable folder beside the exe. The working
    /// directory is deliberately never used: it can be any folder the app was started from.
    /// </summary>
    public static string[] DefaultDirectories() =>
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SmartAwake"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SmartAwake"),
        Path.Combine(AppContext.BaseDirectory, "SmartAwakeData")
    ];

    public SmartAwakeSettings Load()
    {
        foreach (var path in _settingsPaths)
        {
            try
            {
                if (!File.Exists(path))
                {
                    continue;
                }

                var json = File.ReadAllText(path);
                var sigPath = path + ".sig";
                var hasSig = File.Exists(sigPath);
                if (!hasSig && !File.Exists(sigPath + ".tmp"))
                {
                    Console.WriteLine($"[Settings] Ignoring unsigned settings at '{path}'.");
                    continue;
                }

                var storedSig = hasSig ? File.ReadAllText(sigPath).Trim() : string.Empty;
                var directory = Path.GetDirectoryName(path)!;
                var key = TryReadKey(directory);
                var trusted = key is not null && SignatureMatches(storedSig, ComputeHmac(key, json));

                // Interrupted save: the new settings were renamed into place but their
                // signature wasn't yet. It passes the same key check, so finish the save.
                if (!trusted && key is not null && TryFinishInterruptedSave(sigPath, ComputeHmac(key, json)))
                {
                    trusted = true;
                    Console.WriteLine($"[Settings] Finished an interrupted save of '{path}'.");
                }

                // One-time migration: releases before 3.0 signed with a key derived from
                // public machine/user names. Accept that only while this folder has no
                // DPAPI key yet, then re-sign immediately so the legacy path closes.
                var legacy = !trusted && !File.Exists(Path.Combine(directory, KeyFileName)) &&
                             SignatureMatches(storedSig, ComputeHmac(LegacyKey(), json));

                if (!trusted && !legacy)
                {
                    Console.WriteLine($"[Settings] WARNING: Signature check failed for '{path}'. Using defaults.");
                    continue;
                }

                var loaded = JsonSerializer.Deserialize<SmartAwakeSettings>(json, JsonOptions);
                _settingsPath = path;
                if (legacy && TryWrite(path, json))
                {
                    Console.WriteLine($"[Settings] Re-signed '{path}' with a per-user key.");
                }

                return loaded ?? new SmartAwakeSettings();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Settings] Load failed for '{path}': {ex.Message}");
            }
        }

        return new SmartAwakeSettings();
    }

    public void Save(SmartAwakeSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        if (json == _lastSavedJson) return;

        if (TryWrite(_settingsPath, json))
        {
            _lastSavedJson = json;
            return;
        }

        // A failed write may have replaced the JSON but not its signature, so
        // the next save must not be skipped as "identical".
        _lastSavedJson = null;

        foreach (var path in _settingsPaths)
        {
            if (string.Equals(path, _settingsPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (TryWrite(path, json))
            {
                _lastSavedJson = json;
                _settingsPath = path;
                Console.WriteLine($"[Settings] Switched persistence path to '{_settingsPath}'.");
                return;
            }
        }

        Console.WriteLine("[Settings] Save failed: no writable settings location was found.");
    }

    private static bool TryWrite(string path, string json)
    {
        try
        {
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            var key = TryReadKey(directory) ?? CreateKey(directory);

            // Both files are complete on disk before either is renamed. A crash before the
            // first rename keeps the old pair; one between the two leaves the new signature
            // in .sig.tmp, which Load uses to finish the save.
            var tmpPath = path + ".tmp";
            var sigPath = path + ".sig";
            var tmpSigPath = sigPath + ".tmp";

            WriteDurably(tmpPath, json);
            WriteDurably(tmpSigPath, ComputeHmac(key, json));

            File.Move(tmpPath, path, overwrite: true);
            File.Move(tmpSigPath, sigPath, overwrite: true);

            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Settings] Save failed for '{path}': {ex.Message}");
            return false;
        }
    }

    private static void WriteDurably(string path, string content)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.Write(Encoding.UTF8.GetBytes(content));
        stream.Flush(flushToDisk: true);
    }

    private static bool TryFinishInterruptedSave(string sigPath, string expected)
    {
        var tmpSigPath = sigPath + ".tmp";
        if (!File.Exists(tmpSigPath) || !SignatureMatches(File.ReadAllText(tmpSigPath).Trim(), expected))
        {
            return false;
        }

        try
        {
            File.Move(tmpSigPath, sigPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still valid; the next load or save tries again.
            Console.WriteLine($"[Settings] Couldn't finish the save: {ex.Message}");
        }

        return true;
    }

    /// <summary>The folder's HMAC key, or null when it is missing or can't be decrypted by this user.</summary>
    private static byte[]? TryReadKey(string directory)
    {
        try
        {
            var protectedKey = File.ReadAllBytes(Path.Combine(directory, KeyFileName));
            var key = ProtectedData.Unprotect(protectedKey, KeyEntropy, DataProtectionScope.CurrentUser);
            return key.Length == 32 ? key : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return null;
        }
    }

    /// <summary>
    /// Creates (or replaces an unreadable) key. Settings signed with the previous key
    /// stop verifying, which is the intent for files copied from another user or PC.
    /// </summary>
    private static byte[] CreateKey(string directory)
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var protectedKey = ProtectedData.Protect(key, KeyEntropy, DataProtectionScope.CurrentUser);
        var keyPath = Path.Combine(directory, KeyFileName);
        File.WriteAllBytes(keyPath + ".tmp", protectedKey);
        File.Move(keyPath + ".tmp", keyPath, overwrite: true);
        return key;
    }

    private static string ComputeHmac(byte[] key, string content) =>
        Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(content)));

    private static bool SignatureMatches(string stored, string computed) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(stored.ToUpperInvariant()),
            Encoding.ASCII.GetBytes(computed));

    // Pre-3.0 key, kept only to migrate existing settings (see Load).
    private static byte[] LegacyKey() =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"SmartAwake:{Environment.MachineName}:{Environment.UserName}:v1"));
}
