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

namespace Gaeco.UseCase.Infrastructure;

// Inside the namespace: otherwise the namespace Gaeco.UseCase hides the type UseCase.
using Gaeco.UseCase.Domain.Models;

/// <summary>
/// Represents the database context for the application, managing the use cases and their publication state.
/// </summary>
/// <remarks>
/// This class is the primary entry point for interacting with the underlying database
/// using Entity Framework Core.
/// </remarks>
public class UseCaseDbContext : DbContext
{
    /// <summary>
    /// Gets or sets the <see cref="DbSet{TEntity}"/> for the <see cref="UseCase"/> entities.
    /// </summary>
    public DbSet<UseCase> UseCases { get; set; }

    /// <summary>
    /// Gets or sets the <see cref="DbSet{TEntity}"/> for the <see cref="UseCasePublication"/> entities:
    /// what was last published of each use case on the Gaeco.UseCase.Contracts topic.
    /// </summary>
    public DbSet<UseCasePublication> UseCasePublications { get; set; }

    /// <summary>
    /// Gets or sets the <see cref="DbSet{TEntity}"/> for the <see cref="TopicPosition"/> entities: the
    /// service's record of each topic it publishes to.
    /// </summary>
    public DbSet<TopicPosition> TopicPositions { get; set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="UseCaseDbContext"/> class.
    /// </summary>
    /// <param name="options">The options to be used by a <see cref="DbContext"/>.</param>
    public UseCaseDbContext(DbContextOptions<UseCaseDbContext> options) : base(options)
    {
    }

    /// <summary>
    /// Configures the schema needed for the context's model.
    /// </summary>
    /// <remarks>
    /// This method is called by the framework to build the model and its mappings.
    /// It defines the primary keys ( the guid's ) and property configurations for the entities.
    /// </remarks>
    /// <param name="modelBuilder">The builder being used to construct the model for this context.</param>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<UseCase>().HasKey(x => x.Id);
        modelBuilder.Entity<UseCasePublication>().HasKey(x => x.UseCaseId);
        modelBuilder.Entity<TopicPosition>().HasKey(x => x.Topic);
        base.OnModelCreating(modelBuilder);
    }
}