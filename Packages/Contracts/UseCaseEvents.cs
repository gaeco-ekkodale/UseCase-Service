// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace Gaeco.UseCase.Contracts;

/// <summary>The Kafka topic of the use cases and its settings, fixed by the contract.</summary>
public static class UseCaseTopics
{
    /// <summary>One message per use case, key <see cref="UseCaseEventKeys.UseCase"/>; a deleted use case is a tombstone.</summary>
    public const string UseCases = "ekkodale.gaeco.core-use-case.public.usecases";

    /// <summary>The topic has exactly one partition.</summary>
    public const int Partitions = 1;

    /// <summary>
    /// The settings of a compacted gaeco topic: the latest message per key is kept, tombstones for
    /// 7 days (a reader with unread messages older than that reads from the start), and a replaced value
    /// is gone within about two hours, so a rebuild reads little history.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Configs { get; } = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>
    {
        ["cleanup.policy"] = "compact",
        ["delete.retention.ms"] = "604800000",
        ["segment.ms"] = "3600000",
        ["max.compaction.lag.ms"] = "3600000",
    });
}

/// <summary>
/// The Kafka message keys. A key part is percent-encoded (every UTF-8 byte except
/// <c>A-Z a-z 0-9 - _ . ~</c> becomes <c>%XX</c>); a GUID has nothing to encode.
/// </summary>
public static class UseCaseEventKeys
{
    /// <summary>The key of a use case: its id in the "D" format (lower-case, with hyphens).</summary>
    /// <param name="useCaseId">The UseCaseService id of the use case.</param>
    public static string UseCase(Guid useCaseId) => useCaseId.ToString("D");

    /// <summary>Reads a key of <see cref="UseCaseTopics.UseCases"/>; false if it is none. Never throws.</summary>
    /// <param name="key">The message key.</param>
    /// <param name="useCaseId">The use case.</param>
    public static bool TryParseUseCase(string? key, out Guid useCaseId)
    {
        useCaseId = Guid.Empty;
        return key is not null && Guid.TryParse(DecodePart(key), out useCaseId);
    }

    /// <summary>Percent-encodes one key part.</summary>
    /// <param name="part">The part.</param>
    public static string EncodePart(string part)
    {
        ArgumentNullException.ThrowIfNull(part);
        var builder = new StringBuilder(part.Length);
        foreach (var b in Encoding.UTF8.GetBytes(part))
        {
            if (b is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z' or >= (byte)'0' and <= (byte)'9'
                or (byte)'-' or (byte)'_' or (byte)'.' or (byte)'~')
                builder.Append((char)b);
            else
                builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return builder.ToString();
    }

    /// <summary>Decodes one percent-encoded key part.</summary>
    /// <param name="part">The part.</param>
    public static string DecodePart(string part) => Uri.UnescapeDataString(part);
}

/// <summary>
/// The Kafka headers, CloudEvents 1.0 in binary mode. Every message carries them, tombstones
/// included; the values are UTF-8.
/// </summary>
public static class UseCaseEventHeaders
{
    /// <summary>The CloudEvents version, <see cref="SpecVersionValue"/>.</summary>
    public const string SpecVersion = "ce_specversion";

    /// <summary>The event type, one of <see cref="UseCaseEventTypes"/>.</summary>
    public const string Type = "ce_type";

    /// <summary>A unique id of the message, a GUID.</summary>
    public const string Id = "ce_id";

    /// <summary>The writer, as its Keycloak client id. Informational.</summary>
    public const string Source = "ce_source";

    /// <summary>When the event occurred, RFC 3339 in UTC. Informational.</summary>
    public const string Time = "ce_time";

    /// <summary><see cref="JsonContentType"/>; absent on a tombstone.</summary>
    public const string ContentType = "content-type";

    /// <summary>The value of <see cref="SpecVersion"/>.</summary>
    public const string SpecVersionValue = "1.0";

    /// <summary>The value of <see cref="ContentType"/>.</summary>
    public const string JsonContentType = "application/json";

    /// <summary>The headers of one message, with a new <see cref="Id"/> on each call.</summary>
    /// <param name="eventType">One of <see cref="UseCaseEventTypes"/>.</param>
    /// <param name="source">The writer's Keycloak client id.</param>
    /// <param name="time">When the event occurred.</param>
    /// <param name="tombstone">Whether the message is a tombstone, which has no <see cref="ContentType"/>.</param>
    public static IReadOnlyList<KeyValuePair<string, string>> Create(string eventType, string source, DateTimeOffset time, bool tombstone = false)
    {
        var headers = new List<KeyValuePair<string, string>>(6)
        {
            new(SpecVersion, SpecVersionValue),
            new(Type, eventType),
            new(Id, Guid.NewGuid().ToString("D")),
            new(Source, source),
            new(Time, time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)),
        };
        if (!tombstone)
            headers.Add(new(ContentType, JsonContentType));
        return headers;
    }
}

/// <summary>The values of the <see cref="UseCaseEventHeaders.Type"/> header.</summary>
public static class UseCaseEventTypes
{
    /// <summary>Body: <see cref="Gaeco.UseCase.Contracts.UseCaseUpserted"/>.</summary>
    public const string UseCaseUpserted = "UseCaseUpserted";

    /// <summary>A tombstone: no body, the id is the key.</summary>
    public const string UseCaseDeleted = "UseCaseDeleted";

    /// <summary>
    /// Whether <paramref name="eventType"/> is a type of this contract version. Readers skip unknown
    /// types quietly: they belong to a newer contract version.
    /// </summary>
    /// <param name="eventType">The value of the <see cref="UseCaseEventHeaders.Type"/> header.</param>
    public static bool IsKnown(string? eventType) => eventType is UseCaseUpserted or UseCaseDeleted;
}

/// <summary>An event of one use case: <see cref="UseCaseUpserted"/> or <see cref="UseCaseDeleted"/>.</summary>
public abstract record UseCaseEvent
{
    /// <summary>Only the event types of this contract derive from it.</summary>
    private protected UseCaseEvent()
    {
    }

    /// <summary>The UseCaseService id of the use case; the same as in the key.</summary>
    [JsonPropertyOrder(-1)]
    public Guid UseCaseId { get; init; }

    /// <summary>The topic the event belongs to.</summary>
    [JsonIgnore]
    public string Topic => UseCaseTopics.UseCases;

    /// <summary>The message key of the event (<see cref="UseCaseEventKeys.UseCase"/>).</summary>
    public string ToKey() => UseCaseEventKeys.UseCase(UseCaseId);
}

/// <summary>A use case with its full state. A reader replaces what it holds for the use case.</summary>
public sealed record UseCaseUpserted : UseCaseEvent
{
    /// <summary>The name of the use case, never empty.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>The description of the use case, or null if it has none.</summary>
    public string? Description { get; init; }
}

/// <summary>
/// The use case was deleted. On the topic this is a tombstone, a message without a value; the type
/// carries its key to the reader and is never serialized.
/// </summary>
public sealed record UseCaseDeleted : UseCaseEvent;
