// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.UseCase.Domain.Repositories;

namespace Gaeco.UseCase.Api.Endpoints.UseCases;

/// <summary>
/// Use case names are unique, compared trimmed and without case.
/// </summary>
public static class UseCaseNames
{
    /// <summary>
    /// Whether a use case other than <paramref name="except"/> has the name already.
    /// </summary>
    /// <param name="repo">The use case repository.</param>
    /// <param name="name">The trimmed name.</param>
    /// <param name="except">The use case that is renamed; null for a new one.</param>
    public static async Task<bool> IsTakenAsync(IUseCasesRepository repo, string name, Guid? except = null) =>
        (await repo.GetAllUseCasesAsync()).Any(useCase =>
            useCase.Id != except && string.Equals(useCase.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase));
}
