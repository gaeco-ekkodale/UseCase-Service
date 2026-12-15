// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

namespace Gaeco.UseCase.Domain.Repositories;

// Inside the namespace: otherwise the namespace Gaeco.UseCase hides the type UseCase.
using Gaeco.UseCase.Domain.Models;

/// <summary>The publication state of the use cases on the Gaeco.UseCase.Contracts topic.</summary>
public interface IUseCasePublicationRepository
{
    /// <summary>
    /// Takes the publishing lock, which only one publication at a time, of any instance of the
    /// service, can hold; null if another one holds it. Disposing the result releases it.
    /// </summary>
    /// <param name="ct">A cancellation token.</param>
    Task<IAsyncDisposable?> TryLockPublishingAsync(CancellationToken ct = default);

    /// <summary>The stored use cases, untracked.</summary>
    /// <param name="ct">A cancellation token.</param>
    Task<IReadOnlyList<UseCase>> GetUseCasesAsync(CancellationToken ct = default);

    /// <summary>What was published, tracked, by use case id.</summary>
    /// <param name="ct">A cancellation token.</param>
    Task<Dictionary<Guid, UseCasePublication>> GetPublicationsAsync(CancellationToken ct = default);

    /// <summary>The record of <paramref name="topic"/>, tracked, or null if nothing was published to it.</summary>
    /// <param name="topic">The name of the topic.</param>
    /// <param name="ct">A cancellation token.</param>
    Task<TopicPosition?> GetPositionAsync(string topic, CancellationToken ct = default);

    /// <summary>Adds a publication record, saved with <see cref="SaveChangesAsync"/>.</summary>
    /// <param name="publication">The record.</param>
    void Add(UseCasePublication publication);

    /// <summary>Adds the record of a topic, saved with <see cref="SaveChangesAsync"/>.</summary>
    /// <param name="position">The record.</param>
    void Add(TopicPosition position);

    /// <summary>Removes a publication record, saved with <see cref="SaveChangesAsync"/>.</summary>
    /// <param name="publication">The record.</param>
    void Remove(UseCasePublication publication);

    /// <summary>Saves the tracked changes in one transaction.</summary>
    /// <param name="ct">A cancellation token.</param>
    Task SaveChangesAsync(CancellationToken ct = default);
}
