// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Gaeco.UseCase.Api.Authorization;
using Gaeco.UseCase.Api.Options;


namespace Gaeco.UseCase.Api.Extensions.ServiceExtensions;

/// <summary>
/// Provides extension methods for IServiceCollection with topic: Authentication and Authorization
/// </summary>
public static class AuthExtensions
{
    /// <summary>
    /// Registers JWT Bearer authentication and authorization configured from <see cref="KeycloakOptions"/> via the options pattern.
    /// Assumes <see cref="KeycloakOptions"/> has already been added with AddOptions / Configure in DI. Accepts bearer
    /// tokens of the realm for this service: issuer, signature, lifetime, and the service's client
    /// (<see cref="KeycloakOptions.ClientId"/>) in <c>aud</c>. Every request not marked anonymous needs such a
    /// token, in every environment; Development only allows the realm's metadata over http. Endpoints that change use
    /// cases also need <see cref="AdminPolicy"/>.
    /// </summary>
    public static IServiceCollection AddKeycloakAuthentication(this IServiceCollection services, IHostEnvironment environment)
    {
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<KeycloakOptions>>((jwt, keycloak) =>
            {
                jwt.RequireHttpsMetadata = !environment.IsDevelopment();
                jwt.IncludeErrorDetails = true;
                jwt.Authority = keycloak.Value.RealmUrl;
                jwt.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateAudience = true,
                    ValidAudience = keycloak.Value.ClientId,
                    ValidateIssuerSigningKey = true,
                    ValidateIssuer = true,
                    ValidIssuer = keycloak.Value.RealmUrl,
                    ValidateLifetime = true,
                };
            });

        services.AddSingleton<IAuthorizationHandler, AdminAuthorizationHandler>();
        services.AddAuthorization(options =>
        {
            options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build();
            options.AddPolicy(AdminPolicy.Name, policy => policy
                .RequireAuthenticatedUser()
                .AddRequirements(new AdminRequirement()));
        });

        return services;
    }
}
