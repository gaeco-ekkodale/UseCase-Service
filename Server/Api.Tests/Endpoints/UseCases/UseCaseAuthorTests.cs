// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.Security.Claims;
using Shouldly;
using Gaeco.UseCase.Api.Endpoints.UseCases;

namespace Gaeco.UseCase.Api.Tests.Endpoints.UseCases;

public class UseCaseAuthorTests
{
    private static ClaimsPrincipal With(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), "test"));

    [Fact]
    public void When_TheTokenHasAName_Then_ItIsTheAuthor() =>
        UseCaseAuthor.Of(With(("preferred_username", "eva"), ("name", "Eva Example"))).ShouldBe("Eva Example");

    [Fact]
    public void When_TheTokenHasOnlyAUserName_Then_ItIsTheAuthor() =>
        UseCaseAuthor.Of(With(("preferred_username", "eva"))).ShouldBe("eva");

    [Fact]
    public void When_ThereIsNoToken_Then_ThereIsNoAuthor() =>
        UseCaseAuthor.Of(new ClaimsPrincipal(new ClaimsIdentity())).ShouldBeNull();

    [Fact]
    public void When_TheNameIsTooLong_Then_ItIsCut() =>
        UseCaseAuthor.Of(With(("name", new string('a', 300)))).ShouldNotBeNull().Length.ShouldBe(UseCaseAuthor.MaxLength);
}
