// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Gaeco.UseCase.Projection.Tests.TestEvents;

namespace Gaeco.UseCase.Projection.Tests;

public sealed class UseCaseCatalogTests(Containers containers) : IAsyncLifetime
{
    private DbProjection _projection = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _projection = await DbProjection.CreateAsync(containers);
        // "facility" sorts after "Fire" ordinally (lower case after upper case); two use cases share a name.
        await _projection.ApplyAsync(Upsert(UseCase3, "facility"), Upsert(UseCase2, "Fire", "second"), Upsert(UseCase1, "Fire", "first"));
    }

    public async ValueTask DisposeAsync()
    {
        if (_projection is not null)
            await _projection.DisposeAsync();
    }

    [Fact]
    public async Task GetUseCasesAsync_OrderedOrdinallyByNameThenId()
    {
        var useCases = await CatalogAsync(c => c.GetUseCasesAsync(Ct));

        Assert.Equal(
            [new UseCaseInfo(UseCase1, "Fire", "first"), new UseCaseInfo(UseCase2, "Fire", "second"), new UseCaseInfo(UseCase3, "facility", null)],
            useCases);
    }

    [Fact]
    public async Task GetUseCasesAsync_Ids_ReturnsTheKnownOnesInTheSameOrder()
    {
        var useCases = await CatalogAsync(c => c.GetUseCasesAsync([UseCase3, UseCase1, UseCase3, Guid.NewGuid()], Ct));

        Assert.Equal([UseCase1, UseCase3], useCases.Select(u => u.UseCaseId));
        Assert.Empty(await CatalogAsync(c => c.GetUseCasesAsync([], Ct)));
    }

    [Fact]
    public async Task FindUseCaseAsync_KnownOrUnknown_ReturnsItOrNull()
    {
        Assert.Equal(new UseCaseInfo(UseCase2, "Fire", "second"), await CatalogAsync(c => c.FindUseCaseAsync(UseCase2, Ct)));
        Assert.Null(await CatalogAsync(c => c.FindUseCaseAsync(Guid.NewGuid(), Ct)));
    }

    [Fact]
    public async Task UseCaseQueries_AreUntracked_AndJoinWithTheServicesOwnTables()
    {
        await using var scope = _projection.Services.CreateAsyncScope();
        var queries = scope.ServiceProvider.GetRequiredService<IUseCaseQueries>();
        var db = scope.ServiceProvider.GetRequiredService<SampleDbContext>();

        var joined = await (
            from handled in db.HandledEvents
            join useCase in queries.UseCases on handled.UseCaseId equals useCase.UseCaseId
            orderby handled.Id
            select useCase.Name).ToListAsync(Ct);

        Assert.Equal(["facility", "Fire", "Fire"], joined);
        _ = await queries.UseCases.ToListAsync(Ct);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    private async Task<T> CatalogAsync<T>(Func<IUseCaseCatalog, Task<T>> query)
    {
        await using var scope = _projection.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<IUseCaseCatalog>());
    }
}
