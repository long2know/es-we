using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace EsWe.Tests;

// A real Kestrel process keeps startup, environment, cookies and multipart parsing
// in the test. Never point this fixture at an already-running service.
internal sealed class TestSite : IAsyncDisposable
{
    private const string Runtime = "RETROASSEMBLY_RUN_TIME_";
    private readonly string root = Directory.CreateDirectory(
        Path.Combine(AppContext.BaseDirectory, "contract-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly ConcurrentQueue<string> output = new();
    private Process? service;
    private Uri? address;

    public string Data => Path.Combine(root, "data");
    public string Storage => Path.Combine(root, "storage");
    public string Sources => Path.Combine(root, "sources");
    public string Database => Path.Combine(Data, "retroassembly.sqlite");
    public string Prefix { get; init; } = "";
    public Dictionary<string, string> Settings { get; } = new();
    public Dictionary<string, string> EsWeSettings { get; } = new();
    public byte[]? ProviderCertificate { get; init; }
    public string Log => string.Join('\n', output);

    public TestSite(bool legacy = true, bool mounted = false)
    {
        Directory.CreateDirectory(Data);
        Directory.CreateDirectory(Storage);
        // The service can serve a built client when present. Provide the two public
        // shell placeholders as a static-file fixture for .NET-only runs too.
        var www = Directory.CreateDirectory(Path.Combine(root, "wwwroot")).FullName;
        File.WriteAllText(Path.Combine(www, "index.html"),
            """<!doctype html><html data-base-url="__BASE_URL__"><head><base href="__BASE_HREF__"></head><body><div id="root"></div></body></html>""");
        Settings["DATA_DIRECTORY"] = Data;
        Settings["STORAGE_DIRECTORY"] = Storage;
        Settings["MAX_AUTO_STATES_PER_ROM"] = "1";
        Settings["MSLEUTH_HOST"] = "";
        Settings["MSLEUTH_FALLBACK_HOST"] = "";
        Settings["SHARED_ROM_METADATA_ENABLED"] = "false";
        Settings["SHARED_ROM_SCAN_INTERVAL"] = "0";
        if (mounted)
        {
            Settings["ENABLE_SHARED_ROM_LIBRARY"] = "true";
            Settings["SHARED_ROM_DIRECTORY"] = SourceTree("roms");
            Settings["SHARED_BIOS_DIRECTORY"] = SourceTree("bios");
            Settings["ESDE_GAMELISTS_DIRECTORY"] = SourceTree("gamelists");
            Settings["ESDE_MEDIA_DIRECTORY"] = SourceTree("media");
        }
        if (!legacy) return;

        using var stream = typeof(TestSite).Assembly.GetManifestResourceStream("EsWe.Tests.Fixtures.legacy.sql")!;
        using var reader = new StreamReader(stream);
        Sql(reader.ReadToEnd());
        // A synthetic Node-format Argon2id verifier for "fixture-Γ". Imported users
        // must work before this service has ever registered an account.
        Sql("""
            INSERT INTO users (id,username,library_mode,password_hash,created_at,updated_at)
            VALUES ('owner','Player',0,'$argon2id$v=19$m=65536,t=3,p=4$dGVzdC1vbmx5LXVwbGlmdA$e_ccY1ly_LtVh7wj-lJZwd8AGIBXiEFdXcwCf8AlA3k',1,1),
                   ('shared','Reader',1,NULL,2,2), ('other','Other',0,NULL,3,3);
            INSERT INTO sessions (id,token,user_id,last_activity_at,expires_at,created_at,updated_at)
            SELECT 'session-'||id,'fixture-'||id,id,1,unixepoch('now')*1000+3600000,1,1 FROM users;
            INSERT INTO mounted_library_settings (id,automatic_metadata,scan_interval_seconds,updated_at)
            VALUES (1,0,0,1);
            """);
    }

    private string SourceTree(string name) => Directory.CreateDirectory(Path.Combine(Sources, name)).FullName;

    public string Source(string relative, byte[] bytes)
    {
        var file = Path.Combine(Sources, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, bytes);
        return file;
    }

    public string[] SourceSnapshot() => Directory.EnumerateFileSystemEntries(Sources, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal)
        .Select(path => Path.GetRelativePath(Sources, path) + (Directory.Exists(path) ? "/" :
            $":{File.GetLastWriteTimeUtc(path).Ticks}:{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}"))
        .ToArray();

    public SqliteConnection CreateConnection() =>
        new(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString());

    public object? Sql(string text, params (string Name, object Value)[] parameters)
    {
        using var db = CreateConnection();
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = text;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        return command.ExecuteScalar();
    }

    public string Schema() => (string)Sql("""
        SELECT json_array(
            (SELECT json_group_array(json_array(type,name,tbl_name,sql) ORDER BY name) FROM sqlite_schema),
            (SELECT json_group_array(json_array(id,hash,created_at) ORDER BY created_at) FROM __drizzle_migrations)
        )
        """)!;

    public string[] Definitions()
    {
        var result = (string)Sql("SELECT json_group_array(sql ORDER BY name) FROM sqlite_schema WHERE sql IS NOT NULL")!;
        return JsonSerializer.Deserialize<string[]>(result)!
            .Select(sql => string.Concat(sql.Where(ch => !char.IsWhiteSpace(ch)))).ToArray();
    }

    private static ProcessStartInfo IsolatedDotnet(string directory)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        // Do not inherit a developer's auth, mount, proxy or database settings.
        start.Environment.Clear();
        foreach (var key in new[] { "PATH", "SystemRoot", "DOTNET_ROOT", "LD_LIBRARY_PATH", "LANG" })
            if (Environment.GetEnvironmentVariable(key) is { } value) start.Environment[key] = value;
        foreach (var key in new[] { "HOME", "USERPROFILE", "DOTNET_CLI_HOME", "TMPDIR", "TEMP", "TMP" })
            start.Environment[key] = directory;
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["Logging__LogLevel__Default"] = "Warning";
        start.Environment["Logging__LogLevel__Microsoft.Hosting.Lifetime"] = "Information";
        start.Environment["ALL_PROXY"] = "http://127.0.0.1:1";
        start.Environment["NO_PROXY"] = "127.0.0.1,localhost";
        return start;
    }

    public async Task<int> HealthProbeAsync(string baseUrl)
    {
        var target = address ?? throw new InvalidOperationException("Site not started");
        var directory = Directory.CreateDirectory(Path.Combine(root, "probe")).FullName;
        var start = IsolatedDotnet(directory);
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "EsWe.Service.dll"));
        start.ArgumentList.Add("--health-probe");
        start.Environment["ASPNETCORE_HTTP_PORTS"] = target.Port.ToString();
        start.Environment["EsWe__BaseUrl"] = baseUrl;
        using var probe = Process.Start(start) ?? throw new InvalidOperationException("Probe did not start");
        try
        {
            await Task.WhenAll(probe.WaitForExitAsync(), probe.StandardOutput.ReadToEndAsync(),
                probe.StandardError.ReadToEndAsync()).WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            if (!probe.HasExited)
            {
                probe.Kill();
                await probe.WaitForExitAsync();
            }
        }
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName));
        return probe.ExitCode;
    }

    public async Task StartAsync()
    {
        if (service is not null) throw new InvalidOperationException("Site is already running");
        var start = IsolatedDotnet(root);
        start.Environment["BASE_URL"] = Prefix;
        foreach (var (key, value) in Settings)
            start.Environment[Runtime + key] = value;
        foreach (var (key, value) in EsWeSettings)
            start.Environment["EsWe__" + key] = value;
        if (ProviderCertificate is not null)
        {
            // Only provider tests load the local DNS/transport configuration.
            start.ArgumentList.Add("exec");
            start.ArgumentList.Add("--depsfile");
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "EsWe.Tests.deps.json"));
            start.Environment["ASPNETCORE_HOSTINGSTARTUPASSEMBLIES"] = "EsWe.Tests";
            start.Environment["ESWE_TEST_PROVIDER_CERT"] = Convert.ToBase64String(ProviderCertificate);
            start.Environment["Logging__LogLevel__System.Net.Http.HttpClient.scraper"] = "Trace";
        }
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "EsWe.Service.dll"));
        start.ArgumentList.Add("--urls");
        start.ArgumentList.Add("http://127.0.0.1:0");

        var listening = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
        output.Clear();
        service = new Process { StartInfo = start, EnableRaisingEvents = true };
        service.Exited += (_, _) => listening.TrySetException(new InvalidOperationException("Service exited during startup"));
        service.ErrorDataReceived += Capture;
        service.OutputDataReceived += Capture;
        service.Start();
        service.BeginOutputReadLine();
        service.BeginErrorReadLine();
        try
        {
            address = await listening.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (Exception error)
        {
            await StopAsync();
            throw new InvalidOperationException("Kestrel failed to start: " + Log, error);
        }

        void Capture(object sender, DataReceivedEventArgs e)
        {
            if (e.Data is not { } line) return;
            output.Enqueue(line);
            if (output.Count > 60) output.TryDequeue(out _);
            const string marker = "Now listening on: ";
            var offset = line.IndexOf(marker, StringComparison.Ordinal);
            if (offset >= 0 && Uri.TryCreate(line[(offset + marker.Length)..], UriKind.Absolute, out var url)
                && url.Host == "127.0.0.1" && url.Port > 0)
                listening.TrySetResult(url);
        }
    }

    public async Task<JsonElement> StartIndexedAsync()
    {
        await StartAsync();
        var scan = await WaitForInitialScanAsync();
        Assert.True(scan.TryGetProperty("lastSuccessfulScanAt", out _), $"{scan}\n{Log}");
        return scan;
    }

    public async Task<JsonElement> WaitForInitialScanAsync(bool running = false)
    {
        using var http = Client();
        var timer = Stopwatch.StartNew();
        var milestone = running ? "lastScanStartedAt" : "lastScanFinishedAt";
        while (true)
        {
            var scan = await http.Get("mounted-library");
            if (scan.TryGetProperty(milestone, out _))
            {
                Assert.Equal(running, scan.GetProperty("running").GetBoolean());
                return scan;
            }
            if (timer.Elapsed > TimeSpan.FromSeconds(10))
                Assert.Fail($"Timed out waiting for {milestone}: {scan}\n{Log}");
            await Task.Delay(25);
        }
    }

    public HttpClient Client(string? account = "owner")
    {
        var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false })
        {
            BaseAddress = new Uri(address ?? throw new InvalidOperationException("Site not started"), Prefix + "/"),
            Timeout = TimeSpan.FromSeconds(20)
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("EsWeContracts/1.0");
        if (account is not null)
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "fixture-" + account);
        return http;
    }

    public async Task StopAsync()
    {
        if (service is null) return;
        if (!service.HasExited) service.Kill();
        await service.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        service.Dispose();
        service = null;
        address = null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        Directory.Delete(root, recursive: true);
    }
}
