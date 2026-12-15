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
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;
using Gaeco.UseCase.Domain.Repositories;
using Gaeco.UseCase.Infrastructure.Repositories;

namespace Gaeco.UseCase.Infrastructure.Tests;

/// <summary>
/// A PostgreSQL container per test class with the service's migrations applied, so the tests run
/// against the real schema.
/// </summary>
public class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:18").Build();

    public string ConnectionString { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        ConnectionString = _container.GetConnectionString();

        await using var context = CreateContext();
        await context.Database.MigrateAsync();
    }

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    /// <summary>A fresh DbContext on the container, e.g. to read what a test left behind.</summary>
    public UseCaseDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<UseCaseDbContext>().UseNpgsql(ConnectionString).Options);

    /// <summary>
    /// Empties the use cases, the publication state and the topic record, then builds the services
    /// with the real repositories.
    /// </summary>
    /// <param name="configure">Adds or replaces services, e.g. a fake producer.</param>
    public async Task<ServiceProvider> CreateServicesAsync(Action<IServiceCollection>? configure = null)
    {
        await using (var context = CreateContext())
            await context.Database.ExecuteSqlRawAsync("TRUNCATE usecase, use_case_publication, topic_position");

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<UseCaseDbContext>(o => o.UseNpgsql(ConnectionString));
        services.AddScoped<IUseCasesRepository, UseCasesRepository>();
        services.AddScoped<IUseCasePublicationRepository, UseCasePublicationRepository>();
        configure?.Invoke(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }
}
