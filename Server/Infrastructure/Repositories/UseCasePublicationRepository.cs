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
using Gaeco.UseCase.Domain.Repositories;

namespace Gaeco.UseCase.Infrastructure.Repositories;

// Inside the namespace: otherwise the namespace Gaeco.UseCase hides the type UseCase.
using Gaeco.UseCase.Domain.Models;

/// <inheritdoc />
public class UseCasePublicationRepository : IUseCasePublicationRepository
{
    /// <summary>The key of the PostgreSQL advisory lock of the publication ("UCPUBLSH").</summary>
    internal const long PublishingLockKey = 0x5543_5055_424C_5348;

    private readonly UseCaseDbContext _context;

    /// <summary>Initializes a new instance of the <see cref="UseCasePublicationRepository"/> class.</summary>
    /// <param name="context">The database context.</param>
    public UseCasePublicationRepository(UseCaseDbContext context)
    {
        _context = context;
    }

    /// <inheritdoc />
    /// <remarks>
    /// A session-level PostgreSQL advisory lock on a connection kept open until the result is disposed.
    /// The lock is held across several transactions; if the connection breaks, PostgreSQL releases it,
    /// and the next command of the holder fails.
    /// </remarks>
    public async Task<IAsyncDisposable?> TryLockPublishingAsync(CancellationToken ct = default)
    {
        await _context.Database.OpenConnectionAsync(ct);
        try
        {
            if (await _context.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock({PublishingLockKey}) AS \"Value\"").SingleAsync(ct))
                return new PublishingLock(_context);
        }
        catch
        {
            await _context.Database.CloseConnectionAsync();
            throw;
        }
        await _context.Database.CloseConnectionAsync();
        return null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<UseCase>> GetUseCasesAsync(CancellationToken ct = default) =>
        await _context.UseCases.AsNoTracking().ToListAsync(ct);

    /// <inheritdoc />
    public Task<Dictionary<Guid, UseCasePublication>> GetPublicationsAsync(CancellationToken ct = default) =>
        _context.UseCasePublications.ToDictionaryAsync(p => p.UseCaseId, ct);

    /// <inheritdoc />
    public Task<TopicPosition?> GetPositionAsync(string topic, CancellationToken ct = default) =>
        _context.TopicPositions.SingleOrDefaultAsync(p => p.Topic == topic, ct);

    /// <inheritdoc />
    public void Add(UseCasePublication publication) => _context.UseCasePublications.Add(publication);

    /// <inheritdoc />
    public void Add(TopicPosition position) => _context.TopicPositions.Add(position);

    /// <inheritdoc />
    public void Remove(UseCasePublication publication) => _context.UseCasePublications.Remove(publication);

    /// <inheritdoc />
    public Task SaveChangesAsync(CancellationToken ct = default) => _context.SaveChangesAsync(ct);

    /// <summary>Releases the advisory lock and closes the connection that holds it.</summary>
    private sealed class PublishingLock(UseCaseDbContext context) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await context.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({PublishingLockKey})");
            }
            finally
            {
                // If the unlock failed, a broken connection has lost the lock already; a pooled one loses it
                // with Npgsql's reset (DISCARD ALL) when it is used next.
                await context.Database.CloseConnectionAsync();
            }
        }
    }
}
