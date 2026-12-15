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

namespace Gaeco.UseCase.Api.Endpoints.UseCases;

/// <summary>
/// Who created or changed a use case, as recorded with it.
/// </summary>
public static class UseCaseAuthor
{
    /// <summary>The longest name recorded; longer ones are cut.</summary>
    public const int MaxLength = 200;

    /// <summary>
    /// The display name of the caller: the <c>name</c> claim of Keycloak, else the user name.
    /// Null when the caller carries none of these claims.
    /// </summary>
    /// <param name="user">The caller.</param>
    public static string? Of(ClaimsPrincipal user)
    {
        var name = new[] { "name", ClaimTypes.Name, "preferred_username" }
            .Select(type => user.FindFirst(type)?.Value)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))
            ?.Trim();
        return name is { Length: > MaxLength } ? name[..MaxLength] : name;
    }
}
