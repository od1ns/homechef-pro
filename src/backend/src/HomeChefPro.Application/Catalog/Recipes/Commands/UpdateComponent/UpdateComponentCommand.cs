using FluentValidation;
using HomeChefPro.Application.Abstractions;
using HomeChefPro.Application.Common.Exceptions;
using HomeChefPro.Domain.Catalog.Recipes;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HomeChefPro.Application.Catalog.Recipes.Commands.UpdateComponent;

/// <summary>Cambia la cantidad neta, la merma y las notas de un componente.</summary>
public sealed record UpdateComponentCommand(
    Guid RecipeId,
    Guid ComponentId,
    decimal Quantity,
    decimal WastePct = 0m,
    string? Notes = null) : IRequest;

public sealed class UpdateComponentValidator : AbstractValidator<UpdateComponentCommand>
{
    public UpdateComponentValidator()
    {
        RuleFor(x => x.RecipeId).NotEmpty();
        RuleFor(x => x.ComponentId).NotEmpty();
        RuleFor(x => x.Quantity).GreaterThan(0);
        RuleFor(x => x.WastePct).GreaterThanOrEqualTo(0).LessThan(100);
        RuleFor(x => x.Notes).MaximumLength(200);
    }
}

public sealed class UpdateComponentHandler(IHomeChefProDbContext db)
    : IRequestHandler<UpdateComponentCommand>
{
    public async Task Handle(UpdateComponentCommand request, CancellationToken ct)
    {
        var component = await db.RecipeComponents
            .FirstOrDefaultAsync(c => c.Id == request.ComponentId
                                   && c.ParentRecipeId == request.RecipeId, ct)
            .ConfigureAwait(false)
            ?? throw new NotFoundException(nameof(RecipeComponent), request.ComponentId);

        component.UpdateQuantity(request.Quantity);
        component.UpdateWaste(request.WastePct);
        component.UpdateNotes(request.Notes);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
