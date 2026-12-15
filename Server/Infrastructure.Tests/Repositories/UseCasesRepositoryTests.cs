// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Bogus;
using Shouldly;
using Microsoft.EntityFrameworkCore;
using Gaeco.UseCase.Infrastructure.Repositories;

namespace Gaeco.UseCase.Infrastructure.Tests.Repositories;

// Inside the namespace: otherwise the namespace Gaeco.UseCase hides the type UseCase.
using Gaeco.UseCase.Domain.Models;

public class UseCasesRepositoryTests : IDisposable
{
    private static Faker<UseCase> FakerUseCase => new Faker<UseCase>()
        .CustomInstantiator(f => new UseCase(
            f.Random.Guid(),
            f.Commerce.ProductName(),
            f.Lorem.Sentence(5)));

    private readonly UseCaseDbContext _context;
    private readonly UseCasesRepository _repo;

    public UseCasesRepositoryTests()
    {
        var options = new DbContextOptionsBuilder<UseCaseDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        _context = new UseCaseDbContext(options);
        _repo = new UseCasesRepository(_context);
    }

    [Fact]
    public async Task When_CreatingUseCase_Then_UseCasePersisted()
    {
        var useCase = FakerUseCase.Generate();

        var created = await _repo.CreateUseCaseAsync(useCase);

        created.ShouldNotBeNull();
        (await _context.UseCases.CountAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
    }

    [Fact]
    public async Task When_UpdatingExistingUseCase_Then_UseCaseUpdated()
    {
        var original = FakerUseCase.Generate();
        await _repo.CreateUseCaseAsync(original);

        original.Name = "Updated Name";
        original.Description = "Updated Description";

        var updated = await _repo.UpdateUseCaseAsync(original);

        updated.Name.ShouldBe("Updated Name");
        updated.Description.ShouldBe("Updated Description");
        (await _context.UseCases.SingleAsync(TestContext.Current.CancellationToken)).Name.ShouldBe("Updated Name");
    }

    [Fact]
    public async Task When_UpdatingExistingUseCase_Then_WhenAndByWhomItChangedAreTakenOver_AndItsCreationKept()
    {
        var created = new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);
        var changed = created.AddDays(3);
        var original = FakerUseCase.Generate();
        original.CreatedAt = created;
        original.CreatedBy = "Eva Example";
        original.UpdatedAt = created;
        original.UpdatedBy = "Eva Example";
        await _repo.CreateUseCaseAsync(original);

        var updated = await _repo.UpdateUseCaseAsync(
            new UseCase(original.Id, "Renamed", string.Empty) { UpdatedAt = changed, UpdatedBy = "Max Sample" });

        updated.Description.ShouldBe(string.Empty);
        updated.CreatedAt.ShouldBe(created);
        updated.CreatedBy.ShouldBe("Eva Example");
        updated.UpdatedAt.ShouldBe(changed);
        updated.UpdatedBy.ShouldBe("Max Sample");
    }

    [Fact]
    public async Task When_DeletingExistingUseCase_Then_UseCaseRemoved()
    {
        var uc = FakerUseCase.Generate();
        await _repo.CreateUseCaseAsync(uc);

        var deleted = await _repo.DeleteUseCaseAsync(uc.Id);

        deleted.Id.ShouldBe(uc.Id);
        (await _context.UseCases.AnyAsync(TestContext.Current.CancellationToken)).ShouldBeFalse();
    }

    [Fact]
    public async Task When_GettingAllUseCases_Then_ReturnsAllPersisted()
    {
        var list = FakerUseCase.Generate(3);
        foreach (var uc in list)
        {
            await _repo.CreateUseCaseAsync(uc);
        }

        var all = (await _repo.GetAllUseCasesAsync()).ToList();
        all.Count.ShouldBe(3);
        all.Select(a => a.Id).ShouldBe(list.Select(l => l.Id), ignoreOrder: true);
    }

    [Fact]
    public async Task When_GettingNonExistingUseCase_Then_ThrowsOperationCanceledException()
    {
        var act = async () => await _repo.GetUseCaseAsync(Guid.NewGuid());

        // An OperationCanceledException thrown from an async method cancels the task; Shouldly's
        // ThrowAsync then reports a new TaskCanceledException, xUnit's Assert keeps the original one.
        var ex = await Assert.ThrowsAsync<OperationCanceledException>(act);
        ex.Message.ShouldBe("Use case not found");
    }

    public void Dispose()
    {
        _context.Dispose();
    }
}
