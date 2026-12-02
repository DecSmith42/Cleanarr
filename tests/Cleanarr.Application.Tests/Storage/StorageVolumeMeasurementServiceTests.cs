using System.Collections.Concurrent;
using Cleanarr.Application.Storage;
using Cleanarr.Domain.Storage;
using Cleanarr.Domain.Time;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cleanarr.Application.Tests.Storage;

public sealed class StorageVolumeMeasurementServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly string DiskA = VolumeModeLayouts.VolumePath("disk_a");
    private static readonly string DiskB = VolumeModeLayouts.VolumePath("disk_b");

    [Fact]
    public async Task MeasureAsync_TwoVolumesOnOneIdentity_MergeIntoOneGroup()
    {
        var source = new FakeVolumeSource();
        source.Volumes[DiskA] = new(100, 1_000);
        source.Volumes[DiskB] = new(100, 1_000);
        source.Identities[DiskA] = "dev:8:1";
        source.Identities[DiskB] = "dev:8:1";

        var set = await Service(VolumeModeLayouts.Named(null, "disk_a", "disk_b"), source).MeasureAsync();

        Assert.All(set.Volumes, volume => Assert.Equal(StorageVolumeStatus.Available, volume.Status));
        var group = Assert.Single(set.Groups);
        Assert.Equal("disk_a + disk_b", group.Name);
        Assert.Equal([Name("disk_a"), Name("disk_b")], group.Members);
        Assert.Equal(100, group.FreeBytes);
        Assert.Equal(1_000, group.TotalBytes);
        Assert.Equal(Now, group.AsOfUtc);
        Assert.False(group.IdenticalFiguresWarning);
    }

    [Fact]
    public async Task MeasureAsync_TwoIdentitiesWithEqualFigures_FormTwoGroupsWithTheWarning()
    {
        var source = new FakeVolumeSource();
        source.Volumes[DiskA] = new(100, 1_000);
        source.Volumes[DiskB] = new(100, 1_000);
        source.Identities[DiskA] = "dev:8:1";
        source.Identities[DiskB] = "dev:8:2";

        var set = await Service(VolumeModeLayouts.Named(null, "disk_a", "disk_b"), source).MeasureAsync();

        Assert.Equal(["disk_a", "disk_b"], set.Groups.Select(group => group.Name));
        Assert.All(set.Groups, group => Assert.True(group.IdenticalFiguresWarning));
    }

    [Fact]
    public async Task MeasureAsync_TwoIdentitiesWithDifferentFigures_HaveNoWarning()
    {
        var source = new FakeVolumeSource();
        source.Volumes[DiskA] = new(100, 1_000);
        source.Volumes[DiskB] = new(200, 1_000);
        source.Identities[DiskA] = "dev:8:1";
        source.Identities[DiskB] = "dev:8:2";

        var set = await Service(VolumeModeLayouts.Named(null, "disk_a", "disk_b"), source).MeasureAsync();

        Assert.Equal(2, set.Groups.Count);
        Assert.All(set.Groups, group => Assert.False(group.IdenticalFiguresWarning));
    }

    [Fact]
    public async Task MeasureAsync_UnknownIdentityWithTwoVolumes_IsIdentityUnknownAndFormsNoGroup()
    {
        var source = new FakeVolumeSource();
        source.Volumes[DiskA] = new(100, 1_000);
        source.Volumes[DiskB] = new(200, 2_000);
        source.Identities[DiskB] = "dev:8:2";

        var set = await Service(VolumeModeLayouts.Named(null, "disk_a", "disk_b"), source).MeasureAsync();

        var diskA = set.Find(Name("disk_a"))!;
        Assert.Equal(StorageVolumeStatus.IdentityUnknown, diskA.Status);
        Assert.Equal(StorageVolumeFailureCategory.IdentityUnknown, diskA.FailureCategory);
        Assert.Equal(100, diskA.FreeBytes);
        Assert.Equal(1_000, diskA.TotalBytes);
        Assert.Equal(Now, diskA.AsOfUtc);
        Assert.Null(diskA.Identity);

        Assert.Equal(StorageVolumeStatus.Available, set.Find(Name("disk_b"))!.Status);
        Assert.Equal("disk_b", Assert.Single(set.Groups).Name);
    }

    [Fact]
    public async Task MeasureAsync_UnknownIdentityWithOneVolume_StaysAvailable()
    {
        var source = new FakeVolumeSource();
        source.Volumes[DiskA] = new(100, 1_000);

        var set = await Service(VolumeModeLayouts.Named(null, "disk_a"), source).MeasureAsync();

        var diskA = Assert.Single(set.Volumes);
        Assert.Equal(StorageVolumeStatus.Available, diskA.Status);
        Assert.Null(diskA.FailureCategory);
        Assert.Null(diskA.Identity);
        Assert.Equal("disk_a", Assert.Single(set.Groups).Name);
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(InvalidOperationException))]
    public async Task MeasureAsync_OneVolumeFailing_DoesNotAffectAnother(Type exceptionType)
    {
        var source = new FakeVolumeSource();
        source.Failures[DiskA] = (Exception)Activator.CreateInstance(exceptionType, $"Cannot read {DiskA}.")!;
        source.Volumes[DiskB] = new(200, 2_000);
        source.Identities[DiskB] = "dev:8:2";

        var set = await Service(VolumeModeLayouts.Named(null, "disk_a", "disk_b"), source).MeasureAsync();

        var diskA = set.Find(Name("disk_a"))!;
        Assert.Equal(StorageVolumeStatus.Failed, diskA.Status);
        Assert.Equal(StorageVolumeFailureCategory.MeasurementFailed, diskA.FailureCategory);
        Assert.Null(diskA.FreeBytes);
        Assert.Null(diskA.Identity);

        var diskB = set.Find(Name("disk_b"))!;
        Assert.Equal(StorageVolumeStatus.Available, diskB.Status);
        Assert.Equal(200, diskB.FreeBytes);
        Assert.Equal("disk_b", Assert.Single(set.Groups).Name);
    }

    [Fact]
    public async Task MeasureAsync_WhenIdentityCannotBeRead_IsFailed()
    {
        var source = new FakeVolumeSource();
        source.Volumes[DiskA] = new(100, 1_000);
        source.IdentityFailures[DiskA] = new IOException($"Cannot inspect {DiskA}.");

        var set = await Service(VolumeModeLayouts.Named(null, "disk_a"), source).MeasureAsync();

        var diskA = Assert.Single(set.Volumes);
        Assert.Equal(StorageVolumeStatus.Failed, diskA.Status);
        Assert.Equal(StorageVolumeFailureCategory.MeasurementFailed, diskA.FailureCategory);
        Assert.Empty(set.Groups);
    }

    [Fact]
    public async Task MeasureAsync_WhenTheVolumeIsNotReady_IsUnavailableAndNotIdentified()
    {
        var source = new FakeVolumeSource();
        source.Volumes[DiskA] = null;
        source.Identities[DiskA] = "dev:8:1";

        var set = await Service(VolumeModeLayouts.Named(null, "disk_a"), source).MeasureAsync();

        var diskA = Assert.Single(set.Volumes);
        Assert.Equal(StorageVolumeStatus.Unavailable, diskA.Status);
        Assert.Equal(StorageVolumeFailureCategory.NotReady, diskA.FailureCategory);
        Assert.Null(diskA.FreeBytes);
        Assert.Empty(source.IdentifiedPaths);
        Assert.Empty(set.Groups);
    }

    [Fact]
    public async Task MeasureAsync_WhenFreeExceedsTotal_IsInvalidWithItsFigures()
    {
        var source = new FakeVolumeSource();
        source.Volumes[DiskA] = new(2_000, 1_000);
        source.Identities[DiskA] = "dev:8:1";

        var set = await Service(VolumeModeLayouts.Named(null, "disk_a"), source).MeasureAsync();

        var diskA = Assert.Single(set.Volumes);
        Assert.Equal(StorageVolumeStatus.Invalid, diskA.Status);
        Assert.Equal(StorageVolumeFailureCategory.Invalid, diskA.FailureCategory);
        Assert.Equal(2_000, diskA.FreeBytes);
        Assert.Equal(1_000, diskA.TotalBytes);
        Assert.Empty(set.Groups);
    }

    [Fact]
    public async Task MeasureAsync_WhenTheMeasurementIsFutureDated_IsInvalid()
    {
        var source = new FakeVolumeSource();
        source.Volumes[DiskA] = new(100, 1_000);

        // The measurer reads the clock for the measurement time, then the service reads it again to check it.
        var clock = new SequenceClock(Now.AddMinutes(1), Now);

        var set = await Service(VolumeModeLayouts.Named(null, "disk_a"), source, clock).MeasureAsync();

        var diskA = Assert.Single(set.Volumes);
        Assert.Equal(StorageVolumeStatus.Invalid, diskA.Status);
        Assert.Equal(StorageVolumeFailureCategory.Invalid, diskA.FailureCategory);
        Assert.Equal(Now.AddMinutes(1), diskA.AsOfUtc);
        Assert.Empty(set.Groups);
    }

    [Fact]
    public async Task MeasureAsync_InAContainerWithOnlyTheRootMount_IsFailedNotMountedWithoutMeasuring()
    {
        // The fake throws NotSupportedException, which is not a measurement failure, if anything is measured.
        var set = await Service(VolumeModeLayouts.TwoVolumes(), new ContainerRootOnlyVolumeSource()).MeasureAsync();

        Assert.Equal(2, set.Volumes.Count);
        Assert.All(set.Volumes,
            volume =>
            {
                Assert.Equal(StorageVolumeStatus.Failed, volume.Status);
                Assert.Equal(StorageVolumeFailureCategory.NotMounted, volume.FailureCategory);
            });
        Assert.Empty(set.Groups);
    }

    [Fact]
    public async Task MeasureAsync_MeasuresVolumesInNameOrder()
    {
        var source = new FakeVolumeSource();

        foreach (var name in new[] { "disk_c", "disk_a", "disk_b" })
        {
            source.Volumes[VolumeModeLayouts.VolumePath(name)] = new(100, 1_000);
            source.Identities[VolumeModeLayouts.VolumePath(name)] = $"id-{name}";
        }

        var set = await Service(VolumeModeLayouts.Named(null, "disk_c", "disk_a", "disk_b"), source).MeasureAsync();

        Assert.Equal([DiskA, DiskB, VolumeModeLayouts.VolumePath("disk_c")], source.MeasuredPaths);
        Assert.Equal(["disk_a", "disk_b", "disk_c"], set.Volumes.Select(volume => volume.Name.Value));
    }

    [Fact]
    public async Task MeasureAsync_MeasuresAgainOnEveryCall()
    {
        var source = new FakeVolumeSource();
        source.Volumes[DiskA] = new(100, 1_000);
        var service = Service(VolumeModeLayouts.Named(null, "disk_a"), source);

        await service.MeasureAsync();
        await service.MeasureAsync();

        Assert.Equal(2, source.CallsTo(DiskA));
    }

    [Fact]
    public async Task MeasureAsync_WhenAVolumeBlocks_TimesOutAndDoesNotCallAgainUntilTheBlockedCallReturns()
    {
        var source = new FakeVolumeSource();
        source.Volumes[DiskA] = new(100, 1_000);
        using var gate = new ManualResetEventSlim(false);
        source.Gates[DiskA] = gate;
        var time = new ManualTimeProvider();

        var service = Service(VolumeModeLayouts.Named(null, "disk_a"), source, time: time);

        try
        {
            var firstCall = service.MeasureAsync();

            // The call is blocked on the gate, so expiring the timeout now is the only way the wait can end.
            await source.WhenMeasuring(DiskA);
            Assert.False(firstCall.IsCompleted);
            time.ExpireTimers();

            var first = await firstCall;

            AssertTimedOut(Assert.Single(first.Volumes));
            Assert.Empty(first.Groups);
            Assert.Equal(1, source.CallsTo(DiskA));

            // The first call is still blocked on the gate, so the volume is reported again without a new call or wait.
            var second = await service.MeasureAsync();

            AssertTimedOut(Assert.Single(second.Volumes));
            Assert.Equal(1, source.CallsTo(DiskA));
            Assert.Equal(0, time.PendingTimers);
        }
        finally
        {
            gate.Set();
        }

        // Once the abandoned call has returned, the next call measures normally. Its task completes once the measurer
        // returns, which nothing outside the service can observe, and until then a call reports a timeout again. No
        // timeout can expire, so this only waits for that task; no assertion depends on how long it takes.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        StorageVolumeMeasurementEntry diskA;

        do
        {
            diskA = Assert.Single((await service.MeasureAsync()).Volumes);

            if (diskA.Status == StorageVolumeStatus.Available)
                break;

            AssertTimedOut(diskA);
            await Task.Delay(TimeSpan.FromMilliseconds(10));
        } while (DateTime.UtcNow < deadline);

        Assert.Equal(StorageVolumeStatus.Available, diskA.Status);
        Assert.Equal(100, diskA.FreeBytes);
        Assert.Equal(2, source.CallsTo(DiskA));
    }

    [Fact]
    public async Task MeasureAsync_WithTheDefaultTimeProvider_TimesOutABlockedVolume()
    {
        var source = new FakeVolumeSource();
        source.Volumes[DiskA] = new(100, 1_000);
        using var gate = new ManualResetEventSlim(false);
        source.Gates[DiskA] = gate;

        // The public constructor keeps the system time provider. The gate stays shut until the call returns, so the
        // real timeout is the only thing that can end the wait, however late the measurement starts.
        var layout = VolumeModeLayouts.Named(TimeSpan.FromMilliseconds(50), "disk_a");

        var service = new StorageVolumeMeasurementService(layout,
            source,
            new FrozenClock(Now),
            NullLogger<StorageVolumeMeasurementService>.Instance);

        try
        {
            AssertTimedOut(Assert.Single((await service.MeasureAsync()).Volumes));
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public async Task MeasureAsync_ConcurrentCallers_ShareOneCallPerVolume()
    {
        var source = new FakeVolumeSource();
        source.Volumes[DiskA] = new(100, 1_000);
        using var gate = new ManualResetEventSlim(false);
        source.Gates[DiskA] = gate;

        var service = Service(VolumeModeLayouts.Named(null, "disk_a"), source);

        Task<StorageVolumeMeasurementSet> first;
        Task<StorageVolumeMeasurementSet> second;

        try
        {
            // Two pages loading at once, both while the volume's only call is still running. Each joins the call
            // before it returns, so both have joined once the call is blocked on the gate.
            first = service.MeasureAsync();
            second = service.MeasureAsync();

            await source.WhenMeasuring(DiskA);
        }
        finally
        {
            gate.Set();
        }

        var sets = await Task.WhenAll(first, second);

        Assert.All(sets, set => Assert.Equal(StorageVolumeStatus.Available, Assert.Single(set.Volumes).Status));
        Assert.Equal(1, source.CallsTo(DiskA));
    }

    [Fact]
    public async Task MeasureAsync_WhenTheCallerIsAlreadyCancelled_ThrowsWithoutMeasuring()
    {
        var source = new FakeVolumeSource();
        source.Volumes[DiskA] = new(100, 1_000);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service(VolumeModeLayouts.Named(null, "disk_a"), source).MeasureAsync(cancellation.Token));

        Assert.Empty(source.MeasuredPaths);
    }

    [Fact]
    public async Task MeasureAsync_WhenTheCallerCancelsDuringAMeasurement_Throws()
    {
        var source = new FakeVolumeSource();
        source.Volumes[DiskA] = new(100, 1_000);
        using var gate = new ManualResetEventSlim(false);
        source.Gates[DiskA] = gate;
        using var cancellation = new CancellationTokenSource();

        // The test's time provider never expires the timeout, so only the cancellation can end the wait.
        var service = Service(VolumeModeLayouts.Named(null, "disk_a"), source);

        try
        {
            var call = service.MeasureAsync(cancellation.Token);

            await source.WhenMeasuring(DiskA);
            await cancellation.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public async Task MeasureAsync_LogsNameTheLabelAndCategoryButNeverAPathOrExceptionMessage()
    {
        var source = new FakeVolumeSource();
        source.Failures[DiskA] = new IOException($"Cannot read {DiskA}/Sample Film.");
        var logger = new RecordingLogger();

        await new StorageVolumeMeasurementService(VolumeModeLayouts.Named(null, "disk_a"),
                source,
                new FrozenClock(Now),
                logger)
            .MeasureAsync();

        var message = Assert.Single(logger.Messages);
        Assert.Contains("disk_a", message);
        Assert.Contains(nameof(StorageVolumeFailureCategory.MeasurementFailed), message);
        Assert.DoesNotContain("/media", message);
        Assert.DoesNotContain("Sample Film", message);
    }

    [Fact]
    public async Task Unconfigured_ReportsEveryVolumeFailed()
    {
        var set = await new UnconfiguredStorageVolumeMeasurementService(VolumeModeLayouts.TwoVolumes()).MeasureAsync();

        Assert.Equal(["disk_a", "disk_b"], set.Volumes.Select(volume => volume.Name.Value));
        Assert.All(set.Volumes,
            volume =>
            {
                Assert.Equal(StorageVolumeStatus.Failed, volume.Status);
                Assert.Equal(StorageVolumeFailureCategory.MeasurementFailed, volume.FailureCategory);
            });
        Assert.Empty(set.Groups);
    }

    [Fact]
    public async Task Unconfigured_WhenCancelled_Throws()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new UnconfiguredStorageVolumeMeasurementService(VolumeModeLayouts.TwoVolumes())
                .MeasureAsync(cancellation.Token));
    }

    private static void AssertTimedOut(StorageVolumeMeasurementEntry entry)
    {
        Assert.Equal(StorageVolumeStatus.Failed, entry.Status);
        Assert.Equal(StorageVolumeFailureCategory.TimedOut, entry.FailureCategory);
        Assert.Null(entry.FreeBytes);
    }

    /// <summary>
    ///     Builds the service with a <see cref="ManualTimeProvider" />, so no measurement times out unless the test
    ///     expires the timeout itself.
    /// </summary>
    private static StorageVolumeMeasurementService Service(
        StorageLayout layout,
        IStorageVolumeSource source,
        IClock? clock = null,
        ManualTimeProvider? time = null) =>
        new(layout, source, clock ?? new FrozenClock(Now), NullLogger<StorageVolumeMeasurementService>.Instance)
        {
            TimeoutProvider = time ?? new ManualTimeProvider(),
        };

    private static StorageVolumeName Name(string value) => StorageVolumeName.Create(value);

    /// <summary>
    ///     A host that measures any directory, with per-path space, identities, injected failures, and gates that hold
    ///     a measurement until they are set. Setup happens before the service runs; calls are recorded under a lock
    ///     because measurements run on the thread pool.
    /// </summary>
    private sealed class FakeVolumeSource : IStorageVolumeSource
    {
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _entered = new();
        private readonly List<string> _identified = [];
        private readonly Lock _lock = new();
        private readonly List<string> _measured = [];

        public Dictionary<string, StorageVolumeSpace?> Volumes { get; } = [];

        public Dictionary<string, string> Identities { get; } = [];

        public Dictionary<string, Exception> Failures { get; } = [];

        public Dictionary<string, Exception> IdentityFailures { get; } = [];

        public Dictionary<string, ManualResetEventSlim> Gates { get; } = [];

        public IReadOnlyList<string> MeasuredPaths
        {
            get
            {
                lock (_lock)
                    return [.. _measured];
            }
        }

        public IReadOnlyList<string> IdentifiedPaths
        {
            get
            {
                lock (_lock)
                    return [.. _identified];
            }
        }

        public bool MeasuresAnyDirectory => true;

        public bool RefusesRootMount => false;

        public bool DirectoryExists(string path) => true;

        public string ResolvePath(string path) => path;

        public IReadOnlyList<string> GetMountPoints() =>
            throw new NotSupportedException("A host that measures any directory has no mount points to match.");

        public StorageVolumeSpace? Measure(string path)
        {
            lock (_lock)
                _measured.Add(path);

            Entered(path).TrySetResult();

            // Bounded so a failed test can never leave a thread pool thread blocked for good.
            if (Gates.TryGetValue(path, out var gate))
                gate.Wait(TimeSpan.FromSeconds(60));

            if (Failures.TryGetValue(path, out var failure))
                throw failure;

            return Volumes.TryGetValue(path, out var space)
                ? space
                : throw new NotSupportedException($"'{path}' is not a fake volume.");
        }

        public string? GetVolumeIdentity(string measuredTarget)
        {
            lock (_lock)
                _identified.Add(measuredTarget);

            if (IdentityFailures.TryGetValue(measuredTarget, out var failure))
                throw failure;

            return Identities.GetValueOrDefault(measuredTarget);
        }

        public int CallsTo(string path)
        {
            lock (_lock)
                return _measured.Count(measured => measured == path);
        }

        /// <summary>
        ///     Completes once the first measurement of the path has started, so a test knows a gated call is blocked.
        ///     Bounded so a broken test fails instead of hanging.
        /// </summary>
        public Task WhenMeasuring(string path) =>
            Entered(path).Task.WaitAsync(TimeSpan.FromSeconds(30));

        private TaskCompletionSource Entered(string path) =>
            _entered.GetOrAdd(path, static _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
    }

    /// <summary>
    ///     A time provider whose timers never fire on their own: <see cref="ExpireTimers" /> fires every pending one,
    ///     which is how a test makes a measurement time out at a chosen moment.
    /// </summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        private readonly Lock _lock = new();
        private readonly List<ManualTimer> _timers = [];

        public int PendingTimers
        {
            get
            {
                lock (_lock)
                    return _timers.Count;
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state);

            lock (_lock)
                _timers.Add(timer);

            return timer;
        }

        public void ExpireTimers()
        {
            ManualTimer[] due;

            lock (_lock)
            {
                due = [.. _timers];
                _timers.Clear();
            }

            foreach (var timer in due)
                timer.Fire();
        }

        private void Remove(ManualTimer timer)
        {
            lock (_lock)
                _timers.Remove(timer);
        }

        private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose() => owner.Remove(this);

            public ValueTask DisposeAsync()
            {
                Dispose();

                return ValueTask.CompletedTask;
            }

            public void Fire() => callback(state);
        }
    }

    /// <summary>Returns each reading in turn, then repeats the last one.</summary>
    private sealed class SequenceClock(params DateTimeOffset[] readings) : IClock
    {
        private int _next;

        public DateTimeOffset UtcNow =>
            readings[Math.Min(Interlocked.Increment(ref _next) - 1, readings.Length - 1)];
    }

    private sealed class RecordingLogger : ILogger<StorageVolumeMeasurementService>
    {
        private readonly Lock _lock = new();
        private readonly List<string> _messages = [];

        public IReadOnlyList<string> Messages
        {
            get
            {
                lock (_lock)
                    return [.. _messages];
            }
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull =>
            null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (_lock)
                _messages.Add(formatter(state, exception) + (exception is null ? "" : " " + exception));
        }
    }
}
