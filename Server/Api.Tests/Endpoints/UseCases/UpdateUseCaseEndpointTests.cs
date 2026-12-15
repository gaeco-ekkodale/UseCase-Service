// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Shouldly;
using NSubstitute;
using Bogus;
using Microsoft.Extensions.Logging;
using Gaeco.UseCase.Domain.Repositories;
using Gaeco.UseCase.Api.Endpoints.UseCases;
using Gaeco.UseCase.Api.Services.Publishing;
using FastEndpoints;
using System.Security.Claims;

namespace Gaeco.UseCase.Api.Tests.Endpoints.UseCases;

// Inside the namespace: otherwise the namespace Gaeco.UseCase hides the type UseCase.
using Gaeco.UseCase.Domain.Models;

public class UpdateUseCaseEndpointTests
{
    private readonly Faker _faker = new();
    private readonly IUseCasesRepository repo;
    private readonly UpdateUseCaseEndpoint ep;

    public UpdateUseCaseEndpointTests()
    {
        repo = Substitute.For<IUseCasesRepository>();

        var logger = Substitute.For<ILogger<UpdateUseCaseEndpoint>>();

        ep = Factory.Create<UpdateUseCaseEndpoint>(
            repo,
            new UseCasePublicationSignal(),
            logger);
    }

    [Fact]
    public async Task When_EntityExists_Then_UpdatesAndReturnsOk()
    {
        var updated = new UseCase(Guid.NewGuid(), _faker.Commerce.ProductName(), _faker.Lorem.Sentence());
        repo.UpdateUseCaseAsync(Arg.Any<UseCase>()).Returns(updated);
        var req = new UpdateUseCaseRequest { Id = updated.Id.ToString(), Name = updated.Name, Description = updated.Description };

        await ep.HandleAsync(req, TestContext.Current.CancellationToken);

        ep.HttpContext.Response.StatusCode.ShouldBe(200);
        await repo.Received(1).UpdateUseCaseAsync(Arg.Is<UseCase>(u => u.Id == updated.Id));
    }

    [Fact]
    public async Task When_NameIsTakenByAnother_Then_Returns409_AndItsOwnNameIsNot()
    {
        var own = new UseCase(Guid.NewGuid(), "Energy monitoring", "");
        repo.GetAllUseCasesAsync().Returns([own, new UseCase(Guid.NewGuid(), "Room booking", "")]);
        repo.UpdateUseCaseAsync(Arg.Any<UseCase>()).Returns(call => call.Arg<UseCase>());

        await ep.HandleAsync(new UpdateUseCaseRequest { Id = own.Id.ToString(), Name = "ROOM BOOKING" }, TestContext.Current.CancellationToken);
        ep.HttpContext.Response.StatusCode.ShouldBe(409);

        var again = Factory.Create<UpdateUseCaseEndpoint>(repo, new UseCasePublicationSignal(), Substitute.For<ILogger<UpdateUseCaseEndpoint>>());
        await again.HandleAsync(new UpdateUseCaseRequest { Id = own.Id.ToString(), Name = "Energy Monitoring" }, TestContext.Current.CancellationToken);
        again.HttpContext.Response.StatusCode.ShouldBe(200);
        await repo.Received(1).UpdateUseCaseAsync(Arg.Any<UseCase>());
    }

    [Fact]
    public async Task When_Updated_Then_WhenAndByWhomAreRecorded_AndAMissingDescriptionIsEmpty()
    {
        var endpoint = Factory.Create<UpdateUseCaseEndpoint>(
            context => context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("preferred_username", "max")], "test")),
            repo,
            new UseCasePublicationSignal(),
            Substitute.For<ILogger<UpdateUseCaseEndpoint>>());
        repo.UpdateUseCaseAsync(Arg.Any<UseCase>()).Returns(call => call.Arg<UseCase>());
        var before = DateTimeOffset.UtcNow;

        await endpoint.HandleAsync(new UpdateUseCaseRequest { Id = Guid.NewGuid().ToString(), Name = "Renamed" }, TestContext.Current.CancellationToken);

        endpoint.HttpContext.Response.StatusCode.ShouldBe(200);
        await repo.Received(1).UpdateUseCaseAsync(Arg.Is<UseCase>(u =>
            u.Description == string.Empty && u.UpdatedBy == "max" && u.UpdatedAt >= before && u.CreatedAt == null));
    }

    [Fact]
    public async Task When_RequestMissingName_Then_ReturnsValidationErrors()
    {
        var req = new UpdateUseCaseRequest { Id = "id123", Name = " ", Description = "d" };

        await ep.HandleAsync(req, TestContext.Current.CancellationToken);

        ep.ValidationFailed.ShouldBeTrue();
        ep.ValidationFailures.ShouldContain(f => f.PropertyName == nameof(UpdateUseCaseRequest.Name));
        await repo.DidNotReceive().UpdateUseCaseAsync(Arg.Any<UseCase>());
    }

    [Fact]
    public async Task When_EntityMissing_Then_NotFound()
    {
        repo.UpdateUseCaseAsync(Arg.Any<UseCase>()).Returns<Task<UseCase>>(_ => throw new OperationCanceledException());
        var req = new UpdateUseCaseRequest { Id = Guid.NewGuid().ToString(), Name = "n", Description = "d" };

        await ep.HandleAsync(req, TestContext.Current.CancellationToken);

        ep.HttpContext.Response.StatusCode.ShouldBe(404);
    }

    [Fact]
    public async Task When_IdIsNoGuid_Then_NotFound()
    {
        var req = new UpdateUseCaseRequest { Id = "missing", Name = "n", Description = "d" };

        await ep.HandleAsync(req, TestContext.Current.CancellationToken);

        ep.HttpContext.Response.StatusCode.ShouldBe(404);
        await repo.DidNotReceive().UpdateUseCaseAsync(Arg.Any<UseCase>());
    }

    [Fact]
    public async Task When_RepositoryThrows_Then_Throws()
    {
        repo.UpdateUseCaseAsync(Arg.Any<UseCase>()).Returns<Task<UseCase>>(_ => throw new Exception("err"));
        var req = new UpdateUseCaseRequest { Id = Guid.NewGuid().ToString(), Name = "n", Description = "d" };

        Func<Task> act = () => ep.HandleAsync(req, TestContext.Current.CancellationToken);
        await Should.ThrowAsync<Exception>(act);
    }
}
