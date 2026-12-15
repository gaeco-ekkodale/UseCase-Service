// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Microsoft.EntityFrameworkCore;
using Gaeco.UseCase.Domain.Repositories;

namespace Gaeco.UseCase.Infrastructure.Repositories;

// Inside the namespace: otherwise the namespace Gaeco.UseCase hides the type UseCase.
using Gaeco.UseCase.Domain.Models;

/// <summary>
/// Implementation of the use-cases repository using Entity Framework Core.
/// </summary>
public class UseCasesRepository : IUseCasesRepository
{
    private readonly UseCaseDbContext _context;

    public UseCasesRepository(UseCaseDbContext context)
    {
        _context = context;
    }

    /// <inheritdoc />
    public async Task<IEnumerable<UseCase>> GetAllUseCasesAsync()
    {
        var useCases = await _context.UseCases.ToListAsync();

        return useCases;
    }

    /// <inheritdoc />
    public async Task<UseCase> GetUseCaseAsync(Guid id)
    {
        var useCase = await _context.UseCases
            .SingleOrDefaultAsync(u => u.Id == id);

        if (useCase == null)
            throw new OperationCanceledException("Use case not found");

        return useCase;
    }

    /// <inheritdoc />
    public async Task<UseCase> CreateUseCaseAsync(UseCase newUseCase)
    {
        var addedUseCase = await _context.UseCases.AddAsync(newUseCase);
        await _context.SaveChangesAsync();
        return addedUseCase.Entity;
    }

    /// <inheritdoc />
    public async Task<UseCase> UpdateUseCaseAsync(UseCase newUseCase)
    {
        var useCase = await _context.UseCases
            .SingleOrDefaultAsync(u => u.Id == newUseCase.Id);

        if (useCase == null)
            throw new OperationCanceledException("Use case not found");

        useCase.Name = newUseCase.Name;
        useCase.Description = newUseCase.Description;
        useCase.UpdatedAt = newUseCase.UpdatedAt;
        useCase.UpdatedBy = newUseCase.UpdatedBy;
        await _context.SaveChangesAsync();

        return useCase;
    }

    /// <inheritdoc />
    public async Task<UseCase> DeleteUseCaseAsync(Guid id)
    {
        var useCase = await _context.UseCases
            .FirstOrDefaultAsync(u => u.Id == id);

        if (useCase == null)
            throw new OperationCanceledException("Use case not found");

        var removedUseCase = _context.UseCases.Remove(useCase);
        await _context.SaveChangesAsync();
        return removedUseCase.Entity;
    }
}
