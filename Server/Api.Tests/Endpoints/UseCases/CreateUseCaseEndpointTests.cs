// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Bogus;
using FastEndpoints;
using Shouldly;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NSubstitute;
using System.Security.Claims;
using Gaeco.UseCase.Api.DTOs;
using Gaeco.UseCase.Api.Endpoints.UseCases;
using Gaeco.UseCase.Api.Services.Publishing;
using Gaeco.UseCase.Domain.Repositories;

namespace Gaeco.UseCase.Api.Tests.Endpoints.UseCases;

// Inside the namespace: otherwise the namespace Gaeco.UseCase hides the type UseCase.
using Gaeco.UseCase.Domain.Models;

public class CreateUseCaseEndpointTests
{
    private readonly Faker _faker = new();

    private readonly IUseCasesRepository repo;

    private readonly CreateUseCaseEndpoint ep;

    public CreateUseCaseEndpointTests()
    {
        repo = Substitute.For<IUseCasesRepository>();

        var logger = Substitute.For<ILogger<CreateUseCaseEndpoint>>();

        ep = Factory.Create<CreateUseCaseEndpoint>(
            repo,
            new UseCasePublicationSignal(),
            logger);
    }

    [Fact]
    public async Task When_RequestIsValid_Then_ReturnsCreatedEntity()
    {
        // Arrange
        var req = new CreateUseCaseRequest
        {
            Name = _faker.Commerce.ProductName(),
            Description = _faker.Lorem.Sentence()
        };
        var created = new UseCase(Guid.NewGuid(), req.Name, req.Description);
        repo.CreateUseCaseAsync(Arg.Any<UseCase>()).Returns(created);

        // Act
        await ep.HandleAsync(req, TestContext.Current.CancellationToken);
        var rsp = ep.Response;

        // Assert
        rsp.ShouldNotBeNull();
        rsp!.Id.ShouldBe(created.Id.ToString("D"));
        rsp.Name.ShouldBe(req.Name);
        rsp.Description.ShouldBe(req.Description);
        await repo.Received(1).CreateUseCaseAsync(Arg.Any<UseCase>());
    }

    [Fact]
    public async Task When_RequestMissingName_Then_ReturnsValidationErrors()
    {
        var req = new CreateUseCaseRequest { Name = "", Description = "desc" };

        await ep.HandleAsync(req, TestContext.Current.CancellationToken);

        ep.ValidationFailed.ShouldBeTrue();
        ep.ValidationFailures.ShouldContain(f => f.PropertyName == nameof(CreateUseCaseRequest.Name));
        await repo.DidNotReceive().CreateUseCaseAsync(Arg.Any<UseCase>());
    }

    [Fact]
    public async Task When_RequestHasNoDescription_Then_TheUseCaseIsCreatedWithAnEmptyOne()
    {
        var req = new CreateUseCaseRequest { Name = "Energy monitoring", Description = null };
        repo.CreateUseCaseAsync(Arg.Any<UseCase>()).Returns(call => call.Arg<UseCase>());

        await ep.HandleAsync(req, TestContext.Current.CancellationToken);

        ep.ValidationFailed.ShouldBeFalse();
        ep.Response.Description.ShouldBe(string.Empty);
        await repo.Received(1).CreateUseCaseAsync(Arg.Is<UseCase>(u => u.Description == string.Empty));
    }

    [Fact]
    public async Task When_NameHasSurroundingSpaces_Then_TheyAreTrimmed()
    {
        repo.CreateUseCaseAsync(Arg.Any<UseCase>()).Returns(call => call.Arg<UseCase>());

        await ep.HandleAsync(new CreateUseCaseRequest { Name = "  Energy monitoring " }, TestContext.Current.CancellationToken);

        ep.Response.Name.ShouldBe("Energy monitoring");
    }

    [Fact]
    public async Task When_NameIsTakenInAnotherCase_Then_Returns409()
    {
        repo.GetAllUseCasesAsync().Returns([new UseCase(Guid.NewGuid(), "Energy Monitoring", "")]);

        await ep.HandleAsync(new CreateUseCaseRequest { Name = " energy monitoring" }, TestContext.Current.CancellationToken);

        ep.HttpContext.Response.StatusCode.ShouldBe(409);
        await repo.DidNotReceive().CreateUseCaseAsync(Arg.Any<UseCase>());
    }

    [Fact]
    public async Task When_Created_Then_WhenAndByWhomAreRecorded()
    {
        var endpoint = Factory.Create<CreateUseCaseEndpoint>(
            context => context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("name", "Eva Example")], "test")),
            repo,
            new UseCasePublicationSignal(),
            Substitute.For<ILogger<CreateUseCaseEndpoint>>());
        repo.CreateUseCaseAsync(Arg.Any<UseCase>()).Returns(call => call.Arg<UseCase>());
        var before = DateTimeOffset.UtcNow;

        await endpoint.HandleAsync(new CreateUseCaseRequest { Name = "Energy monitoring" }, TestContext.Current.CancellationToken);

        var rsp = endpoint.Response;
        rsp.CreatedBy.ShouldBe("Eva Example");
        rsp.UpdatedBy.ShouldBe("Eva Example");
        rsp.CreatedAt.ShouldNotBeNull().ShouldBeGreaterThanOrEqualTo(before);
        rsp.UpdatedAt.ShouldBe(rsp.CreatedAt);
    }

    [Fact]
    public async Task When_RepositoryThrows_Then_ThrowsError()
    {
        repo.CreateUseCaseAsync(Arg.Any<UseCase>()).Returns<Task<UseCase>>(_ => throw new Exception("boom"));
        var req = new CreateUseCaseRequest { Name = _faker.Lorem.Word(), Description = _faker.Lorem.Sentence() };

        Func<Task> act = () => ep.HandleAsync(req, TestContext.Current.CancellationToken);
        await Should.ThrowAsync<Exception>(act);
    }
}
