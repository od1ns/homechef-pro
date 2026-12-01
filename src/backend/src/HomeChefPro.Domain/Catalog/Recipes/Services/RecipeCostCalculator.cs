using HomeChefPro.Domain.Catalog.Ingredients;
using HomeChefPro.Domain.Common;

namespace HomeChefPro.Domain.Catalog.Recipes.Services;

/// <summary>
/// Calculadora de costos de dominio puro. Recibe en memoria el catálogo de
/// insumos y recetas y resuelve el costo en cascada.
///
/// Reglas (deben coincidir con las vistas SQL de 23_sellable_preparations.sql):
///   bruto(componente)      = cantidad / (1 - merma/100)
///   costo(línea insumo)    = bruto * costo promedio del insumo
///   costo(línea sub-receta)= bruto * (comida de la tanda / rendimiento)
///   tanda(preparación)     = Σ líneas de comida   (su empaque NO entra)
///   plato                  = Σ líneas de comida + Σ líneas de empaque
///   unidad de venta(prep.) = costo por unidad de rendimiento * porción de venta
///                            + Σ líneas de empaque de la preparación
/// </summary>
public sealed class RecipeCostCalculator
{
    private readonly Dictionary<Guid, Ingredient> _ingredients;
    private readonly Dictionary<Guid, Recipe> _recipes;

    public RecipeCostCalculator(
        IEnumerable<Ingredient> ingredients,
        IEnumerable<Recipe> recipes)
    {
        ArgumentNullException.ThrowIfNull(ingredients);
        ArgumentNullException.ThrowIfNull(recipes);
        _ingredients = ingredients.ToDictionary(i => i.Id);
        _recipes = recipes.ToDictionary(r => r.Id);
    }

    public RecipeCostBreakdown Calculate(Guid recipeId)
    {
        var memo = new Dictionary<Guid, RecipeCostBreakdown>();
        var inStack = new HashSet<Guid>();
        var foodWithoutCost = new Dictionary<Guid, HashSet<string>>();
        return Resolve(recipeId, memo, inStack, foodWithoutCost);
    }

    /// <summary>
    /// Costo de una unidad de venta (comida + empaque), o <c>null</c> si la
    /// receta no está a la venta.
    /// </summary>
    public decimal? SaleUnitCostUsd(Guid recipeId) => Calculate(recipeId).SaleUnit?.TotalCostUsd;

    /// <summary>
    /// Insumos hoja (cantidad bruta) para UNA tanda de una preparación o UN plato.
    /// El empaque de una preparación no forma parte de su tanda.
    /// </summary>
    public IReadOnlyDictionary<Guid, decimal> FlattenIngredients(Guid recipeId)
    {
        var acc = new Dictionary<Guid, decimal>();
        var inStack = new HashSet<Guid>();
        AccumulateIngredients(recipeId, multiplier: 1m, acc, inStack);
        return acc;
    }

    /// <summary>
    /// Insumos hoja (cantidad bruta) para UNA unidad de venta: un plato, o una
    /// porción de venta de una preparación incluyendo su empaque. Para una
    /// preparación que no está a la venta devuelve lo mismo que
    /// <see cref="FlattenIngredients"/>.
    /// </summary>
    public IReadOnlyDictionary<Guid, decimal> FlattenForSaleUnit(Guid recipeId)
    {
        var recipe = GetRecipe(recipeId);
        if (!recipe.IsSubRecipe || !recipe.IsSellable)
            return FlattenIngredients(recipeId);

        var yieldQty = RequireYield(recipe);
        var acc = new Dictionary<Guid, decimal>();
        var inStack = new HashSet<Guid>();
        AccumulateIngredients(recipeId, recipe.SalePortionQuantity!.Value / yieldQty, acc, inStack);

        foreach (var component in recipe.Components.Where(c => c.IsIngredient))
        {
            var ingredient = GetIngredient(component.IngredientId!.Value);
            if (!ingredient.IsPackaging) continue;
            Add(acc, ingredient.Id, component.GrossQuantity);
        }

        return acc;
    }

    /// <summary>
    /// Responde "¿cuánto necesito para obtener X?": insumos crudos para producir
    /// <paramref name="targetQuantity"/> de la receta. Para una preparación la
    /// cantidad va en su unidad de rendimiento (ej. 1000 g de carne mechada ya
    /// lista); para un plato es el número de platos.
    /// </summary>
    public IReadOnlyList<IngredientRequirement> Requirements(Guid recipeId, decimal targetQuantity)
    {
        if (targetQuantity <= 0)
            throw new DomainException("Target quantity must be positive.");

        var recipe = GetRecipe(recipeId);
        var factor = recipe.IsSubRecipe ? targetQuantity / RequireYield(recipe) : targetQuantity;

        return FlattenIngredients(recipeId)
            .Select(kv =>
            {
                var ingredient = GetIngredient(kv.Key);
                var qty = kv.Value * factor;
                return new IngredientRequirement(
                    IngredientId: ingredient.Id,
                    IngredientName: ingredient.Name,
                    UseUnit: EnumDbMap<UseUnit>.ToDb(ingredient.UseUnit),
                    IsPackaging: ingredient.IsPackaging,
                    Quantity: qty,
                    UnitCostUsd: ingredient.AvgCostPerUseUnitUsd,
                    CostUsd: qty * ingredient.AvgCostPerUseUnitUsd,
                    CurrentStock: ingredient.CurrentStockUseUnit);
            })
            .OrderBy(r => r.IsPackaging)
            .ThenByDescending(r => r.CostUsd)
            .ThenBy(r => r.IngredientName, StringComparer.Ordinal)
            .ToArray();
    }

