using System.Security.Cryptography;
using System.Text;
using SmartAwake;

internal static class SettingsStoreTests
{
    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "SmartAwakeSettingsTests", Guid.NewGuid().ToString("N"));
        try
        {
            string Dir(string name) => Path.Combine(root, name);
            string Json(string name) => Path.Combine(Dir(name), "settings.json");

            new AppSettingsStore([Dir("a")]).Save(new SmartAwakeSettings { IdleTimeoutMinutes = 42, Accent = AccentChoice.Plum });
            var loaded = new AppSettingsStore([Dir("a")]).Load();
            Check(loaded.IdleTimeoutMinutes == 42 && loaded.Accent == AccentChoice.Plum, "Saved settings load back");
            var protectedKey = File.ReadAllBytes(Path.Combine(Dir("a"), "settings.key"));
            Check(protectedKey.Length > 32, "The HMAC key is stored DPAPI-encrypted, not raw");

            // Signed with folder A's key, copied into B (planted, or another profile/PC).
            Directory.CreateDirectory(Dir("b"));
            File.Copy(Json("a"), Json("b"));
            File.Copy(Json("a") + ".sig", Json("b") + ".sig");
            File.WriteAllBytes(Path.Combine(Dir("b"), "settings.key"), ProtectedData.Protect(RandomNumberGenerator.GetBytes(32), null, DataProtectionScope.CurrentUser));
            Check(new AppSettingsStore([Dir("b")]).Load().IdleTimeoutMinutes != 42, "Settings signed with another key are rejected");

            File.Delete(Path.Combine(Dir("b"), "settings.key"));
            Check(new AppSettingsStore([Dir("b")]).Load().IdleTimeoutMinutes != 42, "Copied settings without their key are rejected");

            File.WriteAllText(Json("a"), File.ReadAllText(Json("a")).Replace("42", "43"));
            Check(new AppSettingsStore([Dir("a")]).Load().IdleTimeoutMinutes == new SmartAwakeSettings().IdleTimeoutMinutes, "Edited settings are rejected");

            new AppSettingsStore([Dir("c")]).Save(new SmartAwakeSettings { IdleTimeoutMinutes = 7 });
            File.Delete(Json("c") + ".sig");
            Check(new AppSettingsStore([Dir("c")]).Load().IdleTimeoutMinutes != 7, "Unsigned settings are rejected");

            // Crash between the two renames: new JSON in place, its signature still in .sig.tmp.
            foreach (var firstSave in new[] { false, true })
            {
                var name = firstSave ? "crash-first" : "crash";
                new AppSettingsStore([Dir(name)]).Save(new SmartAwakeSettings { IdleTimeoutMinutes = 21 });
                var oldSig = File.ReadAllText(Json(name) + ".sig");
                new AppSettingsStore([Dir(name)]).Save(new SmartAwakeSettings { IdleTimeoutMinutes = 22 });
                File.Move(Json(name) + ".sig", Json(name) + ".sig.tmp");
                if (!firstSave) File.WriteAllText(Json(name) + ".sig", oldSig);
                Check(new AppSettingsStore([Dir(name)]).Load().IdleTimeoutMinutes == 22, $"An interrupted {(firstSave ? "first save" : "save")} keeps the new settings");
                Check(!File.Exists(Json(name) + ".sig.tmp") && new AppSettingsStore([Dir(name)]).Load().IdleTimeoutMinutes == 22, "The interrupted save is finished on load");
            }

            File.Move(Json("crash") + ".sig", Json("crash") + ".sig.tmp");
            File.WriteAllText(Json("crash"), File.ReadAllText(Json("crash")).Replace("22", "23"));
            Check(new AppSettingsStore([Dir("crash")]).Load().IdleTimeoutMinutes != 23, "Edited settings are rejected against a leftover .sig.tmp too");

            File.WriteAllBytes(Path.Combine(Dir("a"), "settings.key"), [1, 2, 3]);
            var recovering = new AppSettingsStore([Dir("a")]);
            recovering.Save(new SmartAwakeSettings { IdleTimeoutMinutes = 9 });
            Check(new AppSettingsStore([Dir("a")]).Load().IdleTimeoutMinutes == 9, "An unreadable key is replaced on the next save");

            // Pre-3.0 signature: accepted once while no key exists, then re-signed.
            Directory.CreateDirectory(Dir("legacy"));
            var legacyJson = System.Text.Json.JsonSerializer.Serialize(new SmartAwakeSettings { IdleTimeoutMinutes = 11 });
            File.WriteAllText(Json("legacy"), legacyJson);
            File.WriteAllText(Json("legacy") + ".sig", LegacySignature(legacyJson));
            Check(new AppSettingsStore([Dir("legacy")]).Load().IdleTimeoutMinutes == 11, "Pre-3.0 signed settings migrate");
            Check(File.Exists(Path.Combine(Dir("legacy"), "settings.key")) &&
                  File.ReadAllText(Json("legacy") + ".sig") != LegacySignature(legacyJson), "Migrated settings are re-signed with a per-user key");
            Check(new AppSettingsStore([Dir("legacy")]).Load().IdleTimeoutMinutes == 11, "Migrated settings keep loading");

            File.WriteAllText(Json("legacy"), legacyJson.Replace("11", "12"));
            File.WriteAllText(Json("legacy") + ".sig", LegacySignature(legacyJson.Replace("11", "12")));
            Check(new AppSettingsStore([Dir("legacy")]).Load().IdleTimeoutMinutes != 12, "Legacy signatures are refused once a key exists");

            new AppSettingsStore([Dir("fallback")]).Save(new SmartAwakeSettings { IdleTimeoutMinutes = 5 });
            Check(new AppSettingsStore([Dir("c"), Dir("fallback")]).Load().IdleTimeoutMinutes == 5, "A rejected first folder falls back to the next valid one");

            var previous = Environment.CurrentDirectory;
            Directory.CreateDirectory(Dir("cwd"));
            Environment.CurrentDirectory = Dir("cwd");
            try
            {
                Check(!AppSettingsStore.DefaultDirectories().Any(d => Path.TrimEndingDirectorySeparator(Path.GetFullPath(d))
                    .Equals(Path.TrimEndingDirectorySeparator(Dir("cwd")), StringComparison.OrdinalIgnoreCase)), "The working directory is never a settings location");
            }
            finally
            {
                Environment.CurrentDirectory = previous;
            }

            Console.WriteLine("All settings store checks passed.");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    private static string LegacySignature(string json)
    {
        var key = SHA256.HashData(Encoding.UTF8.GetBytes($"SmartAwake:{Environment.MachineName}:{Environment.UserName}:v1"));
        return Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(json)));
    }

    private static void Check(bool success, string message)
    {
        Console.WriteLine($"{(success ? "PASS" : "FAIL")}: {message}");
        if (!success) Environment.Exit(1);
    }
}
