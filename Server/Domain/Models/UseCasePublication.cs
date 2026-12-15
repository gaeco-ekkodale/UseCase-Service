// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Gaeco.UseCase.Domain.Models;

/// <summary>
/// A use case as the Gaeco.UseCase.Contracts topic has it, reduced to the hash of its last
/// <c>UseCaseUpserted</c> event body. The same hash means unchanged; a use case no longer stored is
/// sent as deleted and its row removed, so the table holds one row per use case alive on the topic.
/// </summary>
[Table("use_case_publication")]
public class UseCasePublication
{
    /// <summary>Gets the id of the use case.</summary>
    [Key]
    [Column("use_case_id")]
    public Guid UseCaseId { get; private set; }

    /// <summary>Gets the SHA-256 of the published event body, as lower-case hex.</summary>
    [Required]
    [MaxLength(64)]
    [Column("hash")]
    public string Hash { get; private set; } = string.Empty;

    /// <summary>Initializes a new instance of the <see cref="UseCasePublication"/> class.</summary>
    /// <param name="useCaseId">The id of the use case.</param>
    public UseCasePublication(Guid useCaseId)
    {
        UseCaseId = useCaseId;
    }

    /// <summary>Records an event the broker acknowledged, or read back from the topic.</summary>
    /// <param name="hash">The hash of the event body.</param>
    public void Published(string hash)
    {
        Hash = hash;
    }

    /// <remarks>Required by Entity Framework Core for materialization.</remarks>
    private UseCasePublication()
    {
    }
}
