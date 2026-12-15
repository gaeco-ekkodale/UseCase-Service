// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.UseCase.Projection.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Gaeco.UseCase.Contracts;

namespace Gaeco.UseCase.Projection.Tests;

/// <summary><see cref="IUseCaseProjectionProgress.Changed"/> is raised on a change of the state only.</summary>
public sealed class UseCaseProjectionProgressTests
{
    private readonly UseCaseProjectionProgressTracker _tracker = new(NullLogger<UseCaseProjectionProgressTracker>.Instance);
    private int _changes;

    public UseCaseProjectionProgressTests() => ((IUseCaseProjectionProgress)_tracker).Changed += (_, _) => _changes++;

    [Fact]
    public void Set_RaisesChanged_AfterCurrentChanged()
    {
        long? seen = null;
        _tracker.Changed += (_, _) => seen = _tracker.Current.Pending;

        _tracker.Set(UseCaseTopics.UseCases, 0, 5, rebuilding: false, caughtUp: false);

        Assert.Equal(1, _changes);
        Assert.Equal(5, seen);
    }

    [Fact]
    public void Set_SameState_RaisesNothing()
    {
        _tracker.Set(UseCaseTopics.UseCases, 3, 5, rebuilding: false, caughtUp: false);
        _tracker.Set(UseCaseTopics.UseCases, 3, 5, rebuilding: false, caughtUp: false);
        _tracker.Set(UseCaseTopics.UseCases, null, null, rebuilding: false, caughtUp: false);

        Assert.Equal(1, _changes);
    }

    [Fact]
    public void SetError_RaisesChanged_OnlyWhenTheErrorChanges()
    {
        _tracker.SetError(null);
        _tracker.SetError("broker down");
        _tracker.SetError("broker down");
        _tracker.SetError(null);

        Assert.Equal(2, _changes);
    }

    [Fact]
    public void Set_ASubscriberThrows_TheOthersAreToldAndTheReaderGoesOn()
    {
        var told = 0;
        _tracker.Changed += (_, _) => throw new InvalidOperationException("broken subscriber");
        _tracker.Changed += (_, _) => told++;

        _tracker.Set(UseCaseTopics.UseCases, 0, 5, rebuilding: false, caughtUp: false);
        _tracker.SetError("failed");

        Assert.Equal(2, _changes);
        Assert.Equal(2, told);
    }
}
