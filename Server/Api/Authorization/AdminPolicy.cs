// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Gaeco.UseCase.Api.Options;

namespace Gaeco.UseCase.Api.Authorization;

/// <summary>
/// Admins only: the access token carries <see cref="KeycloakOptions.AdminRole"/> as a client role of
/// <see cref="KeycloakOptions.AdminClientId"/>, as the Guideline and Ontology Services and the PlatformConfig client
/// decide it.
/// </summary>
public static class AdminPolicy
{
    /// <summary>The name of the policy.</summary>
    public const string Name = "Admin";

    /// <summary>The claim carrying the client roles of the access token, a JSON object.</summary>
    public const string ResourceAccessClaim = "resource_access";

    /// <summary>
    /// Whether <c>resource_access.&lt;clientId&gt;.roles</c> of the access token contains <paramref name="role"/>.
    /// </summary>
    public static bool IsAdmin(ClaimsPrincipal user, string clientId, string role) =>
        user.FindAll(ResourceAccessClaim).Any(claim => HasClientRole(claim.Value, clientId, role));

    private static bool HasClientRole(string resourceAccess, string clientId, string role)
    {
        try
        {
            using var json = JsonDocument.Parse(resourceAccess);
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty(clientId, out var client)
                && client.ValueKind == JsonValueKind.Object
                && client.TryGetProperty("roles", out var roles)
                && roles.ValueKind == JsonValueKind.Array
                && roles.EnumerateArray().Any(entry => entry.ValueKind == JsonValueKind.String && entry.GetString() == role);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

public sealed class AdminRequirement : IAuthorizationRequirement;

/// <summary>Decides <see cref="AdminRequirement"/> on the client and the role in <see cref="KeycloakOptions"/>.</summary>
public sealed class AdminAuthorizationHandler(IOptions<KeycloakOptions> options) : AuthorizationHandler<AdminRequirement>
{
    /// <inheritdoc/>
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminRequirement requirement)
    {
        var keycloak = options.Value;
        if (AdminPolicy.IsAdmin(context.User, keycloak.AdminClientId, keycloak.AdminRole))
            context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
