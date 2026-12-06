using System.Net;
using Cleanarr.Application.Storage;
using Cleanarr.Application.Tests.Automation;
using Cleanarr.Application.Tests.Television;
using Cleanarr.Radarr;
using Cleanarr.Sonarr;
using Microsoft.Extensions.Logging;

namespace Cleanarr.Application.Tests.Storage;

public sealed class RecycleBinStatusServiceTests
{
    private const string LeakyMessage = "Synthetic failure at radarr.example/synthetic/recycle";

    [Theory]
    [InlineData(true, RecycleBinState.Configured)]
    [InlineData(false, RecycleBinState.NotConfigured)]
    public async Task Radarr_ReportsTheFlag(bool configured, RecycleBinState expected)
    {
        var harness = new Harness();
        harness.Radarr.Settings = new RadarrMediaManagementSettings(configured);

        Assert.Equal(expected, await harness.Service.GetRadarrAsync());
        Assert.Empty(harness.Logger.Entries);
    }

    [Theory]
    [InlineData(true, RecycleBinState.Configured)]
    [InlineData(false, RecycleBinState.NotConfigured)]
    public async Task Sonarr_ReportsTheFlag(bool configured, RecycleBinState expected)
    {
        var harness = new Harness();
        harness.Sonarr.MediaManagementSettings = new SonarrMediaManagementSettings(true, configured);

        Assert.Equal(expected, await harness.Service.GetSonarrAsync());
        Assert.Empty(harness.Logger.Entries);
    }

    public static TheoryData<Exception> Failures() =>
    [
        new HttpRequestException(LeakyMessage),
        new HttpRequestException(LeakyMessage, null, HttpStatusCode.Unauthorized),
        new InvalidDataException(LeakyMessage),
        new TaskCanceledException(LeakyMessage),
        new InvalidOperationException(LeakyMessage),
    ];

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task AFailedRadarrRead_IsUnknown_NeverNotConfigured(Exception failure)
    {
        var harness = new Harness();
        harness.Radarr.Failure = failure;

        Assert.Equal(RecycleBinState.Unknown, await harness.Service.GetRadarrAsync());
        AssertLoggedWithoutTheMessage(harness, "Radarr", failure);
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task AFailedSonarrRead_IsUnknown_NeverNotConfigured(Exception failure)
    {
        var harness = new Harness();
        harness.Sonarr.MediaManagementException = failure;

        Assert.Equal(RecycleBinState.Unknown, await harness.Service.GetSonarrAsync());
        AssertLoggedWithoutTheMessage(harness, "Sonarr", failure);
    }

    [Fact]
    public async Task AStalledRead_IsUnknown_AfterTheReadTimeout()
    {
        var harness = new Harness(TimeSpan.FromMilliseconds(100));
        harness.Radarr.Stalls = true;
        harness.Sonarr.MediaManagementStalls = true;

        Assert.Equal(RecycleBinState.Unknown,
            await harness.Service.GetRadarrAsync().WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.Equal(RecycleBinState.Unknown,
            await harness.Service.GetSonarrAsync().WaitAsync(TimeSpan.FromSeconds(30)));

        Assert.Equal(2, harness.Logger.Entries.Count);
    }

    [Fact]
    public async Task ACanceledRead_Throws()
    {
        var harness = new Harness();
        harness.Radarr.Settings = new RadarrMediaManagementSettings(true);
        harness.Sonarr.MediaManagementSettings = new SonarrMediaManagementSettings(false, true);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            harness.Service.GetRadarrAsync(cancellation.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            harness.Service.GetSonarrAsync(cancellation.Token));
    }

    [Fact]
    public void Text_WarnsOnlyWhenConfiguredOrUnknown_AndNamesOnlyTheManager()
    {
        Assert.Null(RecycleBinText.Warning("Radarr", RecycleBinState.NotConfigured));

        var configured = RecycleBinText.Warning("Radarr", RecycleBinState.Configured);
        var unknown = RecycleBinText.Warning("Sonarr", RecycleBinState.Unknown);

        Assert.NotNull(configured);
        Assert.Contains("Radarr has a recycle bin configured", configured, StringComparison.Ordinal);
        Assert.Contains("may not be freed until the recycle bin is emptied", configured, StringComparison.Ordinal);

        Assert.NotNull(unknown);
        Assert.Contains("could not read Sonarr's recycle-bin setting", unknown, StringComparison.Ordinal);
        Assert.Contains("is unknown", unknown, StringComparison.Ordinal);
    }

    private static void AssertLoggedWithoutTheMessage(Harness harness, string manager, Exception failure)
    {
        var (level, message) = Assert.Single(harness.Logger.Entries);
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains(manager, message, StringComparison.Ordinal);
        Assert.Contains(failure.GetType().Name, message, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic", message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("radarr.example", message, StringComparison.Ordinal);
    }

    private sealed class Harness
    {
        public Harness(TimeSpan? readTimeout = null) =>
            Service = readTimeout is { } timeout
                ? new RecycleBinStatusService(Radarr, Sonarr, Logger) { ReadTimeout = timeout }
                : new RecycleBinStatusService(Radarr, Sonarr, Logger);

        public SettingsRadarrClient Radarr { get; } = new();

        public TvSonarrClient Sonarr { get; } = new();

        public CapturingLogger<RecycleBinStatusService> Logger { get; } = new();

        public RecycleBinStatusService Service { get; }
    }

    private sealed class SettingsRadarrClient : IRadarrClient
    {
        public RadarrMediaManagementSettings Settings { get; set; }

        public Exception? Failure { get; set; }

        public bool Stalls { get; set; }

        public async Task<RadarrMediaManagementSettings> GetMediaManagementSettingsAsync(
            CancellationToken cancellationToken = default)
        {
            if (Stalls)
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            return Failure is null
                ? Settings
                : throw Failure;
        }

        public Task<RadarrSystemStatus> GetSystemStatusAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RadarrMovie[]> GetMoviesAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<RadarrImportListMovie[]> GetImportListMoviesAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeleteMovieAsync(int movieId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Reading the recycle-bin setting never deletes.");
    }
}
