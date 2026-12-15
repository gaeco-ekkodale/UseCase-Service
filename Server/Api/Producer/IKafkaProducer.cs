// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

namespace Gaeco.UseCase.Api.Producer;

/// <summary>A message to send: a null value is a tombstone.</summary>
/// <param name="Key">The message key.</param>
/// <param name="Value">The body, UTF-8 JSON, or null.</param>
/// <param name="Headers">The headers, as UTF-8 strings.</param>
public sealed record OutgoingMessage(string Key, byte[]? Value, IReadOnlyList<KeyValuePair<string, string>> Headers);

/// <summary>The transactional producer of the service's single-writer topics.</summary>
public interface IKafkaProducer
{
    /// <summary>
    /// Sends <paramref name="messages"/> in one Kafka transaction. <paramref name="beforeCommit"/>
    /// gets the offsets the broker assigned, in order; if it throws, the transaction is aborted and
    /// nothing becomes visible to <c>read_committed</c> readers.
    /// </summary>
    /// <remarks>
    /// A retriable commit error is retried with the same transaction. The messages count as
    /// committed only when this returns.
    /// </remarks>
    /// <param name="topic">The topic.</param>
    /// <param name="messages">The messages, at least one.</param>
    /// <param name="beforeCommit">Checks the offsets before the commit.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The offsets of the committed messages.</returns>
    /// <exception cref="TransactionAbortedException">
    /// Kafka required an abort, and it was aborted: nothing of it is on the topic; send it again in a new transaction.
    /// </exception>
    /// <exception cref="TransactionOutcomeUnknownException">
    /// The commit failed for good; the producer is rebuilt on the next use. The transaction may or may not be on the topic.
    /// </exception>
    Task<IReadOnlyList<long>> SendTransactionAsync(
        string topic, IReadOnlyList<OutgoingMessage> messages, Action<IReadOnlyList<long>> beforeCommit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Initializes the transactional producer if it is not yet, which aborts a transaction a previous
    /// instance with the same transactional id left open.
    /// </summary>
    void EnsureInitialized();
}

/// <summary>A transaction Kafka required to abort, aborted: nothing of it is on the topic.</summary>
public sealed class TransactionAbortedException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="TransactionAbortedException"/> class.</summary>
    /// <param name="offsets">The offsets the aborted messages took, or null if not all of them were delivered.</param>
    /// <param name="innerException">The Kafka error.</param>
    public TransactionAbortedException(IReadOnlyList<long>? offsets, Exception innerException)
        : base("Kafka required the transaction to be aborted; it was aborted.", innerException)
    {
        Offsets = offsets;
    }

    /// <summary>
    /// The offsets the aborted messages took, in order, or null if not all of them were delivered.
    /// The abort marker takes the offset after the last one.
    /// </summary>
    public IReadOnlyList<long>? Offsets { get; }
}

/// <summary>The commit of a transaction failed for good: whether it is on the topic is unknown.</summary>
public sealed class TransactionOutcomeUnknownException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="TransactionOutcomeUnknownException"/> class.</summary>
    /// <param name="innerException">The Kafka error.</param>
    public TransactionOutcomeUnknownException(Exception innerException)
        : base("Committing the transaction failed; whether it is on the topic is unknown.", innerException)
    {
    }
}
