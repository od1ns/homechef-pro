using HomeChefPro.Domain.Common;

namespace HomeChefPro.Domain.Catalog.Recipes;

public sealed class RecipeComponent : Entity<Guid>
{
    /// <summary>
    /// Pasada C / Fase 1C-A: tenant root. Default <c>Guid.Empty</c> (sentinel)
    /// hace que EF omita la columna en INSERT y la SQL DEFAULT inserte el
    /// piloto. Fase 2 reemplazara la sentinel por _currentChef.Id.
    /// </summary>
    public Guid ChefId { get; private set; }

    public Guid ParentRecipeId { get; private set; }
    public Guid? IngredientId { get; private set; }
    public Guid? SubRecipeId { get; private set; }
    /// <summary>
    /// Cantidad NETA: lo que realmente entra a la preparación, en la unidad de uso
    /// del insumo o en la unidad de rendimiento de la sub-receta.
    /// </summary>
    public decimal Quantity { get; private set; }

    /// <summary>
    /// Porcentaje que se pierde al limpiar, pelar o cocinar este componente
    /// (0 = sin merma). Debe ser menor que 100.
    /// </summary>
    public decimal WastePct { get; private set; }

    /// <summary>
    /// Cantidad BRUTA que hay que sacar del inventario para obtener
    /// <see cref="Quantity"/>: neta / (1 - merma/100). Es la que se costea.
    /// </summary>
    public decimal GrossQuantity => ToGross(Quantity, WastePct);

    public string? Notes { get; private set; }
    public int DisplayOrder { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public bool IsIngredient => IngredientId is not null;
    public bool IsSubRecipe => SubRecipeId is not null;

    private RecipeComponent() { }

    private RecipeComponent(
        Guid id,
        Guid parentRecipeId,
        Guid? ingredientId,
        Guid? subRecipeId,
        decimal quantity,
        decimal wastePct,
        string? notes,
        int displayOrder,
        DateTimeOffset now)
    {
        WastePct = wastePct;
        Id = id;
        ParentRecipeId = parentRecipeId;
        IngredientId = ingredientId;
        SubRecipeId = subRecipeId;
        Quantity = quantity;
        Notes = notes;
        DisplayOrder = displayOrder;
        CreatedAt = now;
    }

    public static RecipeComponent ForIngredient(
        Guid parentRecipeId,
        Guid ingredientId,
        decimal quantity,
        string? notes,
        int displayOrder,
        TimeProvider? clock,
        Guid? id,
        decimal wastePct = 0m)
    {
        ValidateQuantity(quantity);
        ValidateWaste(wastePct);
        ValidateNotes(notes);
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        return new RecipeComponent(
            id ?? Guid.NewGuid(),
            parentRecipeId,
            ingredientId: ingredientId,
            subRecipeId: null,
            quantity: quantity,
            wastePct: wastePct,
            notes: string.IsNullOrWhiteSpace(notes) ? null : notes!.Trim(),
            displayOrder: displayOrder,
            now: now);
    }

    public static RecipeComponent ForSubRecipe(
        Guid parentRecipeId,
        Guid subRecipeId,
        decimal quantity,
        string? notes,
        int displayOrder,
        TimeProvider? clock,
        Guid? id,
        decimal wastePct = 0m)
    {
        ValidateQuantity(quantity);
        ValidateWaste(wastePct);
        ValidateNotes(notes);
        if (parentRecipeId == subRecipeId)
            throw new DomainException("A recipe component cannot reference its own recipe.");
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        return new RecipeComponent(
            id ?? Guid.NewGuid(),
            parentRecipeId,
            ingredientId: null,
            subRecipeId: subRecipeId,
            quantity: quantity,
            wastePct: wastePct,
            notes: string.IsNullOrWhiteSpace(notes) ? null : notes!.Trim(),
            displayOrder: displayOrder,
            now: now);
    }

    public void UpdateQuantity(decimal quantity)
    {
        ValidateQuantity(quantity);
        Quantity = quantity;
    }

    public void UpdateWaste(decimal wastePct)
    {
        ValidateWaste(wastePct);
        WastePct = wastePct;
    }

    public void UpdateNotes(string? notes)
    {
        ValidateNotes(notes);
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes!.Trim();
    }

    public void SetDisplayOrder(int order) => DisplayOrder = order;

    private static void ValidateQuantity(decimal quantity)
    {
        if (quantity <= 0)
            throw new DomainException("Component quantity must be positive.");
    }

    public static decimal ToGross(decimal netQuantity, decimal wastePct) =>
        wastePct <= 0m ? netQuantity : netQuantity / (1m - wastePct / 100m);

    private static void ValidateWaste(decimal wastePct)
    {
        if (wastePct < 0m || wastePct >= 100m)
            throw new DomainException("Component waste percentage must be between 0 and 99.99.");
    }

    private static void ValidateNotes(string? notes)
    {
        if (notes is not null && notes.Length > 200)
            throw new DomainException("Component notes must be at most 200 characters.");
    }
}
