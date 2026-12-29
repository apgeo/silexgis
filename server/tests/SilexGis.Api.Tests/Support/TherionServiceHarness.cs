// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Formats.Tar;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using SilexGis.Infrastructure.Surveys;
using SilexGis.TherionService;

namespace SilexGis.Api.Tests.Support;

/// <summary>
/// The survey compiler service, run in this process on a test server with the compiler a test
/// gives it, and a work directory of its own that is removed afterwards.
/// </summary>
internal sealed class TherionServiceHarness : IAsyncDisposable, IHttpClientFactory
{
    private TherionServiceHarness(WebApplication app, string workDir, EndingStandIn ending, WarningLog warnings)
    {
        App = app;
        WorkDir = workDir;
        Ending = ending;
        warningLog = warnings;
    }

    private readonly WarningLog warningLog;

    /// <summary>Every warning or worse the service logged so far, as text.</summary>
    public IReadOnlyList<string> Warnings() => warningLog.Lines();

    /// <summary>What the service logged that is no warning.</summary>
    public IReadOnlyList<string> Told() => warningLog.Told();

    /// <summary>
    /// Stands in for the ending of every other process, which in a test process would end the test
    /// host's own neighbours, and for the service's stopping itself when that fails, which would end
    /// the test host: counts the calls, runs what a test hangs on them, and answers what a test says
    /// was left running (nothing, unless told).
    /// </summary>
    public sealed class EndingStandIn
    {
        private int calls;
        private int failedClosed;

        public int Calls => Volatile.Read(ref calls);

        /// <summary>How often the service would have stopped itself.</summary>
        public int FailedClosed => Volatile.Read(ref failedClosed);

        /// <summary>Run at each call, before it is counted.</summary>
        public Action? OnCall { get; set; }

        /// <summary>How many processes each ending says were still running afterwards.</summary>
        public int Survivors { get; set; }

        public SilexGis.TherionService.LeftoverEnding EndAll()
        {
            OnCall?.Invoke();
            Interlocked.Increment(ref calls);
            return new SilexGis.TherionService.LeftoverEnding(0, Survivors);
        }

        public void FailClosed(string message) => Interlocked.Increment(ref failedClosed);
    }

    /// <summary>Keeps every warning or worse the service logs.</summary>
    private sealed class WarningLog : ILoggerProvider, ILogger
    {
        private readonly List<string> lines = [];
        private readonly List<string> told = [];

        public IReadOnlyList<string> Told()
        {
            lock (lines)
            {
                return [.. told];
            }
        }

