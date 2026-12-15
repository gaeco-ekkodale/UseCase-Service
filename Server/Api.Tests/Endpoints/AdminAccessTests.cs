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
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Shouldly;

namespace Gaeco.UseCase.Api.Tests.Endpoints;

/// <summary>
/// Everyone with a token for the service reads the use cases; only the admin role of the PlatformConfig client
/// creates, changes and deletes them.
/// </summary>
[Collection(nameof(AnonymousAccessTests))]
public class AdminAccessTests
{
    private static readonly SymmetricSecurityKey Key = new(new byte[32]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A plugin token for the service, with the given client roles in <c>resource_access</c>.</summary>
    private static string Token(params (string Client, string Role)[] roles) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = UseCaseServiceApp.Issuer,
            Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = new Dictionary<string, object>
            {
                ["aud"] = new[] { "core-platform-config", "core-use-case" },
                ["azp"] = "core-plugin-host-server",
                ["name"] = "Test User",
                ["resource_access"] = roles
                    .GroupBy(r => r.Client)
                    .ToDictionary(g => g.Key, g => (object)new Dictionary<string, object> { ["roles"] = g.Select(r => r.Role).ToArray() }),
            },
            SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.HmacSha256),
        });

    private static HttpClient Client(UseCaseServiceApp app, string token)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<List<HttpStatusCode>> WriteAsync(HttpClient client)
    {
        var id = Guid.NewGuid();
        return
        [
            (await client.PostAsJsonAsync("/api/usecases", new { name = "Energy monitoring" }, Ct)).StatusCode,
            (await client.PutAsJsonAsync($"/api/usecases/{id}", new { name = "Maintenance planning" }, Ct)).StatusCode,
            (await client.DeleteAsync($"/api/usecases/{id}", Ct)).StatusCode,
        ];
    }

    [Fact]
    public async Task WithoutTheAdminRole_ReadingWorks_AndEveryChangeAnswers403()
    {
        await using var app = new UseCaseServiceApp("Production", "admin-access-user", Key);
        // The admin role of another client does not count.
        using var client = Client(app, Token(("core-use-case", "admin"), ("core-platform-config", "user")));

        (await client.GetAsync("/api/usecases", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await WriteAsync(client)).ShouldAllBe(status => status == HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task WithTheAdminRoleOfThePlatformConfigClient_ChangesArePassedToTheEndpoints()
    {
        await using var app = new UseCaseServiceApp("Production", "admin-access-admin", Key);
        using var client = Client(app, Token(("core-platform-config", "admin")));

        var created = await client.PostAsJsonAsync("/api/usecases", new { name = "Energy monitoring" }, Ct);

        created.StatusCode.ShouldBe(HttpStatusCode.OK);
        // Unknown ids: the endpoints answer, not the authorization.
        (await WriteAsync(client)).Skip(1).ShouldAllBe(status => status == HttpStatusCode.NotFound);
    }
}
