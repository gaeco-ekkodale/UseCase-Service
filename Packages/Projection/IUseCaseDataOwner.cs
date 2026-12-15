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
/// The data a service holds per use case; deleted once the use case no longer exists. Scoped.
/// Registered with <see cref="UseCaseProjectionServiceCollectionExtensions.AddUseCaseDataOwner{TOwner}"/>.
/// </summary>
public interface IUseCaseDataOwner
{
    /// <summary>The use cases the service holds data of (that it may delete).</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    Task<IReadOnlyCollection<Guid>> HeldUseCasesAsync(CancellationToken cancellationToken);

    /// <summary>Deletes the data of a use case that no longer exists; idempotent.</summary>
    /// <param name="useCaseId">The UseCaseService id of the use case.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    Task ForgetAsync(Guid useCaseId, CancellationToken cancellationToken);
}

/// <summary>
/// Wakes the cleanup at once, e.g. when an owner starts holding a use case it did not hold before. Singleton.
/// </summary>
public interface IUseCaseCleanupSignal
{
    /// <summary>Requests a cleanup round; returns at once.</summary>
    void Wake();
}
