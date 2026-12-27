using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SmartAwake;

internal static class UpdateServiceTests
{
    private const string Sha = "8ED0A842F1B57CF88A0A2FB33D935787F1999BB172A0377F3F25615A3D67F45B";

    public static async Task RunAsync()
    {
        using var releaseKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string[] trusted = [Convert.ToBase64String(releaseKey.ExportSubjectPublicKeyInfo())];

        var update = UpdateService.Parse(Sign(releaseKey, $$"""
            { "version": "2.4.0", "url": "https://holostack.in/smartawake/SmartAwake_Setup_2.4.0.exe",
              "sha256": "{{Sha}}", "notes": "  Searchable task picker\nand more  ", "page": "https://holostack.in/smartawake" }
            """), trusted);
        Assert(update.Version == new Version(2, 4, 0), "Feed version parses");
        Assert(update.DownloadUrl.AbsoluteUri.EndsWith("SmartAwake_Setup_2.4.0.exe"), "Feed URL parses");
        Assert(update.Notes == "Searchable task picker\nand more", "Notes are trimmed");
        Assert(update.PageUrl?.Host == "holostack.in", "Optional page URL parses");

        var fourPart = UpdateService.Parse(Sign(releaseKey, $$"""{ "version": "2.4.0.0", "url": "https://x.test/a.exe", "sha256": "{{Sha}}" }"""), trusted);
        Assert(fourPart.Version == new Version(2, 4, 0), "A 4-part version compares equal to its 3-part form");
        Assert(fourPart.PageUrl is null && fourPart.Notes == "", "Notes and page are optional");

        Rejects(Sign(releaseKey, $$"""{ "version": "2.4.0", "url": "http://x.test/a.exe", "sha256": "{{Sha}}" }"""), trusted, "Plain-http download URL", "malformed");
        Rejects(Sign(releaseKey, """{ "version": "2.4.0", "url": "https://x.test/a.exe", "sha256": "abc" }"""), trusted, "Short SHA-256", "malformed");
        Rejects(Sign(releaseKey, $$"""{ "version": "two", "url": "https://x.test/a.exe", "sha256": "{{Sha}}" }"""), trusted, "Non-numeric version", "malformed");
        Rejects($$"""{ "url": "https://x.test/a.exe", "sha256": "{{Sha}}", "signature": "AAAA" }""", trusted, "Missing version", "malformed");
        Rejects("<html>404</html>", trusted, "Non-JSON response", "malformed");

        // Signature: the feed is only trusted when a release key signed every field the app acts on.
        var genuine = Sign(releaseKey, $$"""{ "version": "9.0.0", "url": "https://holostack.in/a.exe", "sha256": "{{Sha}}", "page": "https://holostack.in" }""");
        Rejects($$"""{ "version": "9.0.0", "url": "https://holostack.in/a.exe", "sha256": "{{Sha}}" }""", trusted, "Unsigned feed", "isn't signed");
        Rejects(genuine.Replace("https://holostack.in/a.exe", "https://evil.test/a.exe"), trusted, "Feed with a swapped installer URL", "signature check");
        Rejects(genuine.Replace(Sha, new string('0', 64)), trusted, "Feed with a swapped installer hash", "signature check");
        Rejects(genuine.Replace("\"page\": \"https://holostack.in\"", "\"page\": \"https://evil.test\""), trusted, "Feed with a swapped download page", "signature check");
        using (var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256))
            Rejects(Sign(otherKey, $$"""{ "version": "9.0.0", "url": "https://holostack.in/a.exe", "sha256": "{{Sha}}" }"""), trusted, "Feed signed by an untrusted key", "signature check");
        Rejects(Sign(releaseKey, $$"""{ "version": "9.0.0", "url": "https://holostack.in/a.exe", "sha256": "{{Sha}}" }""").Replace("\"signature\": \"", "\"signature\": \"!!"), trusted, "Feed with a garbled signature", "signature check");
        Rejects(genuine, [], "Feed when no key is trusted", "signature check");
        Rejects(genuine, UpdateService.TrustedFeedKeys, "Test-signed feed against the shipped release key", "signature check");
        Assert(UpdateService.TrustedFeedKeys.Length > 0, "The app ships at least one trusted release key");

        var payload = Encoding.UTF8.GetBytes(new string('x', 200_000));
        var goodHash = Convert.ToHexString(SHA256.HashData(payload));
        using var server = new TinyHttpServer(payload);

        var reports = new List<double>();
        var good = new UpdateInfo(new Version(9, 9, 1), server.Url, goodHash.ToLowerInvariant(), "", null);
        var path = await UpdateService.DownloadAsync(good, new SyncProgress(reports.Add), CancellationToken.None);
        Assert(File.ReadAllBytes(path).AsSpan().SequenceEqual(payload), "Verified download is saved intact");
        Assert(reports.Count > 0 && Math.Abs(reports[^1] - 1) < 1e-9, "Download reports progress up to 100%");
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes("swapped after verification"));
        try
        {
            UpdateService.LaunchInstaller(good, path);
            Assert(false, "An installer swapped after download is not launched");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("integrity"))
        {
            Assert(true, "An installer swapped after download is not launched");
        }
        File.Delete(path);

        var bad = good with { Version = new Version(9, 9, 2), Sha256 = Sha };
        try
        {
            await UpdateService.DownloadAsync(bad, null, CancellationToken.None);
            Assert(false, "Hash mismatch is rejected");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("integrity"))
        {
            var target = Path.Combine(Path.GetTempPath(), "SmartAwake", "Updates", "SmartAwake_Setup_9.9.2.exe");
            Assert(!File.Exists(target) && !File.Exists(target + ".part"), "Hash mismatch is rejected and leaves no installer behind");
        }

        Console.WriteLine("All update checks passed.");
    }

    private static string Sign(ECDsa key, string json)
    {
        using var document = JsonDocument.Parse(json);
        var signature = key.SignData(UpdateService.GetSignedPayload(document.RootElement),
            HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return json.TrimEnd()[..^1].TrimEnd() + $", \"signature\": \"{Convert.ToBase64String(signature)}\" }}";
    }

    private static void Rejects(string json, IReadOnlyList<string> trustedKeys, string what, string reason)
    {
        try
        {
            UpdateService.Parse(json, trustedKeys);
            Assert(false, $"{what} is rejected");
        }
        catch (InvalidOperationException ex)
        {
            Assert(ex.Message.Contains(reason), $"{what} is rejected ({ex.Message})");
        }
    }

    private static void Assert(bool success, string message)
    {
        Console.WriteLine($"{(success ? "PASS" : "FAIL")}: {message}");
        if (!success) Environment.Exit(1);
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    /// <summary>Serves one fixed body over plain HTTP on a loopback port.</summary>
    private sealed class TinyHttpServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();

        public TinyHttpServer(byte[] body)
        {
            _listener.Start();
            Url = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/setup.exe");
            _ = Task.Run(async () =>
            {
                while (!_stop.IsCancellationRequested)
                {
                    using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    await using var stream = client.GetStream();
                    var buffer = new byte[4096];
                    _ = await stream.ReadAsync(buffer, _stop.Token);
                    var header = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nContent-Type: application/octet-stream\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(header, _stop.Token);
                    await stream.WriteAsync(body, _stop.Token);
                }
            });
        }

        public Uri Url { get; }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }
    }
}
