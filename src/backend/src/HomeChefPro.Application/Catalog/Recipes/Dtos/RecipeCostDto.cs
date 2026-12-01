namespace HomeChefPro.Application.Catalog.Recipes.Dtos;

/// <summary>
/// Desglose de costo. Plato: <c>TotalCostUsd</c> = costo de un plato (comida +
/// empaque). Preparación: <c>TotalCostUsd</c> = comida de una tanda; su empaque
/// va aparte y solo cuenta en <c>SaleUnit</c>.
/// </summary>
public sealed record RecipeCostDto(
    Guid RecipeId,
    string RecipeName,
    bool IsSubRecipe,
    decimal TotalCostUsd,
    decimal? YieldQuantity,
    string? YieldUnit,
    decimal? CostPerYieldUnit,
    IReadOnlyList<RecipeCostLineDto> Lines,
    decimal FoodCostUsd,
    decimal PackagingCostUsd,
    decimal? InputQuantity,          // suma de lo que entra a la tanda, si es comparable
    decimal? YieldPct,               // rendimiento / entrada * 100
    RecipeSaleUnitCostDto? SaleUnit, // null si no está a la venta
    IReadOnlyList<string> IngredientsWithoutCost);

public sealed record RecipeSaleUnitCostDto(
    decimal PortionQuantity,
    string? PortionUnit,
    string PortionLabel,
    decimal FoodCostUsd,
    decimal PackagingCostUsd,
    decimal TotalCostUsd,
    decimal SellingPriceUsd,
    decimal GrossProfitUsd,
    decimal GrossMarginPct);

public sealed record RecipeCostLineDto(
    string Kind,                      // "ingredient" | "packaging" | "sub_recipe"
    Guid RefId,
    string RefName,
    decimal Quantity,                 // cantidad neta de la receta
    string UnitLabel,                 // use_unit del insumo, yield_unit de la sub-receta
    decimal UnitCostUsd,
    decimal LineCostUsd,
    RecipeCostDto? SubBreakdown,
    decimal WastePct = 0m,
    decimal GrossQuantity = 0m,       // cantidad que realmente se consume (con merma)
    bool HasCost = true);             // false = insumo sin compras registradas (costo 0)

/// <summary>Respuesta a "¿cuánto necesito para producir X?".</summary>
public sealed record RecipeRequirementsDto(
    Guid RecipeId,
    string RecipeName,
    bool IsSubRecipe,
    decimal TargetQuantity,
    string TargetUnit,                // unidad de rendimiento, o "plato"
    decimal Batches,                  // cuántas tandas representa (solo preparaciones)
    decimal TotalCostUsd,
    decimal CostPerUnitUsd,
    IReadOnlyList<RecipeRequirementLineDto> Lines);

public sealed record RecipeRequirementLineDto(
    Guid IngredientId,
    string IngredientName,
    string UseUnit,
    bool IsPackaging,
    decimal Quantity,
    decimal UnitCostUsd,
    decimal CostUsd,
    decimal CurrentStock,
    bool HasEnoughStock);
