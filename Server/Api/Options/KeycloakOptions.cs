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

namespace Gaeco.UseCase.Api.Options;

/// <summary>
/// Provides a class to manage connection information for keycloak.
/// </summary>
public class KeycloakOptions
{
    public const string Keycloak = "Keycloak";
    /// <summary>
    /// Keycloak server url.
    /// </summary>
    [Required]
    public required string ServerUrl { get; set; }

    /// <summary>
    /// Realm used in the connection.
    /// </summary>
    [Required]
    public required string Realm { get; set; }

    /// <summary>
    /// Url to the realm.
    /// </summary>
    [Required]
    public string RealmUrl => $"{ServerUrl}/realms/{Realm}";

    /// <summary>The variable with the service's client id, set by the AppOrchestrator per container.</summary>
    public const string ClientIdVariable = "KEYCLOAK_CLIENT_ID";

    /// <summary>The variable with the secret of the client in <see cref="ClientIdVariable"/>.</summary>
    public const string ClientSecretVariable = "KEYCLOAK_CLIENT_SECRET";

    /// <summary>
    /// The service's own client (<c>core-use-case</c>): the audience an access token must name in <c>aud</c>, and
    /// the login to Kafka. <c>Keycloak:ClientId</c>, else <see cref="ClientIdVariable"/>.
    /// </summary>
    [Required(ErrorMessage = $"{ClientIdVariable} is not set: the service's Keycloak client, which the AppOrchestrator sets.")]
    public string? ClientId { get; set; }

    /// <summary>The secret of <see cref="ClientId"/>: <c>Keycloak:ClientSecret</c>, else <see cref="ClientSecretVariable"/>.</summary>
    [Required(ErrorMessage = $"{ClientSecretVariable} is not set: the secret of the service's Keycloak client, which the AppOrchestrator sets.")]
    public string? ClientSecret { get; set; }

    /// <summary>
    /// The realm client whose roles decide who is an admin (<c>Keycloak:AdminClientId</c>): the client the PluginHost
    /// exchanges the token of the PlatformConfig client for. Only admins create, change and delete use cases.
    /// </summary>
    public string AdminClientId { get; set; } = "core-platform-config";

    /// <summary>The client role of an admin of <see cref="AdminClientId"/> (<c>Keycloak:AdminRole</c>).</summary>
    public string AdminRole { get; set; } = "admin";

    /// <summary>Takes <see cref="ClientId"/> and <see cref="ClientSecret"/> from the AppOrchestrator's variables where they are not configured.</summary>
    public void FallBackToVariables(IConfiguration configuration)
    {
        if (string.IsNullOrEmpty(ClientId))
            ClientId = configuration[ClientIdVariable];
        if (string.IsNullOrEmpty(ClientSecret))
            ClientSecret = configuration[ClientSecretVariable];
    }
}