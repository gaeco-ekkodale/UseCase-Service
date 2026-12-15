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

namespace Gaeco.UseCase.Projection.Entities;

/// <summary>A use case, from its last <see cref="UseCaseUpserted"/>. Table <c>{tablePrefix}use_case</c>.</summary>
public class ProjectedUseCase
{
    /// <summary>The UseCaseService id of the use case; the primary key, <c>uuid</c>.</summary>
    public Guid UseCaseId { get; internal set; }

    /// <summary>The name of the use case.</summary>
    public string Name { get; internal set; } = string.Empty;

    /// <summary>The description of the use case, or null if it has none.</summary>
    public string? Description { get; internal set; }

    /// <summary>When the projection last changed the content of the use case.</summary>
    public DateTimeOffset UpdatedAt { get; internal set; }
}

/// <summary>
/// The read position in one partition, written in the same transaction as the data. Table
/// <c>{tablePrefix}checkpoint</c>, key (<see cref="Topic"/>, <see cref="Partition"/>).
/// </summary>
internal sealed class UseCaseCheckpoint
{
    public string Topic { get; set; } = string.Empty;

    public int Partition { get; set; }

    /// <summary>The offset of the next message to read.</summary>
    public long NextOffset { get; set; }

    /// <summary>The Kafka topic id the offset belongs to, or null for a broker without topic ids.</summary>
    public string? TopicId { get; set; }

    /// <summary>
    /// Written into every row the reader writes. A rebuild takes a higher one; at its end the rows with
    /// a lower one were not on the topic and are deleted.
    /// </summary>
    public long Generation { get; set; }

    /// <summary>True from the start of a rebuild until its end.</summary>
    public bool Rebuilding { get; set; }

    /// <summary>The consumer group of the reader that wrote the checkpoint; information only.</summary>
    public string ConsumerGroup { get; set; } = string.Empty;

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// The state of a use case before the running rebuild first wrote it, so that the rebuild reports only
/// net changes. Table <c>{tablePrefix}use_case_rebuild</c>; empty outside a rebuild.
/// </summary>
internal sealed class UseCaseRebuildEntry
{
    public Guid UseCaseId { get; set; }

    /// <summary>The content hash before the rebuild, or null if the use case did not exist.</summary>
    public string? ContentHash { get; set; }
}