    private RecipeCostBreakdown Resolve(
        Guid recipeId,
        Dictionary<Guid, RecipeCostBreakdown> memo,
        HashSet<Guid> inStack,
        Dictionary<Guid, HashSet<string>> foodWithoutCost)
    {
        if (memo.TryGetValue(recipeId, out var cached))
            return cached;

        if (!inStack.Add(recipeId))
            throw new DomainException($"Cycle detected in recipe graph at recipe {recipeId}.");

        var recipe = GetRecipe(recipeId);

        var lines = new List<CostLine>(recipe.Components.Count);
        // Insumos con costo promedio 0 (sin compras registradas). Los de comida
        // se propagan a los padres; el empaque solo avisa en su propia receta.
        var foodNoCost = new HashSet<string>(StringComparer.Ordinal);
        var packagingNoCost = new HashSet<string>(StringComparer.Ordinal);
        decimal food = 0m;
        decimal packaging = 0m;

        // Para estimar el rendimiento real de la tanda: suma de lo que entra,
        // solo si todo está en la misma unidad que el rendimiento.
        var yieldUnitDb = recipe.YieldUnit is null ? null : EnumDbMap<YieldUnit>.ToDb(recipe.YieldUnit.Value);
        decimal inputInYieldUnit = 0m;
        var inputComparable = recipe.IsSubRecipe && yieldUnitDb is "g" or "ml";

        foreach (var component in recipe.Components.OrderBy(c => c.DisplayOrder).ThenBy(c => c.CreatedAt))
        {
            var gross = component.GrossQuantity;

            if (component.IsIngredient)
            {
                var ingredient = GetIngredient(component.IngredientId!.Value);
                var unitCost = ingredient.AvgCostPerUseUnitUsd;
                var lineCost = gross * unitCost;
                var useUnit = EnumDbMap<UseUnit>.ToDb(ingredient.UseUnit);

                if (ingredient.IsPackaging)
                {
                    packaging += lineCost;
                }
                else
                {
                    food += lineCost;
                    if (useUnit == yieldUnitDb) inputInYieldUnit += gross;
                    else inputComparable = false;
                }

                if (unitCost <= 0m)
                    (ingredient.IsPackaging ? packagingNoCost : foodNoCost).Add(ingredient.Name);

                lines.Add(new IngredientCostLine(
                    IngredientId: ingredient.Id,
                    IngredientName: ingredient.Name,
                    Quantity: component.Quantity,
                    WastePct: component.WastePct,
                    GrossQuantity: gross,
                    UseUnit: useUnit,
                    UnitCostUsd: unitCost,
                    LineCostUsd: lineCost,
                    IsPackaging: ingredient.IsPackaging,
                    HasCost: unitCost > 0m));
            }
            else
            {
                var subBreakdown = Resolve(component.SubRecipeId!.Value, memo, inStack, foodWithoutCost);
                if (subBreakdown.YieldQuantity is not { } yieldQty || yieldQty <= 0)
                    throw new DomainException(
                        $"Sub-recipe {subBreakdown.RecipeId} has no positive yield quantity.");

                // Solo la comida de la tanda se reparte: el empaque de la
                // sub-receta es de cuando se vende sola.
                var unitCost = subBreakdown.FoodCostUsd / yieldQty;
                var lineCost = gross * unitCost;
                food += lineCost;

                if (subBreakdown.YieldUnit == yieldUnitDb) inputInYieldUnit += gross;
                else inputComparable = false;

                foodNoCost.UnionWith(foodWithoutCost[subBreakdown.RecipeId]);

                lines.Add(new SubRecipeCostLine(
                    SubRecipeId: subBreakdown.RecipeId,
                    SubRecipeName: subBreakdown.RecipeName,
                    Quantity: component.Quantity,
                    WastePct: component.WastePct,
                    GrossQuantity: gross,
                    YieldUnit: subBreakdown.YieldUnit ?? "",
                    UnitCostUsd: unitCost,
                    LineCostUsd: lineCost,
                    SubBreakdown: subBreakdown));
            }
        }

        inStack.Remove(recipeId);

        var hasYield = recipe is { IsSubRecipe: true, YieldQuantity: > 0 };
        var costPerYieldUnit = hasYield ? food / recipe.YieldQuantity!.Value : (decimal?)null;

        // Plato: comida + empaque por plato. Preparación: solo la tanda de comida.
        var total = recipe.IsSubRecipe ? food : food + packaging;

        decimal? inputQuantity = inputComparable && inputInYieldUnit > 0m ? inputInYieldUnit : null;
        decimal? yieldPct = inputQuantity is { } input && hasYield
            ? recipe.YieldQuantity!.Value / input * 100m
            : null;

        var breakdown = new RecipeCostBreakdown(
            RecipeId: recipe.Id,
            RecipeName: recipe.Name,
            IsSubRecipe: recipe.IsSubRecipe,
            TotalCostUsd: total,
            YieldQuantity: recipe.YieldQuantity,
            YieldUnit: yieldUnitDb,
            CostPerYieldUnit: costPerYieldUnit,
            Lines: lines,
            FoodCostUsd: food,
            PackagingCostUsd: packaging,
            InputQuantity: inputQuantity,
            YieldPct: yieldPct,
            SaleUnit: BuildSaleUnit(recipe, food, packaging, costPerYieldUnit, yieldUnitDb),
            IngredientsWithoutCost: foodNoCost.Union(packagingNoCost)
                .OrderBy(n => n, StringComparer.Ordinal).ToArray());

        foodWithoutCost[recipeId] = foodNoCost;
        memo[recipeId] = breakdown;
        return breakdown;
    }

