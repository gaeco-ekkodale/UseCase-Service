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
using System.ComponentModel.DataAnnotations.Schema;

namespace Gaeco.UseCase.Domain.Models;

/// <summary>
/// The service's record of a topic it publishes to: which topic (by id) and the offset its next
/// message gets. One row per topic. A topic that disagrees with it was recreated, lost messages or got
/// messages the service does not know of; the publication state is then read back from the topic.
/// </summary>
[Table("topic_position")]
public class TopicPosition
{
    /// <summary>Gets the name of the topic.</summary>
    [Key]
    [MaxLength(249)]
    [Column("topic")]
    public string Topic { get; private set; } = string.Empty;

    /// <summary>Gets the Kafka topic id, or null if the broker has none.</summary>
    [MaxLength(64)]
    [Column("topic_id")]
    public string? TopicId { get; private set; }

    /// <summary>Gets the end of the committed data after the service's last transaction: the offset its next message gets.</summary>
    [Column("next_offset")]
    public long NextOffset { get; private set; }

    /// <summary>Initializes a new instance of the <see cref="TopicPosition"/> class.</summary>
    /// <param name="topic">The name of the topic.</param>
    public TopicPosition(string topic)
    {
        Topic = topic;
    }

    /// <summary>Why the topic as the broker has it disagrees with this record, or null if it agrees.</summary>
    /// <param name="topicId">The id of the topic now, or null if the broker has none.</param>
    /// <param name="endOffset">The end of the committed data now.</param>
    public string? Disagreement(string? topicId, long endOffset) =>
        topicId != TopicId ? $"the topic was recreated (id {topicId ?? "none"}, recorded {TopicId ?? "none"})"
        : endOffset < NextOffset ? $"the topic ends at {endOffset}, before the recorded {NextOffset}: it lost messages"
        : endOffset > NextOffset ? $"the topic ends at {endOffset}, after the recorded {NextOffset}: it has messages this record does not know of"
        : null;

    /// <summary>Records the topic as it was read back: its id and the end of its committed data.</summary>
    /// <param name="topicId">The id of the topic, or null if the broker has none.</param>
    /// <param name="endOffset">The offset the read ended at.</param>
    public void ReadBack(string? topicId, long endOffset)
    {
        TopicId = topicId;
        NextOffset = endOffset;
    }

    /// <summary>Whether messages that got <paramref name="offsets"/> start at <see cref="NextOffset"/> without a gap.</summary>
    /// <param name="offsets">The offsets of the messages of one transaction, in order.</param>
    public bool Continues(IReadOnlyList<long> offsets)
    {
        for (var i = 0; i < offsets.Count; i++)
        {
            if (offsets[i] != NextOffset + i)
                return false;
        }
        return true;
    }

    /// <summary>Records a committed transaction of <paramref name="messages"/> messages.</summary>
    /// <param name="messages">The number of messages.</param>
    public void Committed(int messages)
    {
        // The commit marker takes the offset after the last message.
        NextOffset += messages + 1;
    }

    /// <summary>
    /// Records an aborted transaction of <paramref name="messages"/> messages: none of them is
    /// visible, but they and the abort marker took offsets.
    /// </summary>
    /// <param name="messages">The number of messages.</param>
    public void Aborted(int messages)
    {
        NextOffset += messages + 1;
    }

    /// <remarks>Required by Entity Framework Core for materialization.</remarks>
    private TopicPosition()
    {
    }
}
