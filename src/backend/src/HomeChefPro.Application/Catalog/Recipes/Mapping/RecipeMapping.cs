using HomeChefPro.Application.Catalog.Recipes.Dtos;
using HomeChefPro.Domain.Catalog.Recipes;
using HomeChefPro.Domain.Catalog.Recipes.Services;
using HomeChefPro.Domain.Common;

namespace HomeChefPro.Application.Catalog.Recipes.Mapping;

public static class RecipeMapping
{
    public static RecipeDto ToDto(this Recipe r) =>
        new(
            Id: r.Id,
            Name: r.Name,
            Description: r.Description,
            Category: r.Category,
            IsSubRecipe: r.IsSubRecipe,
            ProcedureMarkdown: r.ProcedureMarkdown,
            YieldQuantity: r.YieldQuantity,
            YieldUnit: r.YieldUnit is null ? null : EnumDbMap<YieldUnit>.ToDb(r.YieldUnit.Value),
            SuggestedPriceUsd: r.SuggestedPriceUsd,
            SellingPriceUsd: r.SellingPriceUsd,
            PrepTimeMinutes: r.PrepTimeMinutes,
            ImageUrl: r.ImageUrl,
            IsActive: r.IsActive,
            IsOutOfStock: r.IsOutOfStock,
            MenuType: EnumDbMap<MenuType>.ToDb(r.MenuType),
            SpecialFrom: r.SpecialFrom,
            SpecialTo: r.SpecialTo,
            Components: r.Components.OrderBy(c => c.DisplayOrder).ThenBy(c => c.CreatedAt).Select(ToDto).ToArray(),
            Modifiers: r.Modifiers.Where(m => m.IsActive).OrderBy(m => m.DisplayOrder).Select(ToDto).ToArray(),
            Tags: r.Tags,
            SalePortionQuantity: r.SalePortionQuantity,
            SalePortionLabel: PortionLabel(r),
            IsSellable: r.IsSellable);

    private static string? PortionLabel(Recipe r) =>
        r is { IsSubRecipe: true, SalePortionQuantity: { } q, YieldUnit: { } u }
            ? Recipe.FormatPortion(q, u)
            : null;

    public static RecipeModifierDto ToDto(this RecipeModifier m) =>
        new(
            Id: m.Id,
            Name: m.Name,
            DefaultQty: m.DefaultQty,
            MinQty: m.MinQty,
            MaxQty: m.MaxQty,
            PriceDeltaUsd: m.PriceDeltaUsd,
            DisplayOrder: m.DisplayOrder,
            IsActive: m.IsActive);

    public static RecipeComponentDto ToDto(this RecipeComponent c) =>
        new(
            Id: c.Id,
            IngredientId: c.IngredientId,
            SubRecipeId: c.SubRecipeId,
            Quantity: c.Quantity,
            Notes: c.Notes,
            DisplayOrder: c.DisplayOrder,
            WastePct: c.WastePct,
            GrossQuantity: c.GrossQuantity);

    public static RecipeSummaryDto ToSummary(this Recipe r) =>
        new(
            Id: r.Id,
            Name: r.Name,
            Category: r.Category,
            IsSubRecipe: r.IsSubRecipe,
            SellingPriceUsd: r.SellingPriceUsd,
            PrepTimeMinutes: r.PrepTimeMinutes,
            ImageUrl: r.ImageUrl,
            IsActive: r.IsActive,
            IsOutOfStock: r.IsOutOfStock,
            MenuType: EnumDbMap<MenuType>.ToDb(r.MenuType),
            Tags: r.Tags,
            YieldQuantity: r.YieldQuantity,
            YieldUnit: r.YieldUnit is null ? null : EnumDbMap<YieldUnit>.ToDb(r.YieldUnit.Value),
            SalePortionQuantity: r.SalePortionQuantity,
            SalePortionLabel: PortionLabel(r),
            IsSellable: r.IsSellable);

    public static RecipeCostDto ToDto(this RecipeCostBreakdown b) =>
        new(
            RecipeId: b.RecipeId,
            RecipeName: b.RecipeName,
            IsSubRecipe: b.IsSubRecipe,
            TotalCostUsd: b.TotalCostUsd,
            YieldQuantity: b.YieldQuantity,
            YieldUnit: b.YieldUnit,
            CostPerYieldUnit: b.CostPerYieldUnit,
            Lines: b.Lines.Select(ToLineDto).ToArray(),
            FoodCostUsd: b.FoodCostUsd,
            PackagingCostUsd: b.PackagingCostUsd,
            InputQuantity: b.InputQuantity,
            YieldPct: b.YieldPct,
            SaleUnit: b.SaleUnit is null ? null : new RecipeSaleUnitCostDto(
                PortionQuantity: b.SaleUnit.PortionQuantity,
                PortionUnit: b.SaleUnit.PortionUnit,
                PortionLabel: b.SaleUnit.PortionLabel,
                FoodCostUsd: b.SaleUnit.FoodCostUsd,
                PackagingCostUsd: b.SaleUnit.PackagingCostUsd,
                TotalCostUsd: b.SaleUnit.TotalCostUsd,
                SellingPriceUsd: b.SaleUnit.SellingPriceUsd,
                GrossProfitUsd: b.SaleUnit.GrossProfitUsd,
                GrossMarginPct: b.SaleUnit.GrossMarginPct),
            IngredientsWithoutCost: b.IngredientsWithoutCost);

    private static RecipeCostLineDto ToLineDto(CostLine line) => line switch
    {
        IngredientCostLine i => new RecipeCostLineDto(
            Kind: i.IsPackaging ? "packaging" : "ingredient",
            RefId: i.IngredientId,
            RefName: i.IngredientName,
            Quantity: i.Quantity,
            UnitLabel: i.UseUnit,
            UnitCostUsd: i.UnitCostUsd,
            LineCostUsd: i.LineCostUsd,
            SubBreakdown: null,
            WastePct: i.WastePct,
            GrossQuantity: i.GrossQuantity,
            HasCost: i.HasCost),
        SubRecipeCostLine s => new RecipeCostLineDto(
            Kind: "sub_recipe",
            RefId: s.SubRecipeId,
            RefName: s.SubRecipeName,
            Quantity: s.Quantity,
            UnitLabel: s.YieldUnit,
            UnitCostUsd: s.UnitCostUsd,
            LineCostUsd: s.LineCostUsd,
            SubBreakdown: s.SubBreakdown.ToDto(),
            WastePct: s.WastePct,
            GrossQuantity: s.GrossQuantity,
            HasCost: true),
        _ => throw new InvalidOperationException($"Unknown CostLine type: {line.GetType().Name}"),
    };
}
