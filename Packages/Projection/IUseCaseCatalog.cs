// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.UseCase.Projection.Entities;

namespace Gaeco.UseCase.Projection;

/// <summary>Reads the use case projection. Scoped. Lists are ordered by name (ordinal), then by id.</summary>
public interface IUseCaseCatalog
{
    /// <summary>All use cases.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    Task<IReadOnlyList<UseCaseInfo>> GetUseCasesAsync(CancellationToken cancellationToken = default);

    /// <summary>The use cases with the given ids; unknown ids are left out.</summary>
    /// <param name="useCaseIds">The UseCaseService ids of the use cases.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    Task<IReadOnlyList<UseCaseInfo>> GetUseCasesAsync(IEnumerable<Guid> useCaseIds, CancellationToken cancellationToken = default);

    /// <summary>One use case, or null if the projection does not hold it.</summary>
    /// <param name="useCaseId">The UseCaseService id of the use case.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    Task<UseCaseInfo?> FindUseCaseAsync(Guid useCaseId, CancellationToken cancellationToken = default);
}

/// <summary>A use case, as <see cref="IUseCaseCatalog"/> returns it.</summary>
/// <param name="UseCaseId">The UseCaseService id of the use case.</param>
/// <param name="Name">The name of the use case.</param>
/// <param name="Description">The description of the use case, or null if it has none.</param>
public sealed record UseCaseInfo(Guid UseCaseId, string Name, string? Description);

/// <summary>
/// Untracked queries over the projection table, e.g. to join it with the service's own data in SQL.
/// Scoped. Only the package writes the table.
/// </summary>
public interface IUseCaseQueries
{
    /// <summary>One row per use case.</summary>
    IQueryable<ProjectedUseCase> UseCases { get; }
}
