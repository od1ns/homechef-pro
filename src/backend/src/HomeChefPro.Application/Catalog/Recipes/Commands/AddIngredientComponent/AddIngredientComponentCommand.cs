using FluentValidation;
using HomeChefPro.Application.Abstractions;
using HomeChefPro.Application.Common.Exceptions;
using HomeChefPro.Domain.Catalog.Ingredients;
using HomeChefPro.Domain.Catalog.Recipes;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HomeChefPro.Application.Catalog.Recipes.Commands.AddIngredientComponent;

public sealed record AddIngredientComponentCommand(
    Guid RecipeId,
    Guid IngredientId,
    decimal Quantity,
    string? Notes = null,
    int DisplayOrder = 0,
    decimal WastePct = 0m) : IRequest<Guid>;

public sealed class AddIngredientComponentValidator : AbstractValidator<AddIngredientComponentCommand>
{
    public AddIngredientComponentValidator()
    {
        RuleFor(x => x.RecipeId).NotEmpty();
        RuleFor(x => x.IngredientId).NotEmpty();
        RuleFor(x => x.Quantity).GreaterThan(0);
        RuleFor(x => x.WastePct).GreaterThanOrEqualTo(0).LessThan(100);
        RuleFor(x => x.Notes).MaximumLength(200);
    }
}

public sealed class AddIngredientComponentHandler(
    IHomeChefProDbContext db,
    TimeProvider clock)
    : IRequestHandler<AddIngredientComponentCommand, Guid>
{
    public async Task<Guid> Handle(AddIngredientComponentCommand request, CancellationToken ct)
    {
        var recipe = await db.Recipes
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == request.RecipeId, ct)
            .ConfigureAwait(false)
            ?? throw new NotFoundException(nameof(Recipe), request.RecipeId);

        var ingredient = await db.Ingredients
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == request.IngredientId, ct)
            .ConfigureAwait(false)
            ?? throw new NotFoundException(nameof(Ingredient), request.IngredientId);

        // El empaque de una preparación se cuenta por unidad de venta, así que
        // solo tiene sentido si la preparación está a la venta.
        if (ingredient.IsPackaging && recipe.IsSubRecipe && !recipe.IsSellable)
            throw new HomeChefPro.Domain.Common.DomainException(
                $"'{recipe.Name}' no está a la venta. Define primero su precio y su porción de venta " +
                "para poder agregarle empaque.");

        var dup = await db.RecipeComponents
            .AsNoTracking()
            .AnyAsync(c => c.ParentRecipeId == request.RecipeId
                        && c.IngredientId == request.IngredientId, ct)
            .ConfigureAwait(false);
        if (dup)
            throw new HomeChefPro.Domain.Common.DomainException(
                $"Recipe already contains ingredient {request.IngredientId}.");

        var component = RecipeComponent.ForIngredient(
            parentRecipeId: request.RecipeId,
            ingredientId: request.IngredientId,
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
