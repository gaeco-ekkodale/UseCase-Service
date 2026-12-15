// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.Net;
using Shouldly;

namespace Gaeco.UseCase.Api.Tests.Endpoints;

/// <summary>
/// The Swagger UI and the OpenAPI document are public, the endpoints need a token: the same in every environment.
/// </summary>
/// <remarks>
/// Runs after the parallel tests: a started app becomes the static service resolver of FastEndpoints and stays it
/// once disposed, so a later <c>Factory.Create</c> in a unit test would fail.
/// </remarks>
[Collection(nameof(AnonymousAccessTests))]
public class AnonymousAccessTests
{
    public static TheoryData<string> Environments => [Microsoft.Extensions.Hosting.Environments.Development, Microsoft.Extensions.Hosting.Environments.Production];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(Environments))]
    public async Task TheSwaggerUiAndDocument_AreServedWithoutToken(string environment)
    {
        await using var app = new UseCaseServiceApp(environment, "anonymous-access");
        using var client = app.CreateClient();

        (await client.GetAsync("/swagger/index.html", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var document = await client.GetAsync("/swagger/v1/swagger.json", Ct);
        document.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await document.Content.ReadAsStringAsync(Ct)).ShouldContain("/api/usecases");
    }

    [Theory]
    [MemberData(nameof(Environments))]
    public async Task AnEndpoint_WithoutToken_Answers401(string environment)
    {
        await using var app = new UseCaseServiceApp(environment, "anonymous-access");
        using var client = app.CreateClient();

        (await client.GetAsync("/api/usecases", Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}

[CollectionDefinition(nameof(AnonymousAccessTests), DisableParallelization = true)]
public sealed class AnonymousAccessCollection;
