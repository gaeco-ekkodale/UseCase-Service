// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.UseCase.Api.DTOs;

namespace Gaeco.UseCase.Api.Services.Publishing;

/// <summary>
/// How far <see cref="UseCasesPublisher"/> got with publishing the use cases, for the progress hub.
/// </summary>
/// <remarks>
/// An event counts as sent once Kafka acknowledged it. A failed cycle keeps what it had left as
/// pending and sets <see cref="PublicationProgressDto.Retrying"/> until a cycle succeeds.
/// </remarks>
public sealed class UseCasePublicationProgress
{
    /// <summary>The stream in <see cref="PublicationProgressDto.Source"/>.</summary>
    public const string Source = "useCases";

    private readonly Lock _lock = new();

    private long _pending;
    private long _sent;
    private Guid? _useCaseId;
    private bool _retrying;
    private bool _readingBack;
    private long _read;
    private long _end;

    /// <summary>
    /// Raised after <see cref="Current"/> changed, on the thread that changed it: a handler returns at
    /// once and does not throw.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>The current state.</summary>
    public PublicationProgressDto Current
    {
        get
        {
            lock (_lock)
                return _readingBack
                    ? new(Source, Math.Max(0, _end - _read), _read, null, _retrying, Rereading: true)
                    : new(Source, _pending, _sent, _useCaseId?.ToString(), _retrying, Rereading: false);
        }
    }

    /// <summary>The current state of every stream, as the progress hub sends it.</summary>
    public IReadOnlyList<PublicationProgressDto> Snapshot() => [Current];

    /// <summary>The topic is read back up to <paramref name="end"/>.</summary>
    /// <param name="end">The offset the read stops at.</param>
    public void ReadingBack(long end)
    {
        lock (_lock)
        {
            _readingBack = true;
            _read = 0;
            _end = end;
        }
        OnChanged();
    }

    /// <summary>The message at <paramref name="offset"/> was read back.</summary>
    /// <param name="offset">Its offset.</param>
    public void Read(long offset)
    {
        lock (_lock)
            _read = offset + 1;
        OnChanged();
    }

    /// <summary>Reading the topic back is over, done or failed.</summary>
    public void ReadBackEnded()
    {
        lock (_lock)
            _readingBack = false;
        OnChanged();
    }

    /// <summary>The events to send are known.</summary>
    /// <param name="events">Their number.</param>
    public void ChangesKnown(int events)
    {
        lock (_lock)
        {
            // The count starts over once everything was published.
            if (_pending == 0 && events > 0)
                _sent = 0;
            _pending = events;
        }
        OnChanged();
    }

    /// <summary>The event of a use case was acknowledged.</summary>
    /// <param name="useCaseId">The use case.</param>
    public void Sent(Guid useCaseId)
    {
        lock (_lock)
        {
            _sent++;
            _pending = Math.Max(0, _pending - 1);
            _useCaseId = useCaseId;
        }
        OnChanged();
    }

    /// <summary>A cycle published everything.</summary>
    public void Succeeded()
    {
        lock (_lock)
        {
            _pending = 0;
            _retrying = false;
        }
        OnChanged();
    }

    /// <summary>A cycle failed; what it had left stays pending until a cycle succeeds.</summary>
    public void Failed()
    {
        lock (_lock)
            _retrying = true;
        OnChanged();
    }

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
