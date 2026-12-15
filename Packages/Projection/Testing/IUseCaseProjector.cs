// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.UseCase.Contracts;

namespace Gaeco.UseCase.Projection.Testing;

/// <summary>
/// Applies use case events without Kafka, to seed the projection in a service's own tests. For tests
/// only; not while the reader runs. Scoped.
/// </summary>
public interface IUseCaseProjector
{
    /// <summary>
    /// Applies one event as the reader would apply a message, handlers included, in one transaction
    /// (the DbContext's current one, if it has one). The read position stays as it is.
    /// </summary>
    /// <param name="useCaseEvent">A <see cref="UseCaseUpserted"/>, or a <see cref="UseCaseDeleted"/> for a tombstone.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <exception cref="FormatException">The reader would skip the event, e.g. one without a UseCaseId (<see cref="Guid.Empty"/>) or a name.</exception>
    Task ApplyAsync(UseCaseEvent useCaseEvent, CancellationToken cancellationToken = default);
}
