// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Gaeco.UseCase.Api.DTOs;
using Gaeco.UseCase.Api.Hubs;
using Gaeco.UseCase.Api.Services;
using Gaeco.UseCase.Api.Services.Publishing;

namespace Gaeco.UseCase.Api.Tests.Services;

public class ProgressBroadcastWorkerTests
{
    private readonly UseCasePublicationProgress _progress = new();
    private readonly IClientProxy _clients = Substitute.For<IClientProxy>();
    private readonly List<IReadOnlyList<PublicationProgressDto>> _sent = [];

    public ProgressBroadcastWorkerTests()
    {
        _clients.SendCoreAsync(ProgressHub.ProgressChangedEvent, Arg.Any<object?[]>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                lock (_sent)
                    _sent.Add((IReadOnlyList<PublicationProgressDto>)call.Arg<object?[]>()[0]!);
                return Task.CompletedTask;
            });
    }

    [Fact]
    public async Task ExecuteAsync_SendsWhenTheStreamReportsAChange()
    {
        await using var worker = await StartAsync();

        // Nothing reported: nothing is sent, nothing is compared on a timer.
        await Task.Delay(ProgressBroadcastWorker.Interval * 3, TestContext.Current.CancellationToken);
        Sent().ShouldBeEmpty();

        _progress.ChangesKnown(3);
        await WaitUntilAsync(() => Sent().Count == 1);
        await Task.Delay(ProgressBroadcastWorker.Interval * 3, TestContext.Current.CancellationToken);

        var sent = Sent().ShouldHaveSingleItem();
        sent.ShouldBe([new PublicationProgressDto("useCases", 3, 0, null, Retrying: false, Rereading: false)]);
    }

    [Fact]
    public async Task ExecuteAsync_ReportedWithoutVisibleChange_SendsNothing()
    {
        await using var worker = await StartAsync();

        // Nothing was being read back: reported, but the state is what was sent.
        _progress.ReadBackEnded();
        await Task.Delay(ProgressBroadcastWorker.Interval * 2, TestContext.Current.CancellationToken);

        Sent().ShouldBeEmpty();
    }

    [Fact]
    public async Task ExecuteAsync_ManyChanges_SendsAtMostOncePerInterval_AndTheLastState()
    {
        await using var worker = await StartAsync();
        var useCase = Guid.NewGuid();

        _progress.ChangesKnown(1000);
        var started = DateTime.UtcNow;
        for (var i = 0; i < 1000; i++)
        {
            _progress.Sent(useCase);
            if (i % 100 == 0)
                await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        var elapsed = DateTime.UtcNow - started;
        await WaitUntilAsync(() => Sent().LastOrDefault()?[0].Applied == 1000);

        // The first change goes out at once, then at most one message per interval.
        Sent().Count.ShouldBeLessThanOrEqualTo(2 + (int)(elapsed / ProgressBroadcastWorker.Interval));
        Sent()[^1].ShouldBe([new PublicationProgressDto("useCases", 0, 1000, useCase.ToString(), Retrying: false, Rereading: false)]);
    }

    private async Task<RunningWorker> StartAsync()
    {
        var hub = Substitute.For<IHubContext<ProgressHub>>();
        hub.Clients.All.Returns(_clients);
        var worker = new ProgressBroadcastWorker(_progress, hub, NullLogger<ProgressBroadcastWorker>.Instance);
        await worker.StartAsync(TestContext.Current.CancellationToken);
        return new RunningWorker(worker);
    }

    private sealed class RunningWorker(ProgressBroadcastWorker worker) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await worker.StopAsync(CancellationToken.None);
    }

    private List<IReadOnlyList<PublicationProgressDto>> Sent()
    {
        lock (_sent)
            return [.. _sent];
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            (DateTime.UtcNow < deadline).ShouldBeTrue("The condition was not met in time.");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }
}