    private static SaleUnitCost? BuildSaleUnit(
        Recipe recipe,
        decimal food,
        decimal packaging,
        decimal? costPerYieldUnit,
        string? yieldUnitDb)
    {
        if (!recipe.IsSellable) return null;

        var price = recipe.SellingPriceUsd!.Value;
        decimal portion;
        decimal unitFood;
        string label;

        if (recipe.IsSubRecipe)
        {
            if (costPerYieldUnit is null) return null;
            portion = recipe.SalePortionQuantity!.Value;
            unitFood = costPerYieldUnit.Value * portion;
            label = Recipe.FormatPortion(portion, recipe.YieldUnit!.Value);
        }
        else
        {
            portion = 1m;
            unitFood = food;
            label = "1 plato";
        }

        var unitTotal = unitFood + packaging;
        var profit = price - unitTotal;
        return new SaleUnitCost(
            PortionQuantity: portion,
            PortionUnit: recipe.IsSubRecipe ? yieldUnitDb : null,
            PortionLabel: label,
            FoodCostUsd: unitFood,
            PackagingCostUsd: packaging,
            TotalCostUsd: unitTotal,
            SellingPriceUsd: price,
            GrossProfitUsd: profit,
            GrossMarginPct: price > 0m ? profit / price * 100m : 0m);
    }

    private void AccumulateIngredients(
        Guid recipeId,
        decimal multiplier,
        Dictionary<Guid, decimal> acc,
        HashSet<Guid> inStack)
    {
        if (!inStack.Add(recipeId))
            throw new DomainException($"Cycle detected in recipe graph at recipe {recipeId}.");

        var recipe = GetRecipe(recipeId);

        foreach (var component in recipe.Components)
        {
            if (component.IsIngredient)
            {
                var ingredient = GetIngredient(component.IngredientId!.Value);
                // El empaque de una preparación es por unidad de venta, no por tanda.
                if (recipe.IsSubRecipe && ingredient.IsPackaging) continue;
                Add(acc, ingredient.Id, component.GrossQuantity * multiplier);
            }
            else
            {
                var subRecipe = GetRecipe(component.SubRecipeId!.Value);
                var yieldQty = RequireYield(subRecipe);

                // Usar `bruto` de la sub-receta equivale a producir bruto / rendimiento
                // tandas de ella: se escalan sus hijos en esa proporción.
                var childMultiplier = multiplier * (component.GrossQuantity / yieldQty);
                AccumulateIngredients(subRecipe.Id, childMultiplier, acc, inStack);
            }
        }

        inStack.Remove(recipeId);
    }

    private static void Add(Dictionary<Guid, decimal> acc, Guid id, decimal qty) =>
        acc[id] = acc.TryGetValue(id, out var prev) ? prev + qty : qty;

    private static decimal RequireYield(Recipe recipe) =>
        recipe.YieldQuantity is { } y && y > 0
            ? y
            : throw new DomainException($"Sub-recipe {recipe.Id} has no positive yield quantity.");

    private Ingredient GetIngredient(Guid id) =>
        _ingredients.TryGetValue(id, out var i)
            ? i
            : throw new DomainException($"Ingredient {id} not found in calculator catalog.");

    private Recipe GetRecipe(Guid id) =>
        _recipes.TryGetValue(id, out var r)
            ? r
            : throw new DomainException($"Recipe {id} not found in calculator catalog.");
}
