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
using Microsoft.Extensions.Configuration;
using Shouldly;
using Gaeco.UseCase.Api.Options;

namespace Gaeco.UseCase.Api.Tests.Options;

public class KeycloakOptionsTests
{
    private static KeycloakOptions Read(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Keycloak:ServerUrl"] = "http://keycloak",
                ["Keycloak:Realm"] = "gaeco",
            }.Concat(settings))
            .Build();
        var options = configuration.GetSection(KeycloakOptions.Keycloak).Get<KeycloakOptions>()!;
        options.FallBackToVariables(configuration);
        return options;
    }

    private static List<ValidationResult> Validate(KeycloakOptions options)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true);
        return results;
    }

    /// <summary>The AppOrchestrator sets the client as KEYCLOAK_CLIENT_ID and KEYCLOAK_CLIENT_SECRET.</summary>
    [Fact]
    public void TheClient_ComesFromTheAppOrchestratorsVariables()
    {
        var options = Read(new() { ["KEYCLOAK_CLIENT_ID"] = "core-use-case", ["KEYCLOAK_CLIENT_SECRET"] = "secret" });

        (options.ClientId, options.ClientSecret).ShouldBe(("core-use-case", "secret"));
        Validate(options).ShouldBeEmpty();
    }

    /// <summary><c>Keycloak:ClientId</c> and <c>Keycloak:ClientSecret</c> take precedence over the variables.</summary>
    [Fact]
    public void TheKeycloakSection_TakesPrecedence()
    {
        var options = Read(new()
        {
            ["KEYCLOAK_CLIENT_ID"] = "core-use-case",
            ["KEYCLOAK_CLIENT_SECRET"] = "secret",
            ["Keycloak:ClientId"] = "app-other",
            ["Keycloak:ClientSecret"] = "other-secret",
        });

        (options.ClientId, options.ClientSecret).ShouldBe(("app-other", "other-secret"));
    }

    /// <summary>A missing client fails the start with the variables the AppOrchestrator sets.</summary>
    [Fact]
    public void Validation_NamesTheMissingVariables()
    {
        var results = Validate(Read([]));

        results.ShouldContain(result => result.ErrorMessage!.StartsWith("KEYCLOAK_CLIENT_ID is not set") && result.ErrorMessage.Contains("AppOrchestrator"));
        results.ShouldContain(result => result.ErrorMessage!.StartsWith("KEYCLOAK_CLIENT_SECRET is not set") && result.ErrorMessage.Contains("AppOrchestrator"));
    }
}
