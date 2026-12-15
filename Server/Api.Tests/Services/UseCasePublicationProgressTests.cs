// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Shouldly;
using Gaeco.UseCase.Api.DTOs;
using Gaeco.UseCase.Api.Services.Publishing;

namespace Gaeco.UseCase.Api.Tests.Services;

public class UseCasePublicationProgressTests
{
    private readonly UseCasePublicationProgress _progress = new();
    private readonly Guid _useCase = Guid.NewGuid();

    [Fact]
    public void EveryChangeOfTheStream_RaisesChanged_AfterIt()
    {
        var seen = new List<PublicationProgressDto>();
        _progress.Changed += (_, _) => seen.Add(_progress.Current);

        _progress.ChangesKnown(2);
        _progress.Sent(_useCase);
        _progress.Failed();
        _progress.Succeeded();
        _progress.ReadingBack(end: 4);
        _progress.Read(0);
        _progress.ReadBackEnded();

        seen.Count.ShouldBe(7);
        seen[0].Pending.ShouldBe(2);
        seen[1].Applied.ShouldBe(1);
        seen[2].Retrying.ShouldBeTrue();
        seen[3].Retrying.ShouldBeFalse();
        seen[5].ShouldBe(new PublicationProgressDto("useCases", 3, 1, null, Retrying: false, Rereading: true));
        seen[6].Rereading.ShouldBeFalse();
    }

    [Fact]
    public void Sending_CountsDownThePendingAndStartsOverOnceEverythingWasPublished()
    {
        _progress.ChangesKnown(2);
        _progress.Sent(_useCase);
        _progress.Current.ShouldBe(new PublicationProgressDto("useCases", 1, 1, _useCase.ToString(), Retrying: false, Rereading: false));

        _progress.Sent(_useCase);
        _progress.Succeeded();
        // A cycle without changes keeps the size of the last one.
        _progress.ChangesKnown(0);
        (_progress.Current.Pending, _progress.Current.Applied).ShouldBe((0L, 2L));

        _progress.ChangesKnown(1);
        (_progress.Current.Pending, _progress.Current.Applied).ShouldBe((1L, 0L));
    }

    [Fact]
    public void Failed_KeepsWhatIsLeftAndRetriesUntilACycleSucceeds()
    {
        _progress.ChangesKnown(3);
        _progress.Sent(_useCase);
        _progress.Failed();
        (_progress.Current.Pending, _progress.Current.Retrying).ShouldBe((2L, true));

        // The next cycle finds the same changes left; the count goes on.
        _progress.ChangesKnown(2);
        _progress.Sent(_useCase);
        _progress.Sent(_useCase);
        _progress.Succeeded();
        _progress.Current.ShouldBe(new PublicationProgressDto("useCases", 0, 3, _useCase.ToString(), Retrying: false, Rereading: false));
    }

    [Fact]
    public void ReadingBack_ReportsTheMessagesReadInsteadOfTheSending()
    {
        _progress.ChangesKnown(1);
        _progress.Sent(_useCase);

        _progress.ReadingBack(end: 4);
        _progress.Read(0);
        _progress.Current.ShouldBe(new PublicationProgressDto("useCases", 3, 1, null, Retrying: false, Rereading: true));

        _progress.ReadBackEnded();
        _progress.Current.ShouldBe(new PublicationProgressDto("useCases", 0, 1, _useCase.ToString(), Retrying: false, Rereading: false));
    }
}
