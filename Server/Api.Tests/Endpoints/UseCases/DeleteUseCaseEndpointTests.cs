// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using FastEndpoints;
using Shouldly;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Gaeco.UseCase.Api.Endpoints.UseCases;
using Gaeco.UseCase.Api.Services.Publishing;
using Gaeco.UseCase.Domain.Repositories;

namespace Gaeco.UseCase.Api.Tests.Endpoints.UseCases;

// Inside the namespace: otherwise the namespace Gaeco.UseCase hides the type UseCase.
using Gaeco.UseCase.Domain.Models;

public class DeleteUseCaseEndpointTests
{
    private readonly IUseCasesRepository repo;
    private readonly DeleteUseCaseEndpoint ep;

    public DeleteUseCaseEndpointTests()
    {
        repo = Substitute.For<IUseCasesRepository>();

        var logger = Substitute.For<ILogger<DeleteUseCaseEndpoint>>();

        ep = Factory.Create<DeleteUseCaseEndpoint>(
            repo,
            new UseCasePublicationSignal(),
            logger);
    }

    [Fact]
    public async Task When_EntityExists_Then_ReturnsOk()
    {
        var id = Guid.NewGuid();
        repo.DeleteUseCaseAsync(Arg.Any<Guid>()).Returns(new UseCase(id, "n", "d"));

        await ep.HandleAsync(new DeleteUseCaseRequest { Id = id.ToString() }, TestContext.Current.CancellationToken);

        ep.HttpContext.Response.StatusCode.ShouldBe(200);
        await repo.Received(1).DeleteUseCaseAsync(id);
    }

    [Fact]
    public async Task When_EntityMissing_Then_NotFound()
    {
        repo.DeleteUseCaseAsync(Arg.Any<Guid>()).Returns<Task<UseCase>>(_ => throw new OperationCanceledException());

        await ep.HandleAsync(new DeleteUseCaseRequest { Id = Guid.NewGuid().ToString() }, TestContext.Current.CancellationToken);

        ep.HttpContext.Response.StatusCode.ShouldBe(404);
    }

    [Fact]
    public async Task When_IdIsNoGuid_Then_NotFound()
    {
        await ep.HandleAsync(new DeleteUseCaseRequest { Id = "missing" }, TestContext.Current.CancellationToken);

        ep.HttpContext.Response.StatusCode.ShouldBe(404);
        await repo.DidNotReceive().DeleteUseCaseAsync(Arg.Any<Guid>());
    }

    [Fact]
    public async Task When_RepositoryThrows_Then_Throws()
    {
        repo.DeleteUseCaseAsync(Arg.Any<Guid>()).Returns<Task<UseCase>>(_ => throw new Exception("boom"));

        Func<Task> act = () => ep.HandleAsync(new DeleteUseCaseRequest { Id = Guid.NewGuid().ToString() }, TestContext.Current.CancellationToken);
        await Should.ThrowAsync<Exception>(act);
    }
}
