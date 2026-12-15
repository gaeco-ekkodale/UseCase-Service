// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using FastEndpoints;
using Gaeco.UseCase.Api.Authorization;
using Gaeco.UseCase.Api.DTOs;
using Gaeco.UseCase.Api.Services.Publishing;
using Gaeco.UseCase.Domain.Repositories;

namespace Gaeco.UseCase.Api.Endpoints.UseCases;

// Inside the namespace: otherwise the namespace Gaeco.UseCase hides the type UseCase.
using Gaeco.UseCase.Domain.Models;

/// <summary>
/// Represents the request data for creating a new use case.
/// </summary>
public class CreateUseCaseRequest
{
    /// <summary>
    /// Gets or sets the name for the new use case.
    /// </summary>
    public string Name { get; set; } = default!;

    /// <summary>
    /// Gets or sets the description for the new use case; optional.
    /// </summary>
    public string? Description { get; set; }
}

/// <summary>
/// An endpoint for creating a new use case.
/// </summary>
public class CreateUseCaseEndpoint : Endpoint<CreateUseCaseRequest, UseCaseDto>
{
    private readonly IUseCasesRepository _repo;
    private readonly UseCasePublicationSignal _publication;
    private readonly ILogger<CreateUseCaseEndpoint> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="CreateUseCaseEndpoint"/> class.
    /// </summary>
    /// <param name="repo">The use case repository.</param>
    /// <param name="publication">Wakes the publication of the use cases up after a change.</param>
    /// <param name="logger">The logger instance.</param>
    public CreateUseCaseEndpoint(IUseCasesRepository repo, UseCasePublicationSignal publication, ILogger<CreateUseCaseEndpoint> logger)
    {
        _repo = repo;
        _publication = publication;
        _logger = logger;
    }

    /// <summary>
    /// Configures the endpoint's properties, like its route and summary.
    /// </summary>
    public override void Configure()
    {
        Post("usecases");
        Policies(AdminPolicy.Name);
        Summary(s =>
        {
            s.Summary = "Create a new use case";
            s.Description = "Creates a new use case and returns its data. Requires the role admin of the PlatformConfig client (Keycloak:AdminRole of Keycloak:AdminClientId).";
        });
        Description(d => d.ProducesProblemFE(409));
    }

    /// <summary>
    /// Handles the HTTP request to create a new use case.
    /// </summary>
    /// <param name="req">The request object containing the use case data.</param>
    /// <param name="ct">A cancellation token.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    public override async Task HandleAsync(CreateUseCaseRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Name))
        {
            AddError(r => r.Name, "Name is required");
            await Send.ErrorsAsync(cancellation: ct);
            return;
        }

        var name = req.Name.Trim();
        if (await UseCaseNames.IsTakenAsync(_repo, name))
        {
            AddError(r => r.Name, "A use case with this name exists already");
            await Send.ErrorsAsync(StatusCodes.Status409Conflict, ct);
            return;
        }

        try
        {
            var now = DateTimeOffset.UtcNow;
            var author = UseCaseAuthor.Of(User);
            var entity = new UseCase(Guid.NewGuid(), name, req.Description?.Trim() ?? string.Empty)
            {
                CreatedAt = now,
                CreatedBy = author,
                UpdatedAt = now,
                UpdatedBy = author,
            };
            var created = await _repo.CreateUseCaseAsync(entity);
            _publication.Notify();
            var dto = UseCaseDto.FromDomain(created);
            await Send.OkAsync(dto, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create use case");
            ThrowError("Creation failed");
        }
    }
}
