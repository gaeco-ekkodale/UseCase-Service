// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

namespace Gaeco.UseCase.Api.DTOs;

/// <summary>
/// How far the service is with publishing one stream of events, as sent over the progress hub.
/// The fields carry the names the consumers of the platform send, so that clients handle both alike.
/// </summary>
/// <param name="Source">The stream: <c>useCases</c>, the Gaeco.UseCase.Contracts topic.</param>
/// <param name="Pending">
/// Events not sent yet; 0 when everything is published. While <paramref name="Rereading"/>, the
/// messages of the topic not read back yet.
/// </param>
/// <param name="Applied">
/// Messages committed since everything was last published, the size of the last cycle once
/// it is. While <paramref name="Rereading"/>, the messages read back so far.
/// </param>
/// <param name="SubjectId">The use case sent or deleted last, or <c>null</c>.</param>
/// <param name="Retrying">True while publishing keeps failing and is retried every cycle.</param>
/// <param name="Rereading">
/// True while the service reads its topic back, because the topic disagrees with what the service
/// recorded of it or nothing is recorded yet.
/// </param>
public sealed record PublicationProgressDto(
    string Source, long Pending, long Applied, string? SubjectId, bool Retrying, bool Rereading);
