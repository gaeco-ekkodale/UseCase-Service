// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.UseCase.Api.Telemetry;
using FastEndpoints;
using FastEndpoints.Swagger;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Reflection;
using System.Text.Json;
using Gaeco.UseCase.Api.Extensions.ServiceExtensions;
using Gaeco.UseCase.Api.Hubs;
using Gaeco.UseCase.Api.Options;
using Gaeco.UseCase.Api.Producer;
using Gaeco.UseCase.Api.Services;
using Gaeco.UseCase.Api.Services.Publishing;
using Gaeco.UseCase.Domain.Repositories;
using Gaeco.UseCase.Infrastructure;
using Gaeco.UseCase.Infrastructure.Repositories;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
ConfigurationManager configuration = builder.Configuration;

builder.Services.AddOptions<PostgresOptions>()
    .Bind(builder.Configuration.GetSection(PostgresOptions.Postgres))
    .ValidateDataAnnotations();

// The service's own client: the audience of its API and its login to Kafka.
builder.Services.AddOptions<KeycloakOptions>()
    .Bind(builder.Configuration.GetSection(KeycloakOptions.Keycloak))
    .PostConfigure(options => options.FallBackToVariables(configuration))
    .ValidateDataAnnotations()
    // The broker accepts only logged-in apps: a missing client fails the start, not the first send.
    .ValidateOnStart();

builder.Services.AddOptions<KafkaOptions>()
    .Bind(builder.Configuration.GetSection(KafkaOptions.SectionName))
    .ValidateDataAnnotations();

TelemetryOptions? telOpts = configuration.GetSection("OpenTelemetry").Get<TelemetryOptions>();
if (telOpts is null)
    throw new InvalidOperationException("OpenTelemetry configuration is missing");
builder.AddMonitoring(telOpts, Assembly.GetExecutingAssembly());

builder.Services.AddPostgres();
builder.Services.AddScoped<IUseCasesRepository, UseCasesRepository>();
builder.Services.AddScoped<IUseCasePublicationRepository, UseCasePublicationRepository>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IKafkaProducer, KafkaProducer>();
builder.Services.AddSingleton<ITopicAdmin, KafkaTopicAdmin>();
builder.Services.AddSingleton<ITopicReader, KafkaTopicReader>();
builder.Services.AddSingleton<UseCasePublicationSignal>();
builder.Services.AddScoped<UseCasesPublisher>();
builder.Services.AddHostedService<UseCasePublicationHostedService>();
// Tells the clients how far the publication is, on /hubs/progress.
builder.Services.AddSignalR();
builder.Services.AddSingleton<UseCasePublicationProgress>();
builder.Services.AddHostedService<ProgressBroadcastWorker>();
// Gives the memory of a publication or a read back to the system once the service is quiet.
builder.Services.AddHostedService<IdleMemoryTrimmer>();

builder.Services.AddFastEndpoints()
    .SwaggerDocument(o =>
{
    o.ShortSchemaNames = true;
    // The document is set up before UseFastEndpoints and would not see its camelCase names.
    o.SerializerSettings = s => s.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
});

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAllOrigins",
        builder => builder
            .AllowAnyOrigin()  // Allowing any origin
            .AllowAnyMethod()  // Allowing any HTTP method
            .AllowAnyHeader()); // Allowing any header
});

builder.Services.AddKeycloakAuthentication(builder.Environment);

WebApplication app = builder.Build();

var keycloak = app.Services.GetRequiredService<IOptions<KeycloakOptions>>().Value;
app.Logger.LogInformation("Keycloak client {ClientId}; admins: role {AdminRole} of {AdminClientId}.",
    keycloak.ClientId, keycloak.AdminRole, keycloak.AdminClientId);


// Configure the HTTP request pipeline.
app.UseCors("AllowAllOrigins");

// Respect reverse proxy headers (Traefik) for scheme/host
var fwdOptions = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedHost | ForwardedHeaders.XForwardedProto
};
fwdOptions.KnownIPNetworks.Clear();
fwdOptions.KnownProxies.Clear();
app.UseForwardedHeaders(fwdOptions);

app.UseHttpsRedirection();

// Ahead of the authorization: the Swagger UI and the OpenAPI document are public, the endpoints
// ask for a token (Authorize button).
app.UseSwaggerGen();

app.UseAuthentication();
app.UseAuthorization();

app.UseFastEndpoints(c =>
{
    c.Endpoints.RoutePrefix = "api";
    c.Endpoints.ShortNames = true;
    // Keep the FastEndpoints 5 error body: FE 8 would send title "Bad Request" and an extra
    // "detail" field. Clients and other services read this shape.
    c.Errors.UseProblemDetails(p =>
    {
        p.TypeTransformer = _ => "https://www.rfc-editor.org/rfc/rfc7231#section-6.5.1";
        p.TitleTransformer = _ => "One or more validation errors occurred.";
        p.DetailTransformer = _ => null;
    });
    c.Errors.ProducesMetadataType = typeof(ProblemDetails);
    c.Endpoints.Configurator = ep =>
    {
        ep.Description(d =>
            d.Produces<ProblemDetails>(400, "application/problem+json")
             .Produces(401)
             .Produces(403));
    };
});

app.MapHealthChecks("health").AllowAnonymous();
// Unauthenticated by design, see ProgressHub: counts and IDs only.
app.MapHub<ProgressHub>("/hubs/progress").AllowAnonymous();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<UseCaseDbContext>();
    // A database without migrations (the in-memory one of the tests) is used as it is.
    if (db.Database.IsRelational())
        await db.Database.MigrateAsync();
}

await app.RunAsync();
