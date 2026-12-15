// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.UseCase.Projection.Internal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using Gaeco.UseCase.Contracts;

namespace Gaeco.UseCase.Projection.Tests;

/// <summary>The cleanup of <see cref="IUseCaseDataOwner"/> data, with a fake projection and clock.</summary>
public sealed class UseCaseDataCleanupTests : IAsyncDisposable
{
    private static readonly TimeSpan Grace = TimeSpan.FromMinutes(5);

    private readonly FakeProgress _progress = new();
    private readonly FakeData _data = new();
    private readonly ManualTime _time = new();
    private readonly ServiceProvider _provider;
    private readonly UseCaseDataCleanup _cleanup;

    public UseCaseDataCleanupTests()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddUseCaseDataOwner<FakeOwner>();
        services.AddSingleton<IUseCaseProjectionProgress>(_progress);
        services.AddSingleton(_data);
        services.AddScoped<IUseCaseCatalog, FakeCatalog>();
        _provider = services.BuildServiceProvider();
        _cleanup = _provider.GetServices<IHostedService>().OfType<UseCaseDataCleanup>().Single();
        _cleanup.Grace = Grace;
        _cleanup.Time = _time;
    }

    public ValueTask DisposeAsync() => _provider.DisposeAsync();

    [Fact]
    public async Task Round_HeldUseCaseMissingPastGraceWhileCaughtUp_IsForgotten()
    {
        _progress.Set(caughtUp: true, rebuilding: false);
        _data.Held.Add(TestEvents.UseCase1);

        var first = await _cleanup.RunRoundAsync(TestContext.Current.CancellationToken);
        _time.Advance(Grace - TimeSpan.FromSeconds(1));
        await _cleanup.RunRoundAsync(TestContext.Current.CancellationToken);

        Assert.Equal(Grace, first.NextDeadline);
        Assert.Empty(_data.Forgotten);

        _time.Advance(TimeSpan.FromSeconds(1));
        var due = await _cleanup.RunRoundAsync(TestContext.Current.CancellationToken);

        Assert.Equal([TestEvents.UseCase1], _data.Forgotten);
        Assert.False(due.Failed);
        Assert.Null(due.NextDeadline);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task Round_ProjectionNotCaughtUpOrRebuilding_DoesNothing(bool caughtUp, bool rebuilding)
    {
        _progress.Set(caughtUp, rebuilding);
        _data.Held.Add(TestEvents.UseCase1);

        await _cleanup.RunRoundAsync(TestContext.Current.CancellationToken);
        _time.Advance(Grace * 2);
        var round = await _cleanup.RunRoundAsync(TestContext.Current.CancellationToken);

        Assert.Empty(_data.Forgotten);
        Assert.Null(round.NextDeadline);

        // The grace starts once the projection is caught up.
        _progress.Set(caughtUp: true, rebuilding: false);
        var caughtUpRound = await _cleanup.RunRoundAsync(TestContext.Current.CancellationToken);

        Assert.Empty(_data.Forgotten);
        Assert.Equal(Grace, caughtUpRound.NextDeadline);
    }

    [Fact]
    public async Task Round_UseCaseReappears_IsNotForgotten()
    {
        _progress.Set(caughtUp: true, rebuilding: false);
        _data.Held.Add(TestEvents.UseCase1);

        await _cleanup.RunRoundAsync(TestContext.Current.CancellationToken);
        _data.Known.Add(TestEvents.UseCase1);
        _time.Advance(Grace);
        var reappeared = await _cleanup.RunRoundAsync(TestContext.Current.CancellationToken);

        Assert.Empty(_data.Forgotten);
        Assert.Null(reappeared.NextDeadline);

        // Missing again: the grace starts over.
        _data.Known.Remove(TestEvents.UseCase1);
        var missingAgain = await _cleanup.RunRoundAsync(TestContext.Current.CancellationToken);

        Assert.Empty(_data.Forgotten);
        Assert.Equal(Grace, missingAgain.NextDeadline);
    }

    [Fact]
    public async Task Round_UseCaseReappearsBeforeForgetting_IsNotForgotten()
    {
        _progress.Set(caughtUp: true, rebuilding: false);
        _data.Held.Add(TestEvents.UseCase1);
        await _cleanup.RunRoundAsync(TestContext.Current.CancellationToken);
        _time.Advance(Grace);

        // The listing still lacks it; the check in the new scope finds it.
        _data.FoundOnCheck.Add(TestEvents.UseCase1);
        var round = await _cleanup.RunRoundAsync(TestContext.Current.CancellationToken);

        Assert.Empty(_data.Forgotten);
        Assert.False(round.Failed);
    }

    [Fact]
    public async Task StartAsync_WithoutProjection_FailsWithAClearMessage()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddUseCaseDataOwner<FakeOwner>();
        services.AddUseCaseDataOwner<OtherFakeOwner>();
        services.AddSingleton(_data);
        await using var provider = services.BuildServiceProvider();
        var cleanup = Assert.Single(provider.GetServices<IHostedService>());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => cleanup.StartAsync(TestContext.Current.CancellationToken));

        Assert.Contains(nameof(UseCaseProjectionServiceCollectionExtensions.AddUseCaseProjection), error.Message);
    }

    public sealed class FakeData
    {
        public HashSet<Guid> Held { get; } = [];
        public HashSet<Guid> Known { get; } = [];
        public HashSet<Guid> FoundOnCheck { get; } = [];
        public List<Guid> Forgotten { get; } = [];
    }

    public class FakeOwner(FakeData data) : IUseCaseDataOwner
    {
        public Task<IReadOnlyCollection<Guid>> HeldUseCasesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<Guid>>([.. data.Held]);

        public Task ForgetAsync(Guid useCaseId, CancellationToken cancellationToken)
        {
            data.Held.Remove(useCaseId);
            data.Forgotten.Add(useCaseId);
            return Task.CompletedTask;
        }
    }

    public sealed class OtherFakeOwner(FakeData data) : FakeOwner(data);

    private sealed class FakeCatalog(FakeData data) : IUseCaseCatalog
    {
        public Task<IReadOnlyList<UseCaseInfo>> GetUseCasesAsync(CancellationToken cancellationToken = default) =>
            GetUseCasesAsync(data.Known, cancellationToken);

        public Task<IReadOnlyList<UseCaseInfo>> GetUseCasesAsync(IEnumerable<Guid> useCaseIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UseCaseInfo>>([.. useCaseIds.Where(data.Known.Contains).Select(Info)]);

        public Task<UseCaseInfo?> FindUseCaseAsync(Guid useCaseId, CancellationToken cancellationToken = default) =>
            Task.FromResult(data.Known.Contains(useCaseId) || data.FoundOnCheck.Contains(useCaseId) ? Info(useCaseId) : null);

        private static UseCaseInfo Info(Guid useCaseId) => new(useCaseId, useCaseId.ToString(), null);
    }

    private sealed class FakeProgress : IUseCaseProjectionProgress
    {
        public UseCaseProjectionProgress Current { get; private set; } = new();

        public event EventHandler? Changed;

        public void Set(bool caughtUp, bool rebuilding)
        {
            Current = new UseCaseProjectionProgress
            {
                Topics = new Dictionary<string, UseCaseTopicProgress>
                {
                    [UseCaseTopics.UseCases] = new() { CaughtUp = caughtUp, Rebuilding = rebuilding },
                },
            };
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
