using FluentValidation;
using HomeChefPro.Application.Abstractions;
using HomeChefPro.Application.Common.Exceptions;
using HomeChefPro.Domain.Catalog.Recipes;
using HomeChefPro.Domain.Common;
using MediatR;

namespace HomeChefPro.Application.Catalog.Recipes.Commands.UpdateYield;

/// <summary>
/// Corrige el rendimiento real de una preparación: cuánto queda listo después
/// de cocinar una tanda. La unidad no cambia, porque los platos que usan esta
/// preparación ya expresan sus cantidades en esa unidad.
/// </summary>
public sealed record UpdateYieldCommand(Guid RecipeId, decimal YieldQuantity) : IRequest;

public sealed class UpdateYieldValidator : AbstractValidator<UpdateYieldCommand>
{
    public UpdateYieldValidator()
    {
        RuleFor(x => x.RecipeId).NotEmpty();
        RuleFor(x => x.YieldQuantity).GreaterThan(0);
    }
}

public sealed class UpdateYieldHandler(IHomeChefProDbContext db, TimeProvider clock)
    : IRequestHandler<UpdateYieldCommand>
{
    public async Task Handle(UpdateYieldCommand request, CancellationToken ct)
    {
        var recipe = await db.Recipes.FindAsync([request.RecipeId], ct).ConfigureAwait(false)
            ?? throw new NotFoundException(nameof(Recipe), request.RecipeId);

        if (!recipe.IsSubRecipe || recipe.YieldUnit is null)
            throw new DomainException("Solo las preparaciones (sub-recetas) tienen rendimiento.");

        recipe.UpdateYield(request.YieldQuantity, recipe.YieldUnit.Value, clock);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
