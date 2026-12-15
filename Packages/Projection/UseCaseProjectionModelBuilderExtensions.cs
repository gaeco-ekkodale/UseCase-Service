// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.UseCase.Projection.Entities;
using Microsoft.EntityFrameworkCore;

namespace Gaeco.UseCase.Projection;

/// <summary>Maps the projection tables into the service's DbContext.</summary>
public static class UseCaseProjectionModelBuilderExtensions
{
    /// <summary>The column of the rebuild generation, a shadow property of the projected rows.</summary>
    internal const string Generation = "Generation";

    /// <summary>The column of the content hash, a shadow property of the projected rows.</summary>
    internal const string ContentHash = "ContentHash";

    /// <summary>
    /// Maps the tables <c>{tablePrefix}use_case</c>, <c>{tablePrefix}use_case_rebuild</c> and
    /// <c>{tablePrefix}checkpoint</c>, e.g. <c>usecase_use_case</c> for <c>"usecase_"</c>. Call it from
    /// <c>OnModelCreating</c>, then add a migration. PostgreSQL only.
    /// </summary>
    /// <param name="modelBuilder">The model builder of the DbContext.</param>
    /// <param name="tablePrefix">Lowercase letters, digits and <c>_</c>, ending with <c>_</c>, e.g. <c>"usecase_"</c>.</param>
    /// <param name="schema">The database schema of the tables, or null for the default schema.</param>
    /// <returns>The model builder, for chaining.</returns>
    /// <exception cref="ArgumentException"><paramref name="tablePrefix"/> is not such a prefix.</exception>
    public static ModelBuilder ApplyUseCaseProjection(this ModelBuilder modelBuilder, string tablePrefix, string? schema = null)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ValidateTablePrefix(tablePrefix);

        modelBuilder.Entity<ProjectedUseCase>(e =>
        {
            e.ToTable(tablePrefix + "use_case", schema);
            e.HasKey(u => u.UseCaseId);
            e.Property(u => u.UseCaseId).HasColumnName("use_case_id");
            e.Property(u => u.Name).HasColumnName("name");
            e.Property(u => u.Description).HasColumnName("description");
            e.Property(u => u.UpdatedAt).HasColumnName("updated_at");
            e.Property<long>(Generation).HasColumnName("generation");
            e.Property<string>(ContentHash).HasColumnName("content_hash").IsRequired();
        });

        modelBuilder.Entity<UseCaseRebuildEntry>(e =>
        {
            e.ToTable(tablePrefix + "use_case_rebuild", schema);
            e.HasKey(r => r.UseCaseId);
            e.Property(r => r.UseCaseId).HasColumnName("use_case_id");
            e.Property(r => r.ContentHash).HasColumnName("content_hash");
        });

        modelBuilder.Entity<UseCaseCheckpoint>(e =>
        {
            e.ToTable(tablePrefix + "checkpoint", schema);
            e.HasKey(c => new { c.Topic, c.Partition });
            e.Property(c => c.Topic).HasColumnName("topic").UseCollation("C");
            e.Property(c => c.Partition).HasColumnName("partition");
            e.Property(c => c.NextOffset).HasColumnName("next_offset");
            e.Property(c => c.TopicId).HasColumnName("topic_id");
            e.Property(c => c.Generation).HasColumnName("generation");
            e.Property(c => c.Rebuilding).HasColumnName("rebuilding");
            e.Property(c => c.ConsumerGroup).HasColumnName("consumer_group");
            e.Property(c => c.UpdatedAt).HasColumnName("updated_at");
        });

        return modelBuilder;
    }

    internal static void ValidateTablePrefix(string tablePrefix)
    {
        ArgumentNullException.ThrowIfNull(tablePrefix);
        if (tablePrefix.Length < 2 || tablePrefix[^1] != '_'
            || !tablePrefix.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_'))
        {
            throw new ArgumentException(
                $"The table prefix \"{tablePrefix}\" is invalid: use lowercase letters, digits and '_', ending with '_' after at least one other character, e.g. \"usecase_\".",
                nameof(tablePrefix));
        }
    }
}
