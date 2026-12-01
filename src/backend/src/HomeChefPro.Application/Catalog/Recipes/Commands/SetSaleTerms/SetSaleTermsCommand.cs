using FluentValidation;
using HomeChefPro.Application.Abstractions;
using HomeChefPro.Application.Common.Exceptions;
using HomeChefPro.Domain.Catalog.Recipes;
using MediatR;

namespace HomeChefPro.Application.Catalog.Recipes.Commands.SetSaleTerms;

/// <summary>
/// Pone a la venta una preparación (precio + porción de venta en su unidad de
/// rendimiento) o la retira de la venta si ambos valores llegan vacíos.
/// Ejemplo: salsa con rendimiento en gramos, precio 6.00 y porción 1000 =>
/// se vende a 6.00 USD el kilo.
/// </summary>
public sealed record SetSaleTermsCommand(
    Guid RecipeId,
    decimal? SellingPriceUsd,
    decimal? SalePortionQuantity) : IRequest;

public sealed class SetSaleTermsValidator : AbstractValidator<SetSaleTermsCommand>
{
    public SetSaleTermsValidator()
    {
        RuleFor(x => x.RecipeId).NotEmpty();
        RuleFor(x => x)
            .Must(x => (x.SellingPriceUsd is null) == (x.SalePortionQuantity is null))
            .WithMessage("El precio y la porción de venta van juntos: indica ambos o ninguno.");
        RuleFor(x => x.SellingPriceUsd).GreaterThan(0).When(x => x.SellingPriceUsd is not null);
        RuleFor(x => x.SalePortionQuantity).GreaterThan(0).When(x => x.SalePortionQuantity is not null);
    }
}

public sealed class SetSaleTermsHandler(IHomeChefProDbContext db, TimeProvider clock)
    : IRequestHandler<SetSaleTermsCommand>
{
    public async Task Handle(SetSaleTermsCommand request, CancellationToken ct)
    {
        var recipe = await db.Recipes.FindAsync([request.RecipeId], ct).ConfigureAwait(false)
            ?? throw new NotFoundException(nameof(Recipe), request.RecipeId);

        if (request.SellingPriceUsd is { } price && request.SalePortionQuantity is { } portion)
            recipe.SetSaleTerms(price, portion, clock);
        else
            recipe.ClearSaleTerms(clock);

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
