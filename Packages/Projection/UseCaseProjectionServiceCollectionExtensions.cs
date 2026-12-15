// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Confluent.Kafka;
using Gaeco.UseCase.Projection.Internal;
using Gaeco.UseCase.Projection.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Gaeco.UseCase.Contracts;

namespace Gaeco.UseCase.Projection;

/// <summary>Registers the use case projection.</summary>
public static class UseCaseProjectionServiceCollectionExtensions
{
    /// <summary>
    /// Keeps a projection of the gaeco use cases in <typeparamref name="TDbContext"/>: the reader of
    /// <see cref="UseCaseTopics.UseCases"/> as a hosted service, <see cref="IUseCaseCatalog"/> and
    /// <see cref="IUseCaseQueries"/> (scoped) and <see cref="IUseCaseProjectionProgress"/> (singleton).
    /// Tests add <see cref="IUseCaseProjector"/> with
    /// <see cref="UseCaseProjectorServiceCollectionExtensions.AddUseCaseProjector{TDbContext}"/>. One
    /// projection per service, and one running reader per database.
    /// </summary>
    /// <typeparam name="TDbContext">The service's DbContext on PostgreSQL; it calls <see cref="UseCaseProjectionModelBuilderExtensions.ApplyUseCaseProjection"/>.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Sets <see cref="UseCaseProjectionOptions.ConsumerGroup"/> and <see cref="UseCaseProjectionOptions.BootstrapServers"/>.</param>
    /// <returns>The service collection, for chaining.</returns>
    /// <exception cref="ArgumentException">A required option is missing.</exception>
    /// <exception cref="InvalidOperationException">The projection is registered already.</exception>
    public static IServiceCollection AddUseCaseProjection<TDbContext>(this IServiceCollection services, Action<UseCaseProjectionOptions> configure)
        where TDbContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new UseCaseProjectionOptions();
        configure(options);
        if (string.IsNullOrWhiteSpace(options.ConsumerGroup))
            throw new ArgumentException($"{nameof(UseCaseProjectionOptions.ConsumerGroup)} is required, e.g. \"app-my-service.usecase\".", nameof(configure));
        if (string.IsNullOrWhiteSpace(options.BootstrapServers))
            throw new ArgumentException($"{nameof(UseCaseProjectionOptions.BootstrapServers)} is required: pass the Kafka address from the service's own Kafka settings.", nameof(configure));
        if (services.Any(d => d.ServiceType == typeof(IOptions<UseCaseProjectionOptions>)))
            throw new InvalidOperationException($"{nameof(AddUseCaseProjection)} was already called; a service keeps one use case projection.");

        services.AddSingleton(Options.Create(options));
        services.AddScoped<UseCaseProjector<TDbContext>>();
        services.AddScoped<IUseCaseCatalog, UseCaseCatalog<TDbContext>>();
        services.AddScoped<IUseCaseQueries, UseCaseQueries<TDbContext>>();
        services.AddSingleton<UseCaseProjectionProgressTracker>();
        services.AddSingleton<IUseCaseProjectionProgress>(provider => provider.GetRequiredService<UseCaseProjectionProgressTracker>());
        services.AddHostedService<UseCaseProjectionConsumer<TDbContext>>();
        return services;
    }

    /// <summary>
    /// Adds a scoped <see cref="IUseCaseProjectionHandler"/>, called with what each batch changed inside
    /// its transaction. Handlers run in registration order.
    /// </summary>
    /// <typeparam name="THandler">The handler.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <returns>The service collection, for chaining.</returns>
    public static IServiceCollection AddUseCaseProjectionHandler<THandler>(this IServiceCollection services)
        where THandler : class, IUseCaseProjectionHandler
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IUseCaseProjectionHandler, THandler>());
        return services;
    }

    /// <summary>
    /// Adds a scoped <see cref="IUseCaseDataOwner"/> whose data of deleted use cases a hosted cleanup
    /// deletes, and <see cref="IUseCaseCleanupSignal"/> (singleton). Any number of owners; the cleanup
    /// is added once. Called before or after
    /// <see cref="AddUseCaseProjection{TDbContext}"/>, which it needs: without it the cleanup fails at start.
    /// </summary>
    /// <typeparam name="TOwner">The owner.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <returns>The service collection, for chaining.</returns>
    public static IServiceCollection AddUseCaseDataOwner<TOwner>(this IServiceCollection services)
        where TOwner : class, IUseCaseDataOwner
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IUseCaseDataOwner, TOwner>());
        services.TryAddSingleton<UseCaseCleanupSignal>();
        services.TryAddSingleton<IUseCaseCleanupSignal>(provider => provider.GetRequiredService<UseCaseCleanupSignal>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, UseCaseDataCleanup>());
        return services;
    }
}

/// <summary>The settings of the use case projection.</summary>
public sealed class UseCaseProjectionOptions
{
    /// <summary>
    /// The Kafka consumer group and client id, e.g. <c>"app-my-service.usecase"</c>. The reader commits
    /// its position there for monitoring only; the checkpoint stores it as information.
    /// </summary>
    public string? ConsumerGroup { get; set; }

    /// <summary>The Kafka bootstrap servers, from the service's own Kafka settings.</summary>
    public string? BootstrapServers { get; set; }

    /// <summary>
    /// Optional: adds the service's settings to the reader's consumer, e.g. the login. The settings of
    /// the reading rules (bootstrap servers, group and client id, isolation level, offset reset, offset
    /// store, auto commit, partition EOF, fetch wait and backoff) are applied after it, so it cannot
    /// change them.
    /// </summary>
    public Action<ClientConfig>? ConfigureKafka { get; set; }
}
