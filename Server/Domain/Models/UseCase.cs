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

[Table("usecase")]
public class UseCase
{
    /// <summary>
    /// Primary identifier for the use-case; also its id on the use case topic.
    /// </summary>
    [Column("id")]
    public Guid Id { get; set; }
    /// <summary>
    /// The name of the use-case.
    /// </summary>
    [Required]
    [MaxLength(150)]
    [Column("name")]
    public string Name { get; set; }
    /// <summary>
    /// The description of the use-case; empty when it has none.
    /// </summary>
    [Required]
    [MaxLength(500)]
    [Column("description")]
    public string Description { get; set; }

    /// <summary>
    /// When the use-case was created; null for one created before this was recorded.
    /// </summary>
    [Column("created_at")]
    public DateTimeOffset? CreatedAt { get; set; }

    /// <summary>
    /// The name of whoever created the use-case, from their token.
    /// </summary>
    [MaxLength(200)]
    [Column("created_by")]
    public string? CreatedBy { get; set; }

    /// <summary>
    /// When the use-case was last changed; null for one not changed since this was recorded.
    /// </summary>
    [Column("updated_at")]
    public DateTimeOffset? UpdatedAt { get; set; }

    /// <summary>
    /// The name of whoever changed the use-case last, from their token.
    /// </summary>
    [MaxLength(200)]
    [Column("updated_by")]
    public string? UpdatedBy { get; set; }

    /// <summary>
    /// The constructor for the use-case.
    /// </summary>
    /// <param name="id"></param>
    /// <param name="name"></param>
    /// <param name="description"></param>
    /// <exception cref="ArgumentNullException"></exception>
    public UseCase(Guid id, string name, string description)
    {
        Id = id;
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Description = description ?? throw new ArgumentNullException(nameof(description));
    }
}
