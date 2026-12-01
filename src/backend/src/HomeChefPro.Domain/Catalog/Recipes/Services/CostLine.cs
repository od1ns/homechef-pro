namespace HomeChefPro.Domain.Catalog.Recipes.Services;

/// <summary>
/// Una línea del desglose de costo.
/// <para><c>Quantity</c> es la cantidad neta de la receta; <c>GrossQuantity</c> es la
/// que realmente se consume después de aplicar la merma, y es la que se costea:
/// <c>LineCostUsd = GrossQuantity * UnitCostUsd</c>.</para>
/// </summary>
public abstract record CostLine(
    decimal Quantity,
    decimal WastePct,
    decimal GrossQuantity,
    decimal UnitCostUsd,
    decimal LineCostUsd);

public sealed record IngredientCostLine(
    Guid IngredientId,
    string IngredientName,
    decimal Quantity,
    decimal WastePct,
    decimal GrossQuantity,
    string UseUnit,
    decimal UnitCostUsd,
    decimal LineCostUsd,
    bool IsPackaging,
    bool HasCost) : CostLine(Quantity, WastePct, GrossQuantity, UnitCostUsd, LineCostUsd);

public sealed record SubRecipeCostLine(
    Guid SubRecipeId,
    string SubRecipeName,
    decimal Quantity,
    decimal WastePct,
    decimal GrossQuantity,
    string YieldUnit,
    decimal UnitCostUsd,
    decimal LineCostUsd,
    RecipeCostBreakdown SubBreakdown) : CostLine(Quantity, WastePct, GrossQuantity, UnitCostUsd, LineCostUsd);
