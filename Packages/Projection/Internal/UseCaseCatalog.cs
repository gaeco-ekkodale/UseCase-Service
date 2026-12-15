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
using Microsoft.EntityFrameworkCore;

namespace Gaeco.UseCase.Projection.Internal;

internal sealed class UseCaseQueries<TDbContext>(TDbContext db) : IUseCaseQueries where TDbContext : DbContext
{
    public IQueryable<ProjectedUseCase> UseCases => db.Set<ProjectedUseCase>().AsNoTracking();
}

internal sealed class UseCaseCatalog<TDbContext>(TDbContext db) : IUseCaseCatalog where TDbContext : DbContext
{
    public async Task<IReadOnlyList<UseCaseInfo>> GetUseCasesAsync(CancellationToken cancellationToken = default) =>
        await Info(db.Set<ProjectedUseCase>()).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<UseCaseInfo>> GetUseCasesAsync(IEnumerable<Guid> useCaseIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(useCaseIds);
        var ids = useCaseIds.Distinct().ToArray();
        if (ids.Length == 0)
            return [];
        return await Info(db.Set<ProjectedUseCase>().Where(u => ids.Contains(u.UseCaseId))).ToListAsync(cancellationToken);
    }

    public Task<UseCaseInfo?> FindUseCaseAsync(Guid useCaseId, CancellationToken cancellationToken = default) =>
        Info(db.Set<ProjectedUseCase>().Where(u => u.UseCaseId == useCaseId)).SingleOrDefaultAsync(cancellationToken);

    /// <summary>Ordered in SQL: the name ordinally (collation "C"), then the id.</summary>
    private static IQueryable<UseCaseInfo> Info(IQueryable<ProjectedUseCase> useCases) =>
        useCases.AsNoTracking()
            .OrderBy(u => EF.Functions.Collate(u.Name, "C"))
            .ThenBy(u => u.UseCaseId)
            .Select(u => new UseCaseInfo(u.UseCaseId, u.Name, u.Description));
}
