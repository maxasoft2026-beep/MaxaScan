using MaxaScan.Core.Update;

namespace MaxaScan.Core.Tests;

/// <summary>The daily check: one small request, "not changed" answers, no loop after a bad version, no empty installer.</summary>
public class DailyUpdateTests
{
    [Fact]
    public async Task Asks_only_for_changes_and_tells_offline_from_up_to_date()
    {
        var dir = Directory.CreateTempSubdirectory("MaxaScan-upd-").FullName;
        var tcp = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        tcp.Start(); var port = ((System.Net.IPEndPoint)tcp.LocalEndpoint).Port; tcp.Stop();
        using var web = new System.Net.HttpListener();
        web.Prefixes.Add($"http://localhost:{port}/");
        web.Start();
        var seen = new List<(string? Agent, string? Tag)>();
        _ = Task.Run(async () =>
        {
            while (web.IsListening)
            {
                System.Net.HttpListenerContext c;
                try { c = await web.GetContextAsync(); } catch { return; }
                seen.Add((c.Request.UserAgent, c.Request.Headers["If-None-Match"]));
                if (c.Request.Headers["If-None-Match"] == "\"a1\"") c.Response.StatusCode = 304;
                else
                {
                    c.Response.Headers["ETag"] = "\"a1\"";
                    var b = System.Text.Encoding.UTF8.GetBytes("{\"apps\":{\"MaxaScan\":{\"version\":\"99.0.0\",\"url\":\"https://localhost:1/x.exe\",\"sha256\":\"00\",\"size\":5}}}");
                    c.Response.OutputStream.Write(b);
                }
                c.Response.Close();
            }
        });
        Environment.SetEnvironmentVariable("MAXASCAN_VERSIONS_URL", $"http://localhost:{port}/versions.json");
        try
        {
            Assert.Equal("99.0.0", (await new Updater(dir, "MaxaScan").CheckAsync())?.Version);
            Assert.Equal("99.0.0", (await new Updater(dir, "MaxaScan").CheckAsync())?.Version); // from "304 not changed", after a restart
            Assert.Equal(2, seen.Count);
            Assert.Null(seen[0].Tag);
            Assert.Equal("\"a1\"", seen[1].Tag);
            Assert.StartsWith("MaxaScan/", seen[1].Agent);
            web.Stop();
            Assert.False((await new Updater(dir, "MaxaScan").LookAsync()).Ok);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MAXASCAN_VERSIONS_URL", null);
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Next_check_is_about_a_day_away()
    {
        for (var i = 0; i < 200; i++) Assert.InRange(Updater.NextCheck(), TimeSpan.FromHours(22), TimeSpan.FromHours(26));
    }

    [Fact]
    public void A_version_that_was_taken_back_is_not_tried_in_a_loop()
    {
        var now = DateTime.UtcNow;
        var s = new Updater.State { TriedVersion = "9.0.0", TriedUtc = now.AddDays(-1) };
        Assert.True(Updater.TriedRecently(s, "9.0.0", now));
        Assert.False(Updater.TriedRecently(s, "9.0.1", now));
        Assert.False(Updater.TriedRecently(s, "9.0.0", now.AddDays(8)));
    }

    [Fact]
    public void Empty_or_cut_installer_is_not_complete()
    {
        var f = Path.GetTempFileName();
        try
        {
            var e = new Updater.Entry { Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Array.Empty<byte>())) };
            Assert.False(Updater.Complete(f, e)); // empty, even with a matching hash
            File.WriteAllBytes(f, new byte[] { 1, 2, 3 });
            e.Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(new byte[] { 1, 2, 3 }));
            e.Size = 3;
            Assert.True(Updater.Complete(f, e));
            e.Size = 4;
            Assert.False(Updater.Complete(f, e));
        }
        finally { File.Delete(f); }
    }
}
