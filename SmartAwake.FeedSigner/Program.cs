using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using SmartAwake;

// Offline release signing for the update feed (see docs/RELEASING.md).
//   keygen            create the private key (once) and print the public key to embed
//   check             confirm the private key matches a key the app trusts
//   sign <feed.json>  add "signature" to the feed and verify it the way the app will
// The private key never belongs in the repository. Default location:
// %APPDATA%\SmartAwake-Release\update-signing-key.pem (override: SMARTAWAKE_UPDATE_KEY).

var keyPath = Environment.GetEnvironmentVariable("SMARTAWAKE_UPDATE_KEY") is { Length: > 0 } custom
    ? custom
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SmartAwake-Release", "update-signing-key.pem");

try
{
    switch (args.FirstOrDefault())
    {
        case "keygen":
            if (File.Exists(keyPath)) throw new InvalidOperationException($"A key already exists at {keyPath}; refusing to overwrite it.");
            Directory.CreateDirectory(Path.GetDirectoryName(keyPath)!);
            using (var created = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            {
                File.WriteAllText(keyPath, created.ExportPkcs8PrivateKeyPem());
                Console.WriteLine($"Private key written to {keyPath} — back it up somewhere safe and offline.");
                Console.WriteLine("Public key for UpdateService.TrustedFeedKeys:");
                Console.WriteLine(Convert.ToBase64String(created.ExportSubjectPublicKeyInfo()));
            }
            return 0;

        case "check":
            using (var key = LoadKey())
            {
                var publicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
                if (!UpdateService.TrustedFeedKeys.Contains(publicKey))
                    throw new InvalidOperationException($"The key at {keyPath} is not in UpdateService.TrustedFeedKeys.");
                Console.WriteLine("Signing key matches a trusted app key.");
            }
            return 0;

        case "sign" when args.Length == 2:
            var feed = JsonNode.Parse(File.ReadAllText(args[1]))!.AsObject();
            feed.Remove("signature");
            using (var key = LoadKey())
            {
                using var document = JsonDocument.Parse(feed.ToJsonString());
                var signature = key.SignData(UpdateService.GetSignedPayload(document.RootElement),
                    HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
                feed["signature"] = Convert.ToBase64String(signature);
            }
            var json = feed.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            // Verify exactly as a released app would before the file is published.
            var update = UpdateService.Parse(json);
            File.WriteAllText(args[1], json);
            Console.WriteLine($"Signed feed for {update.Version}: {args[1]}");
            return 0;

        default:
            Console.Error.WriteLine("Usage: keygen | check | sign <latest.json>");
            return 2;
    }
}
catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or CryptographicException or JsonException)
{
    Console.Error.WriteLine("ERROR: " + ex.Message);
    return 1;
}

ECDsa LoadKey()
{
    if (!File.Exists(keyPath))
        throw new InvalidOperationException($"No signing key at {keyPath}. Restore it from backup (or set SMARTAWAKE_UPDATE_KEY).");
    var key = ECDsa.Create();
    key.ImportFromPem(File.ReadAllText(keyPath));
    return key;
}
