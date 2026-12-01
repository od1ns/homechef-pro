using FluentValidation;
using HomeChefPro.Application.Abstractions;
using HomeChefPro.Domain.Catalog.Recipes;
using HomeChefPro.Domain.Common;
using MediatR;

namespace HomeChefPro.Application.Catalog.Recipes.Commands.CreateSubRecipe;

public sealed record CreateSubRecipeCommand(
    string Name,
    decimal YieldQuantity,
    string YieldUnit,
    int PrepTimeMinutes = 0,
    string? Description = null,
    string? Category = null,
    decimal? SellingPriceUsd = null,
    decimal? SalePortionQuantity = null) : IRequest<Guid>;

public sealed class CreateSubRecipeValidator : AbstractValidator<CreateSubRecipeCommand>
{
    public CreateSubRecipeValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.YieldQuantity).GreaterThan(0);
        RuleFor(x => x.YieldUnit).NotEmpty()
            .Must(u => EnumDbMap<YieldUnit>.TryFromDb(u, out _))
            .WithMessage("YieldUnit must be 'g', 'ml', 'portion' or 'unit'.");
        RuleFor(x => x.PrepTimeMinutes).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Description).MaximumLength(4000);
        RuleFor(x => x.Category).MaximumLength(60);
        RuleFor(x => x)
            .Must(x => (x.SellingPriceUsd is null) == (x.SalePortionQuantity is null))
            .WithMessage("El precio y la porción de venta van juntos: indica ambos o ninguno.");
        RuleFor(x => x.SellingPriceUsd).GreaterThan(0).When(x => x.SellingPriceUsd is not null);
        RuleFor(x => x.SalePortionQuantity).GreaterThan(0).When(x => x.SalePortionQuantity is not null);
    }
}

public sealed class CreateSubRecipeHandler(IHomeChefProDbContext db, TimeProvider clock)
    : IRequestHandler<CreateSubRecipeCommand, Guid>
{
    public async Task<Guid> Handle(CreateSubRecipeCommand request, CancellationToken ct)
    {
        var recipe = Recipe.CreateSubRecipe(
            name: request.Name,
            yieldQuantity: request.YieldQuantity,
            yieldUnit: EnumDbMap<YieldUnit>.FromDb(request.YieldUnit),
            prepTimeMinutes: request.PrepTimeMinutes,
            description: request.Description,
            category: request.Category,
            clock: clock);

        if (request.SellingPriceUsd is { } price && request.SalePortionQuantity is { } portion)
            recipe.SetSaleTerms(price, portion, clock);

        db.Recipes.Add(recipe);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return recipe.Id;
    }
}
