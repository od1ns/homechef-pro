using HomeChefPro.Application.Abstractions;
using HomeChefPro.Application.Common.Exceptions;
using HomeChefPro.Domain.Catalog.Recipes;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HomeChefPro.Application.Catalog.Recipes.Commands.RemoveComponent;

public sealed record RemoveComponentCommand(Guid RecipeId, Guid ComponentId) : IRequest;

public sealed class RemoveComponentHandler(IHomeChefProDbContext db)
    : IRequestHandler<RemoveComponentCommand>
{
    public async Task Handle(RemoveComponentCommand request, CancellationToken ct)
    {
        var component = await db.RecipeComponents
            .FirstOrDefaultAsync(c => c.Id == request.ComponentId
                                   && c.ParentRecipeId == request.RecipeId, ct)
            .ConfigureAwait(false)
            ?? throw new NotFoundException(nameof(RecipeComponent), request.ComponentId);

        db.RecipeComponents.Remove(component);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
