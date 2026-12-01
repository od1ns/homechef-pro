namespace HomeChefPro.Domain.Catalog.Recipes.Services;

/// <summary>
/// Desglose de costo de una receta.
/// <list type="bullet">
/// <item><b>Plato</b>: <see cref="TotalCostUsd"/> es el costo de un plato
/// (comida + empaque).</item>
/// <item><b>Preparación</b>: <see cref="TotalCostUsd"/> es el costo de comida de
/// una tanda completa; es lo que se reparte entre los platos que la usan a
/// través de <see cref="CostPerYieldUnit"/>. Su empaque queda aparte
/// (<see cref="PackagingCostUsd"/>) y solo cuenta cuando se vende sola.</item>
/// </list>
/// </summary>
public sealed record RecipeCostBreakdown(
    Guid RecipeId,
    string RecipeName,
    bool IsSubRecipe,
    decimal TotalCostUsd,
    decimal? YieldQuantity,
    string? YieldUnit,
    decimal? CostPerYieldUnit,
    IReadOnlyList<CostLine> Lines,
    decimal FoodCostUsd,
    decimal PackagingCostUsd,
    decimal? InputQuantity,
    decimal? YieldPct,
    SaleUnitCost? SaleUnit,
    IReadOnlyList<string> IngredientsWithoutCost);

/// <summary>
/// Costo y margen de UNA unidad de venta: un plato, o una porción de venta de
/// una preparación (por ejemplo 1 kg de salsa en su envase).
/// </summary>
public sealed record SaleUnitCost(
    decimal PortionQuantity,
    string? PortionUnit,
    string PortionLabel,
    decimal FoodCostUsd,
    decimal PackagingCostUsd,
    decimal TotalCostUsd,
    decimal SellingPriceUsd,
    decimal GrossProfitUsd,
    decimal GrossMarginPct);

/// <summary>Un insumo hoja con la cantidad bruta total requerida.</summary>
public sealed record IngredientRequirement(
    Guid IngredientId,
    string IngredientName,
    string UseUnit,
    bool IsPackaging,
    decimal Quantity,
    decimal UnitCostUsd,
    decimal CostUsd,
    decimal CurrentStock);
