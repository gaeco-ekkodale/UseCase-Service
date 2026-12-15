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
using Microsoft.Extensions.Logging;
using NSubstitute;
using Gaeco.UseCase.Api.DTOs;
using Gaeco.UseCase.Api.Endpoints.UseCases;
using Gaeco.UseCase.Domain.Repositories;

namespace Gaeco.UseCase.Api.Tests.Endpoints.UseCases;

// Inside the namespace: otherwise the namespace Gaeco.UseCase hides the type UseCase.
using Gaeco.UseCase.Domain.Models;

public class GetUseCaseByIdEndpointTests
{
    private readonly Faker _faker = new();
    private readonly IUseCasesRepository repo;
    private readonly GetUseCaseByIdEndpoint ep;

    public GetUseCaseByIdEndpointTests()
    {
        repo = Substitute.For<IUseCasesRepository>();

        var logger = Substitute.For<ILogger<GetUseCaseByIdEndpoint>>();

        ep = Factory.Create<GetUseCaseByIdEndpoint>(
            repo,
            logger);
    }

    [Fact]
    public async Task When_IdExists_Then_ReturnsEntity()
    {
        var entity = new UseCase(Guid.NewGuid(), _faker.Commerce.ProductName(), _faker.Lorem.Sentence());
        repo.GetUseCaseAsync(entity.Id).Returns(entity);
        var req = new GetUseCaseByIdRequest { Id = entity.Id.ToString() };

        await ep.HandleAsync(req, TestContext.Current.CancellationToken);

        var expectedDto = UseCaseDto.FromDomain(entity);
        ep.Response.ShouldBeEquivalentTo(expectedDto);
        ep.Response.Id.ShouldBe(entity.Id.ToString("D"));
    }

    [Fact]
    public async Task When_IdNotFound_Then_NotFound()
    {
        repo.GetUseCaseAsync(Arg.Any<Guid>()).Returns<Task<UseCase>>(_ => throw new OperationCanceledException());

        await ep.HandleAsync(new GetUseCaseByIdRequest { Id = Guid.NewGuid().ToString() }, TestContext.Current.CancellationToken);

        ep.HttpContext.Response.StatusCode.ShouldBe(404);
    }

    [Fact]
    public async Task When_IdIsNoGuid_Then_NotFound()
    {
        await ep.HandleAsync(new GetUseCaseByIdRequest { Id = "missing" }, TestContext.Current.CancellationToken);

        ep.HttpContext.Response.StatusCode.ShouldBe(404);
        await repo.DidNotReceive().GetUseCaseAsync(Arg.Any<Guid>());
    }

    [Fact]
    public async Task When_RepositoryThrows_Then_Throws()
    {
        repo.GetUseCaseAsync(Arg.Any<Guid>()).Returns<Task<UseCase>>(_ => throw new Exception("boom"));

        Func<Task> act = () => ep.HandleAsync(new GetUseCaseByIdRequest { Id = Guid.NewGuid().ToString() }, TestContext.Current.CancellationToken);
        await Should.ThrowAsync<Exception>(act);
    }
}
