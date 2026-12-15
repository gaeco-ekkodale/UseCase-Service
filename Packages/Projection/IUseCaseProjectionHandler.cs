// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

namespace Gaeco.UseCase.Projection;

/// <summary>
/// A service-specific reaction to projection changes, e.g. cleaning up the service's own data of a
/// deleted use case. Register implementations with
/// <see cref="UseCaseProjectionServiceCollectionExtensions.AddUseCaseProjectionHandler{THandler}"/>.
/// </summary>
/// <remarks>
/// <para>
/// Called once per topic and applied batch with what it changed: of each use case only the last
/// message of the batch counts, compared with what was stored before it, so an unchanged upsert or a
/// tombstone of a use case not stored raises nothing, and a batch without changes raises no call.
/// </para>
/// <para>
/// A rebuild raises no call while it reads. At its end it reports, per use case, the net change against
/// the state before the rebuild, up to 1000 use cases per call, in id order.
/// </para>
/// <para>
/// Handlers are scoped and run after the batch is saved, in its scope and transaction: queries through
/// the injected DbContext see the projection as the batch leaves it, and what a handler changes
/// through it is saved after the last handler and commits with the batch and its read position, or
/// not at all. A handler that throws rolls the batch back; the reader restarts and applies it again.
/// Side effects outside the database can therefore happen again and have to be idempotent.
/// </para>
/// </remarks>
public interface IUseCaseProjectionHandler
{
    /// <summary>A batch changed the projection.</summary>
    /// <param name="changes">What changed, each list in message order; the order between the lists is not kept.</param>
    /// <param name="cancellationToken">Cancelled on shutdown.</param>
    Task OnBatchAppliedAsync(UseCaseChanges changes, CancellationToken cancellationToken);

    /// <summary>
    /// The reader is at the end of the topic: the projection holds every publication the topic shows
    /// a reader, none of them in part.
    /// </summary>
    /// <remarks>
    /// Called each time the reader reaches the end, also after a start and at the end of a rebuild, so
    /// more than once for the same state. Runs after the last batch is saved, in a scope and
    /// transaction of its own; what a handler changes through the DbContext is saved after the last
    /// handler. A handler that throws restarts the reader, which calls again.
    /// </remarks>
    /// <param name="topic">The topic the reader is at the end of.</param>
    /// <param name="cancellationToken">Cancelled on shutdown.</param>
    Task OnCaughtUpAsync(string topic, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>What one batch changed. Passed to <see cref="IUseCaseProjectionHandler.OnBatchAppliedAsync"/>.</summary>
public sealed record UseCaseChanges
{
    /// <summary>The use cases created or changed.</summary>
    public IReadOnlyList<UseCaseUpsertedChange> UpsertedUseCases { get; init; } = [];

    /// <summary>The use cases deleted: by a tombstone, or because a rebuild did not find them on the topic.</summary>
    public IReadOnlyList<UseCaseDeletedChange> DeletedUseCases { get; init; } = [];

    internal bool IsEmpty => UpsertedUseCases.Count == 0 && DeletedUseCases.Count == 0;
}

/// <summary>A use case was created or changed.</summary>
public sealed record UseCaseUpsertedChange
{
    /// <summary>The UseCaseService id of the use case.</summary>
    public required Guid UseCaseId { get; init; }

    /// <summary>The name of the use case.</summary>
    public required string Name { get; init; }

    /// <summary>The description of the use case, or null if it has none.</summary>
    public string? Description { get; init; }

    /// <summary>True when the projection did not hold the use case.</summary>
    public bool IsNew { get; init; }
}

/// <summary>A use case was deleted.</summary>
public sealed record UseCaseDeletedChange
{
    /// <summary>The UseCaseService id of the use case.</summary>
    public required Guid UseCaseId { get; init; }
}