        public IReadOnlyList<string> Lines()
        {
            lock (lines)
            {
                return [.. lines];
            }
        }

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                lock (lines)
                {
                    (logLevel >= LogLevel.Warning ? lines : told).Add(formatter(state, exception));
                }
            }
        }

        public void Dispose()
        {
        }
    }

    /// <summary>The stand-in for the ending of leftovers this service was given.</summary>
    public EndingStandIn Ending { get; }

    /// <summary>The settling the service gives its compiler, for a stand-in compiler to call as the real one does.</summary>
    public CompileSettling Settle => App.Services.GetRequiredService<CompileSettling>();

    public WebApplication App { get; }

    /// <summary>Where the service makes its runs.</summary>
    public string WorkDir { get; }

    /// <param name="onSocket">
    /// Listens at an address of this machine (<see cref="Address"/>) for a program beside the test,
    /// instead of being reached from inside the test alone.
    /// </param>
    public static async Task<TherionServiceHarness> StartAsync(
        ISurveyCompiler compiler, IReadOnlyDictionary<string, string?>? settings = null, string? workDir = null, bool onSocket = false)
    {
        var work = workDir ?? Path.Combine(TestScratch.Root, $"silexgis-test-therionservice-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);
        var ending = new EndingStandIn();
        var warnings = new WarningLog();
        var app = TherionServiceHost.Build([], builder =>
        {
            if (onSocket)
            {
                builder.WebHost.UseSetting("urls", "http://127.0.0.1:0");
            }
            else
            {
                builder.WebHost.UseTestServer();
            }

            var values = new Dictionary<string, string?>
            {
                ["SurveyCompiler:WorkDir"] = work,
                ["SurveyCompiler:ServiceSecret"] = Secret,
            };
            foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
            {
                values[key] = value;
            }

            builder.Configuration.AddInMemoryCollection(values);
            builder.Services.Replace(ServiceDescriptor.Singleton(compiler));
            builder.Services.Replace(ServiceDescriptor.Singleton(services => new TherionServiceHost.CompileTurns(
                services.GetRequiredService<Microsoft.Extensions.Options.IOptions<TherionServiceOptions>>(),
                compiler,
                services.GetRequiredService<ILogger<TherionServiceHost.CompileTurns>>())
            {
                EndAll = ending.EndAll,
                FailClosed = ending.FailClosed,
            }));
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(warnings);
        });
        await app.StartAsync();
        var harness = new TherionServiceHarness(app, work, ending, warnings);
        if (compiler is FakeSurveyCompiler fake)
        {
            fake.Settle = harness.Settle;
        }

        return harness;
    }

    /// <summary>
    /// The shared secret every service started here is given unless a test sets another (or none,
    /// with a null <c>SurveyCompiler:ServiceSecret</c>). Invented for the tests.
    /// </summary>
    public const string Secret = "invented-test-secret-0123456789abcdef";

    /// <summary>A client of the service, at the address an installation would name, carrying <see cref="Secret"/>.</summary>
    public HttpClient Client()
    {
        var client = Bare();
        client.DefaultRequestHeaders.Add(SurveyCompilerServiceProtocol.SecretHeader, Secret);
        return client;
    }

    /// <summary>A client of the service that sends no secret of its own.</summary>
    public HttpClient Bare() =>
        new(App.GetTestServer().CreateHandler()) { BaseAddress = new Uri("http://therion:3100/") };

    // The application's compiler is handed clients without the secret: what it sends is its own.
    HttpClient IHttpClientFactory.CreateClient(string name) => Bare();

    /// <summary>Where a service that listens on a socket is reached.</summary>
    public string Address => App.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();

    /// <summary>Where tar-mode runs are unpacked.</summary>
    public string TarDir => Path.Combine(WorkDir, SurveyCompilerServiceProtocol.TarFolder);

    /// <summary>Where path-mode runs lie.</summary>
    public string PathDir => Path.Combine(WorkDir, SurveyCompilerServiceProtocol.PathFolder);

    /// <summary>
    /// What is left of tar-mode runs, and of anything the service does not make itself at the top of
    /// the work directory: nothing, once every run has ended. A run's directory is removed after its
    /// answer has been written, and a client can have read the whole answer a moment before that, so
    /// what remains is given a few seconds to go before it counts.
    /// </summary>
    public IReadOnlyList<string> Leftovers()
    {
        string[] own = [SurveyCompilerServiceProtocol.TarFolder, SurveyCompilerServiceProtocol.PathFolder, SurveyCompilerServiceProtocol.VolumeIdFile];
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            var left = Directory.EnumerateFileSystemEntries(WorkDir)
                .Where(e => !own.Contains(Path.GetFileName(e), StringComparer.Ordinal))
                .Concat(Directory.Exists(TarDir) ? Directory.EnumerateFileSystemEntries(TarDir) : [])
                .ToList();
            if (left.Count == 0 || DateTime.UtcNow > deadline)
            {
                return left;
            }

            Thread.Sleep(50);
        }
    }

    /// <summary>Stops the service and leaves its work directory, for a test that starts another over it.</summary>
    public async Task StopAsync()
    {
        await App.StopAsync();
        await App.DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await App.StopAsync();
            await App.DisposeAsync();
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            Directory.Delete(WorkDir, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    /// <summary>A tar of the given entries: a name with text, or a name with a link target when the text starts with <c>-&gt;</c>.</summary>
    public static byte[] Tar(params (string Name, string Text)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var writer = new TarWriter(buffer, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var (name, text) in entries)
            {
                if (text.StartsWith("->", StringComparison.Ordinal))
                {
                    writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, name) { LinkName = text[2..] });
                    continue;
                }

                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name)
                {
                    DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)),
                });
            }
        }

        return buffer.ToArray();
    }

    /// <summary>Every entry of a tar, by name, with its text; links and directories are named with an empty text.</summary>
    public static async Task<IReadOnlyDictionary<string, string>> ReadTarAsync(Stream tar)
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var reader = new TarReader(tar);
        while (await reader.GetNextEntryAsync() is { } entry)
        {
            var text = "";
            if (entry.DataStream is { } data)
            {
                using var content = new StreamReader(data);
                text = await content.ReadToEndAsync();
            }

            entries[entry.Name] = text;
        }

        return entries;
    }
}
