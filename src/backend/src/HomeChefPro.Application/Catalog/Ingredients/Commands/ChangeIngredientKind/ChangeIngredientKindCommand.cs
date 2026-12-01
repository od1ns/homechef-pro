using FluentValidation;
using HomeChefPro.Application.Abstractions;
using HomeChefPro.Application.Common.Exceptions;
using HomeChefPro.Domain.Catalog.Ingredients;
using HomeChefPro.Domain.Common;
using MediatR;

namespace HomeChefPro.Application.Catalog.Ingredients.Commands.ChangeIngredientKind;

/// <summary>Marca un insumo como comida ('food') o empaque ('packaging').</summary>
public sealed record ChangeIngredientKindCommand(Guid IngredientId, string Kind) : IRequest;

public sealed class ChangeIngredientKindValidator : AbstractValidator<ChangeIngredientKindCommand>
{
    public ChangeIngredientKindValidator()
    {
        RuleFor(x => x.IngredientId).NotEmpty();
        RuleFor(x => x.Kind).NotEmpty()
            .Must(k => EnumDbMap<IngredientKind>.TryFromDb(k, out _))
            .WithMessage("Kind must be 'food' or 'packaging'.");
    }
}

public sealed class ChangeIngredientKindHandler(IHomeChefProDbContext db, TimeProvider clock)
    : IRequestHandler<ChangeIngredientKindCommand>
{
    public async Task Handle(ChangeIngredientKindCommand request, CancellationToken ct)
    {
        var ingredient = await db.Ingredients.FindAsync([request.IngredientId], ct).ConfigureAwait(false)
            ?? throw new NotFoundException(nameof(Ingredient), request.IngredientId);

        ingredient.ChangeKind(EnumDbMap<IngredientKind>.FromDb(request.Kind), clock);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
