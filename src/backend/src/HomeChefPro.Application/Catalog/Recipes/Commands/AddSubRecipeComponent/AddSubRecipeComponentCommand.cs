using FluentValidation;
using HomeChefPro.Application.Abstractions;
using HomeChefPro.Application.Common.Exceptions;
using HomeChefPro.Domain.Catalog.Recipes;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HomeChefPro.Application.Catalog.Recipes.Commands.AddSubRecipeComponent;

public sealed record AddSubRecipeComponentCommand(
    Guid RecipeId,
    Guid SubRecipeId,
    decimal Quantity,
    string? Notes = null,
    int DisplayOrder = 0,
    decimal WastePct = 0m) : IRequest<Guid>;

public sealed class AddSubRecipeComponentValidator : AbstractValidator<AddSubRecipeComponentCommand>
{
    public AddSubRecipeComponentValidator()
    {
        RuleFor(x => x.RecipeId).NotEmpty();
        RuleFor(x => x.SubRecipeId).NotEmpty()
            .NotEqual(x => x.RecipeId)
            .WithMessage("A recipe cannot contain itself.");
        RuleFor(x => x.Quantity).GreaterThan(0);
        RuleFor(x => x.WastePct).GreaterThanOrEqualTo(0).LessThan(100);
        RuleFor(x => x.Notes).MaximumLength(200);
    }
}

public sealed class AddSubRecipeComponentHandler(
    IHomeChefProDbContext db,
    TimeProvider clock)
    : IRequestHandler<AddSubRecipeComponentCommand, Guid>
{
    public async Task<Guid> Handle(AddSubRecipeComponentCommand request, CancellationToken ct)
    {
        var recipeExists = await db.Recipes
            .AsNoTracking()
            .AnyAsync(r => r.Id == request.RecipeId, ct)
            .ConfigureAwait(false);
        if (!recipeExists)
            throw new NotFoundException(nameof(Recipe), request.RecipeId);

        var sub = await db.Recipes
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == request.SubRecipeId, ct)
            .ConfigureAwait(false)
            ?? throw new NotFoundException(nameof(Recipe), request.SubRecipeId);

        if (!sub.IsSubRecipe)
            throw new HomeChefPro.Domain.Common.DomainException(
                $"'{sub.Name}' es un plato final y no se puede usar como componente. " +
                "Créala como preparación (sub-receta) para poder usarla dentro de otras recetas.");

        // Ciclos: si desde la sub-receta ya se llega a esta receta, agregarla
        // crearía un bucle (A contiene B y B contiene A). La base de datos también
        // lo impide con un trigger, pero aquí devolvemos un mensaje claro.
        var edges = await db.RecipeComponents
            .AsNoTracking()
            .Where(c => c.SubRecipeId != null)
            .Select(c => new { c.ParentRecipeId, SubRecipeId = c.SubRecipeId!.Value })
            .ToListAsync(ct).ConfigureAwait(false);
        var childrenOf = edges.ToLookup(e => e.ParentRecipeId, e => e.SubRecipeId);
        var pending = new Stack<Guid>();
        var seen = new HashSet<Guid>();
        pending.Push(request.SubRecipeId);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current == request.RecipeId)
                throw new HomeChefPro.Domain.Common.DomainException(
                    $"No se puede agregar '{sub.Name}': ya contiene (directa o indirectamente) a esta receta.");
            if (!seen.Add(current)) continue;
            foreach (var child in childrenOf[current]) pending.Push(child);
        }

        var dup = await db.RecipeComponents
            .AsNoTracking()
            .AnyAsync(c => c.ParentRecipeId == request.RecipeId
                        && c.SubRecipeId == request.SubRecipeId, ct)
            .ConfigureAwait(false);
        if (dup)
            throw new HomeChefPro.Domain.Common.DomainException(
                $"Recipe already contains sub-recipe {request.SubRecipeId}.");

        var component = RecipeComponent.ForSubRecipe(
            parentRecipeId: request.RecipeId,
            subRecipeId: request.SubRecipeId,
            quantity: request.Quantity,
            notes: request.Notes,
            displayOrder: request.DisplayOrder,
            clock: clock,
            id: null,
            wastePct: request.WastePct);

        db.RecipeComponents.Add(component);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return component.Id;
    }
}
