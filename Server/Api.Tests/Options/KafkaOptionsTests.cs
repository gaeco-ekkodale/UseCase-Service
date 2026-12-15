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
using Confluent.Kafka;
using Microsoft.Extensions.Configuration;
using Shouldly;
using Gaeco.UseCase.Api.Options;

namespace Gaeco.UseCase.Api.Tests.Options;

public class KafkaOptionsTests
{
    private static KafkaOptions Valid() => new()
    {
        Address = "broker:29092",
        TokenEndpoint = "http://keycloak/token",
    };

    private static KeycloakOptions Client(string? clientId = "core-use-case") => new()
    {
        ServerUrl = "http://keycloak",
        Realm = "gaeco",
        ClientId = clientId,
        ClientSecret = "secret",
    };

    private static bool IsValid(KafkaOptions options) =>
        Validator.TryValidateObject(options, new ValidationContext(options), [], validateAllProperties: true);

    /// <summary>Address and token endpoint come from configuration (environment <c>Kafka__*</c>).</summary>
    [Fact]
    public void Binding_TakesTheAddressAndTheTokenEndpoint()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Kafka:Address"] = "broker:29092",
                ["Kafka:TokenEndpoint"] = "http://keycloak/token",
            })
            .Build();

        var options = configuration.GetSection(KafkaOptions.SectionName).Get<KafkaOptions>()!;

        (options.Address, options.TokenEndpoint).ShouldBe(("broker:29092", "http://keycloak/token"));
    }

    /// <summary>The writer and the fixed transactional id follow the Keycloak client; the PluginHost grants the prefix "core-use-case.".</summary>
    [Fact]
    public void SourceAndTransactionalId_FollowTheClientId()
    {
        (KafkaOptions.Source(Client()), KafkaOptions.TransactionalId(Client())).ShouldBe(("core-use-case", "core-use-case.usecases"));
        (KafkaOptions.Source(Client("app-other")), KafkaOptions.TransactionalId(Client("app-other"))).ShouldBe(("app-other", "app-other.usecases"));

        var withoutLogin = Client(null);
        (KafkaOptions.Source(withoutLogin), KafkaOptions.TransactionalId(withoutLogin)).ShouldBe(("core-use-case", "core-use-case.usecases"));
    }

    /// <summary>The address and the token endpoint are required.</summary>
    [Fact]
    public void Validation_RequiresTheAddressAndTheTokenEndpoint()
    {
        IsValid(Valid()).ShouldBeTrue();

        var withoutTokenEndpoint = Valid();
        withoutTokenEndpoint.TokenEndpoint = null;
        IsValid(withoutTokenEndpoint).ShouldBeFalse();
    }

    /// <summary>
    /// The broker takes the access token of the service's Keycloak client; the scope "kafka" adds the
    /// audience the broker requires.
    /// </summary>
    [Fact]
    public void ApplyLogin_LogsInWithTheKeycloakClient()
    {
        var config = new ConsumerConfig();

        Valid().ApplyLogin(config, Client());

        config.SecurityProtocol.ShouldBe(SecurityProtocol.SaslPlaintext);
        config.SaslMechanism.ShouldBe(SaslMechanism.OAuthBearer);
        config.SaslOauthbearerMethod.ShouldBe(SaslOauthbearerMethod.Oidc);
        (config.SaslOauthbearerClientId, config.SaslOauthbearerClientSecret, config.SaslOauthbearerTokenEndpointUrl, config.SaslOauthbearerScope)
            .ShouldBe(("core-use-case", "secret", "http://keycloak/token", "kafka"));
    }

    /// <summary>Without a client id (a test broker without login) the config stays unauthenticated.</summary>
    [Fact]
    public void ApplyLogin_WithoutClientId_AddsNothing()
    {
        var config = new ConsumerConfig();

        Valid().ApplyLogin(config, Client(null));

        config.SecurityProtocol.ShouldBeNull();
    }

    /// <summary>The broker lets an app use only the consumer groups that start with its client id and a dot.</summary>
    [Fact]
    public void ConsumerGroup_StartsWithTheClientId() =>
        KafkaOptions.ConsumerGroup(Client(), "topic-reader").ShouldBe("core-use-case.topic-reader");

    /// <summary>librdkafka's buffers are bounded: a few MB fetched and queued instead of up to 64 MB and 1 GB.</summary>
    [Fact]
    public void LimitBuffers_BoundsWhatLibrdkafkaHolds()
    {
        var producer = new ProducerConfig();
        var consumer = new ConsumerConfig();

        KafkaOptions.LimitBuffers(producer);
        KafkaOptions.LimitBuffers(consumer);

        (producer.QueueBufferingMaxKbytes, producer.QueueBufferingMaxMessages).ShouldBe((16 * 1024, 10_000));
        (consumer.FetchMaxBytes, consumer.MaxPartitionFetchBytes, consumer.QueuedMaxMessagesKbytes).ShouldBe((4 * 1024 * 1024, 4 * 1024 * 1024, 4 * 1024));
    }
}
