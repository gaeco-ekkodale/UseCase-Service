// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

namespace Gaeco.UseCase.Api.DTOs;

// Inside the namespace: otherwise the namespace Gaeco.UseCase hides the type UseCase.
using Gaeco.UseCase.Domain.Models;

/// <summary>
/// Represents a Data Transfer Object (DTO) for a use case.
/// </summary>
public class UseCaseDto
{
    /// <summary>
    /// Gets or sets the unique identifier for the use case.
    /// </summary>
    public required string Id { get; set; }

    /// <summary>
    /// Gets or sets the name of the use case.
    /// </summary>
    public required string Name { get; set; }

    /// <summary>
    /// Gets or sets the description of the use case; empty when it has none.
    /// </summary>
    public required string Description { get; set; }

    /// <summary>
    /// When the use case was created; null for one created before this was recorded.
    /// </summary>
    public DateTimeOffset? CreatedAt { get; set; }

    /// <summary>
    /// The name of whoever created the use case.
    /// </summary>
    public string? CreatedBy { get; set; }

    /// <summary>
    /// When the use case was last changed; null if it was not changed since this was recorded.
    /// </summary>
    public DateTimeOffset? UpdatedAt { get; set; }

    /// <summary>
    /// The name of whoever changed the use case last.
    /// </summary>
    public string? UpdatedBy { get; set; }

    /// <summary>
    /// Creates a <see cref="UseCaseDto"/> from a <see cref="UseCase"/> domain model.
    /// </summary>
    /// <param name="useCase">The use case domain model.</param>
    /// <returns>A new <see cref="UseCaseDto"/> instance populated with data from the domain model.</returns>
    public static UseCaseDto FromDomain(UseCase useCase)
    {
        return new UseCaseDto
        {
            Id = useCase.Id.ToString("D"),
            Name = useCase.Name,
            Description = useCase.Description,
            CreatedAt = useCase.CreatedAt,
            CreatedBy = useCase.CreatedBy,
            UpdatedAt = useCase.UpdatedAt,
            UpdatedBy = useCase.UpdatedBy,
        };
    }
}
