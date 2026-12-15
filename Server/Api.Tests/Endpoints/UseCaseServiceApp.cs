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
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Gaeco.UseCase.Infrastructure;

namespace Gaeco.UseCase.Api.Tests.Endpoints;

/// <summary>
/// The real application with its JWT bearer scheme; an in-memory database and no background workers.
/// </summary>
/// <param name="environment">The host environment.</param>
/// <param name="database">The name of the in-memory database.</param>
/// <param name="signingKey">The key the realm signs with in place of its published keys; null: they are fetched.</param>
internal sealed class UseCaseServiceApp(string environment, string database, SecurityKey? signingKey = null)
    : WebApplicationFactory<Program>
{
    public const string Issuer = "https://keycloak.test/realms/gaeco";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        // Every setting that is validated on start, also where appsettings.Development.json is not read.
        builder.UseSetting("KEYCLOAK_CLIENT_ID", "core-use-case");
        builder.UseSetting("KEYCLOAK_CLIENT_SECRET", "secret");
        builder.UseSetting("Keycloak:ServerUrl", "https://keycloak.test");
        builder.UseSetting("Keycloak:Realm", "gaeco");
        builder.UseSetting("OpenTelemetry:OtlpEndpoint", "http://localhost:18889");

        builder.ConfigureServices(s =>
        {
            foreach (var worker in s.Where(d => d.ServiceType == typeof(IHostedService)
                                                && d.ImplementationType?.Assembly == typeof(Program).Assembly).ToList())
            {
                s.Remove(worker);
            }

            s.RemoveAll<DbContextOptions<UseCaseDbContext>>();
            s.RemoveAll<IDbContextOptionsConfiguration<UseCaseDbContext>>();
            s.AddDbContext<UseCaseDbContext>(o => o.UseInMemoryDatabase(database));

            if (signingKey is not null)
            {
                s.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, jwt =>
                {
                    var realm = new OpenIdConnectConfiguration { Issuer = Issuer };
                    realm.SigningKeys.Add(signingKey);
                    jwt.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(realm);
                    jwt.TokenValidationParameters.IssuerSigningKey = signingKey;
                });
            }
        });
    }
}
