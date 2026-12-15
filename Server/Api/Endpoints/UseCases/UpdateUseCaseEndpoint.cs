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
using Gaeco.UseCase.Api.Services.Publishing;
using Gaeco.UseCase.Domain.Repositories;

namespace Gaeco.UseCase.Api.Endpoints.UseCases;

// Inside the namespace: otherwise the namespace Gaeco.UseCase hides the type UseCase.
using Gaeco.UseCase.Domain.Models;

/// <summary>
/// Represents the request for updating an existing use case.
/// </summary>
public class UpdateUseCaseRequest
{
    /// <summary>
    /// Gets or sets the unique identifier of the use case to be updated.
    /// </summary>
    public string Id { get; set; } = default!;

    /// <summary>
    /// Gets or sets the new name of the use case.
    /// </summary>
    public string Name { get; set; } = default!;

    /// <summary>
    /// Gets or sets the new description of the use case; optional.
    /// </summary>
    public string? Description { get; set; }
}

/// <summary>
/// Represents the API endpoint for updating an existing use case.
/// </summary>
public class UpdateUseCaseEndpoint : Endpoint<UpdateUseCaseRequest>
{
    private readonly IUseCasesRepository _repo;
    private readonly UseCasePublicationSignal _publication;
    private readonly ILogger<UpdateUseCaseEndpoint> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="UpdateUseCaseEndpoint"/> class.
    /// </summary>
    /// <param name="repo">The repository for accessing use case data.</param>
    /// <param name="publication">Wakes the publication of the use cases up after a change.</param>
    /// <param name="logger">The logger for logging information and errors.</param>
    public UpdateUseCaseEndpoint(IUseCasesRepository repo, UseCasePublicationSignal publication, ILogger<UpdateUseCaseEndpoint> logger)
    {
        _repo = repo;
        _publication = publication;
        _logger = logger;
    }

    /// <summary>
    /// Configures the endpoint's properties, including the route, summary, and response descriptions.
    /// </summary>
    public override void Configure()
    {
        Put("usecases/{id}");
        Policies(AdminPolicy.Name);
        Summary(s =>
        {
            s.Summary = "Update use case";
            s.Description = "Updates an existing use case. Requires the role admin of the PlatformConfig client (Keycloak:AdminRole of Keycloak:AdminClientId).";
        });
        // The handler sends 200 without a body; FastEndpoints 8 would document 204 by default.
        Description(d => d
            .ClearDefaultProduces(204)
            .Produces(200)
            .Produces(404)
            .ProducesProblemFE(400)
            .ProducesProblemFE(409));
    }

    /// <summary>
    /// Handles the asynchronous request to update a use case.
    /// </summary>
    /// <param name="req">The request object containing the updated use case data.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    public override async Task HandleAsync(UpdateUseCaseRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Name))
        {
            AddError(r => r.Name, "Name is required");
            await Send.ErrorsAsync(cancellation: ct);
            return;
        }

        // An id that is no GUID names no use case.
        if (!Guid.TryParse(req.Id, out var id))
        {
            await Send.NotFoundAsync(ct);
            return;
        }

        var name = req.Name.Trim();
        if (await UseCaseNames.IsTakenAsync(_repo, name, except: id))
        {
            AddError(r => r.Name, "A use case with this name exists already");
            await Send.ErrorsAsync(StatusCodes.Status409Conflict, ct);
            return;
        }

        try
        {
            var entity = new UseCase(id, name, req.Description?.Trim() ?? string.Empty)
            {
                UpdatedAt = DateTimeOffset.UtcNow,
                UpdatedBy = UseCaseAuthor.Of(User),
            };
            await _repo.UpdateUseCaseAsync(entity);
            _publication.Notify();
            await Send.OkAsync(ct);
        }
        catch (OperationCanceledException)
        {
            await Send.NotFoundAsync(ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to update use case {Id}", req.Id);
            ThrowError("Update failed");
        }
    }
}
