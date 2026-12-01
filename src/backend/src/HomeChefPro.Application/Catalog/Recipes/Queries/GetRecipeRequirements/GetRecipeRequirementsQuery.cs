using FluentValidation;
using HomeChefPro.Application.Abstractions;
using HomeChefPro.Application.Catalog.Recipes.Dtos;
using HomeChefPro.Application.Common.Exceptions;
using HomeChefPro.Domain.Catalog.Recipes;
using HomeChefPro.Domain.Catalog.Recipes.Services;
using HomeChefPro.Domain.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HomeChefPro.Application.Catalog.Recipes.Queries.GetRecipeRequirements;

/// <summary>
/// "¿Cuánto necesito en realidad para obtener X?". Para una preparación,
/// <c>TargetQuantity</c> va en su unidad de rendimiento (1000 = 1 kg ya listo);
/// para un plato es el número de platos. Devuelve los insumos crudos (con
/// merma y a través de todas las sub-recetas), su costo y si alcanza el inventario.
/// </summary>
public sealed record GetRecipeRequirementsQuery(Guid RecipeId, decimal TargetQuantity)
    : IRequest<RecipeRequirementsDto>;

public sealed class GetRecipeRequirementsValidator : AbstractValidator<GetRecipeRequirementsQuery>
{
    public GetRecipeRequirementsValidator()
    {
        RuleFor(x => x.RecipeId).NotEmpty();
        RuleFor(x => x.TargetQuantity).GreaterThan(0).LessThanOrEqualTo(10_000_000);
    }
}

public sealed class GetRecipeRequirementsHandler(IHomeChefProDbContext db)
    : IRequestHandler<GetRecipeRequirementsQuery, RecipeRequirementsDto>
{
    public async Task<RecipeRequirementsDto> Handle(GetRecipeRequirementsQuery request, CancellationToken ct)
    {
        var recipes = await db.Recipes
            .AsNoTracking()
            .Include(r => r.Components)
            .ToListAsync(ct).ConfigureAwait(false);

        var recipe = recipes.FirstOrDefault(r => r.Id == request.RecipeId)
            ?? throw new NotFoundException(nameof(Recipe), request.RecipeId);

        var ingredients = await db.Ingredients
            .AsNoTracking()
            .ToListAsync(ct).ConfigureAwait(false);

        var calculator = new RecipeCostCalculator(ingredients, recipes);
        var lines = calculator.Requirements(request.RecipeId, request.TargetQuantity);
        var total = lines.Sum(l => l.CostUsd);

        return new RecipeRequirementsDto(
            RecipeId: recipe.Id,
            RecipeName: recipe.Name,
            IsSubRecipe: recipe.IsSubRecipe,
            TargetQuantity: request.TargetQuantity,
            TargetUnit: recipe is { IsSubRecipe: true, YieldUnit: { } u }
                ? EnumDbMap<YieldUnit>.ToDb(u)
                : "plato",
            Batches: recipe is { IsSubRecipe: true, YieldQuantity: > 0 }
                ? request.TargetQuantity / recipe.YieldQuantity!.Value
                : request.TargetQuantity,
            TotalCostUsd: total,
            CostPerUnitUsd: total / request.TargetQuantity,
            Lines: lines.Select(l => new RecipeRequirementLineDto(
                IngredientId: l.IngredientId,
                IngredientName: l.IngredientName,
                UseUnit: l.UseUnit,
                IsPackaging: l.IsPackaging,
                Quantity: l.Quantity,
                UnitCostUsd: l.UnitCostUsd,
                CostUsd: l.CostUsd,
                CurrentStock: l.CurrentStock,
                HasEnoughStock: l.CurrentStock >= l.Quantity)).ToArray());
    }
}
