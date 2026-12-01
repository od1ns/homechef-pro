using FluentAssertions;
using HomeChefPro.Domain.Catalog.Ingredients;
using HomeChefPro.Domain.Catalog.Recipes;
using HomeChefPro.Domain.Catalog.Recipes.Services;
using HomeChefPro.Domain.Common;

namespace HomeChefPro.Domain.Tests.Catalog;

/// <summary>
/// Caso completo del pasticho: dos preparaciones (salsa de tomate y carne
/// guisada) que se venden solas por kilo y además se usan dentro de un plato.
/// Cubre merma, rendimiento, empaque y unidad de venta.
/// </summary>
public class SellablePreparationCostTests
{
    private sealed record Kitchen(
        RecipeCostCalculator Calc,
        Recipe Salsa, Recipe Carne, Recipe Pasticho,
        Ingredient Tomate, Ingredient Cebolla, Ingredient Aceite, Ingredient CarneCruda,
        Ingredient Envase, Ingredient Etiqueta, Ingredient Bandeja);

    private static Ingredient Priced(string name, UseUnit unit, decimal avgCostUsd,
        IngredientKind kind = IngredientKind.Food, decimal stock = 100m)
    {
        var ingredient = Ingredient.Create(name, unit, kind: kind);
        typeof(Ingredient).GetMethod("SyncStockFromDatabase",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(ingredient, [stock, avgCostUsd, DateTimeOffset.UtcNow]);
        return ingredient;
    }

    private static Kitchen Build()
    {
        var tomate = Priced("Tomate", UseUnit.Gram, 0.002m);
        var cebolla = Priced("Cebolla", UseUnit.Gram, 0.0015m);
        var aceite = Priced("Aceite", UseUnit.Milliliter, 0.004m);
        var carneCruda = Priced("Carne molida cruda", UseUnit.Gram, 0.008m, stock: 1000m);
        var pasta = Priced("Pasta", UseUnit.Gram, 0.003m);
        var queso = Priced("Queso", UseUnit.Gram, 0.010m);
        var envase = Priced("Envase 1 kg", UseUnit.Unit, 0.25m, IngredientKind.Packaging);
        var etiqueta = Priced("Etiqueta", UseUnit.Unit, 0.05m, IngredientKind.Packaging);
        var bandeja = Priced("Bandeja de aluminio", UseUnit.Unit, 0.30m, IngredientKind.Packaging);

        // Salsa: rinde 1000 g. El tomate pierde 20 % al pelarlo: para 1000 g netos
        // hay que comprar 1250 g.  1250*0.002 + 200*0.0015 + 50*0.004 = 3.00
        var salsa = Recipe.CreateSubRecipe("Salsa de tomate", 1000m, YieldUnit.Gram);
        salsa.AddIngredient(tomate.Id, 1000m, wastePct: 20m);
        salsa.AddIngredient(cebolla.Id, 200m);
        salsa.AddIngredient(aceite.Id, 50m);
        salsa.SetSaleTerms(sellingPriceUsd: 6m, salePortionQuantity: 1000m);
        salsa.AddIngredient(envase.Id, 1m);
        salsa.AddIngredient(etiqueta.Id, 1m);

        // Carne guisada: entran 1200 g, quedan 850 g listos.  8.00 + 0.30 = 8.30
        var carne = Recipe.CreateSubRecipe("Carne molida guisada", 850m, YieldUnit.Gram);
        carne.AddIngredient(carneCruda.Id, 1000m);
        carne.AddIngredient(cebolla.Id, 200m);

        var pasticho = Recipe.CreateDish("Pasticho", sellingPriceUsd: 8m);
        pasticho.AddIngredient(pasta.Id, 100m);
        pasticho.AddIngredient(queso.Id, 60m);
        pasticho.AddSubRecipe(salsa.Id, 150m);
        pasticho.AddSubRecipe(carne.Id, 120m);
        pasticho.AddIngredient(bandeja.Id, 1m);

        var calc = new RecipeCostCalculator(
            [tomate, cebolla, aceite, carneCruda, pasta, queso, envase, etiqueta, bandeja],
            [salsa, carne, pasticho]);

        return new Kitchen(calc, salsa, carne, pasticho,
            tomate, cebolla, aceite, carneCruda, envase, etiqueta, bandeja);
    }

    [Fact]
    public void Waste_increases_the_quantity_that_is_costed()
    {
        var k = Build();
        var breakdown = k.Calc.Calculate(k.Salsa.Id);

        var tomate = breakdown.Lines.OfType<IngredientCostLine>().Single(l => l.IngredientName == "Tomate");
        tomate.Quantity.Should().Be(1000m);
        tomate.WastePct.Should().Be(20m);
        tomate.GrossQuantity.Should().Be(1250m);
        tomate.LineCostUsd.Should().Be(2.50m);
    }

    [Fact]
    public void Preparation_batch_cost_excludes_its_own_packaging()
    {
        var k = Build();
        var breakdown = k.Calc.Calculate(k.Salsa.Id);

        breakdown.FoodCostUsd.Should().Be(3.00m);
        breakdown.TotalCostUsd.Should().Be(3.00m);          // tanda = solo comida
        breakdown.CostPerYieldUnit.Should().Be(0.003m);
        breakdown.PackagingCostUsd.Should().Be(0.30m);       // envase + etiqueta, aparte
    }

    [Fact]
    public void Sellable_preparation_has_sale_unit_cost_with_packaging_and_margin()
    {
        var k = Build();
        var sale = k.Calc.Calculate(k.Salsa.Id).SaleUnit;

        sale.Should().NotBeNull();
        sale!.PortionLabel.Should().Be("1 kg");
        sale.FoodCostUsd.Should().Be(3.00m);
        sale.PackagingCostUsd.Should().Be(0.30m);
        sale.TotalCostUsd.Should().Be(3.30m);
        sale.SellingPriceUsd.Should().Be(6m);
        sale.GrossProfitUsd.Should().Be(2.70m);
        sale.GrossMarginPct.Should().Be(45m);
        k.Calc.SaleUnitCostUsd(k.Salsa.Id).Should().Be(3.30m);
    }

    [Fact]
    public void Sale_portion_smaller_than_the_batch_scales_food_but_not_packaging()
    {
        var k = Build();
        k.Salsa.SetSaleTerms(sellingPriceUsd: 3.5m, salePortionQuantity: 500m);

        var sale = k.Calc.Calculate(k.Salsa.Id).SaleUnit!;
        sale.PortionLabel.Should().Be("500 g");
        sale.FoodCostUsd.Should().Be(1.50m);
        sale.PackagingCostUsd.Should().Be(0.30m);
        sale.TotalCostUsd.Should().Be(1.80m);
    }

    [Fact]
    public void Preparation_not_for_sale_has_no_sale_unit()
    {
        var k = Build();

        var carne = k.Calc.Calculate(k.Carne.Id);
        carne.SaleUnit.Should().BeNull();
        k.Calc.SaleUnitCostUsd(k.Carne.Id).Should().BeNull();
        k.Carne.IsSellable.Should().BeFalse();
        k.Carne.IsOnMenuAt(DateTimeOffset.UtcNow).Should().BeFalse();
        k.Salsa.IsOnMenuAt(DateTimeOffset.UtcNow).Should().BeTrue();
    }

    [Fact]
    public void Batch_yield_percentage_is_reported_when_units_match()
    {
        var k = Build();

        var carne = k.Calc.Calculate(k.Carne.Id);
        carne.InputQuantity.Should().Be(1200m);
        carne.YieldPct.Should().BeApproximately(70.8333m, 0.0001m);

        // La salsa mezcla gramos y mililitros: no se puede comparar.
        k.Calc.Calculate(k.Salsa.Id).YieldPct.Should().BeNull();
    }

    [Fact]
    public void Dish_uses_the_food_cost_of_each_preparation_and_only_its_own_packaging()
    {
        var k = Build();
        var breakdown = k.Calc.Calculate(k.Pasticho.Id);

        var salsaLine = breakdown.Lines.OfType<SubRecipeCostLine>().Single(l => l.SubRecipeName == "Salsa de tomate");
        salsaLine.UnitCostUsd.Should().Be(0.003m);            // sin el envase de la salsa
        salsaLine.LineCostUsd.Should().Be(0.45m);

        var carneLine = breakdown.Lines.OfType<SubRecipeCostLine>().Single(l => l.SubRecipeName == "Carne molida guisada");
        var carnePerGram = 8.30m / 850m;
        carneLine.LineCostUsd.Should().Be(120m * carnePerGram);

        var expectedFood = 0.30m + 0.60m + 0.45m + 120m * carnePerGram;
        breakdown.FoodCostUsd.Should().Be(expectedFood);
        breakdown.PackagingCostUsd.Should().Be(0.30m);        // solo la bandeja
        breakdown.TotalCostUsd.Should().Be(expectedFood + 0.30m);

        breakdown.SaleUnit!.PortionLabel.Should().Be("1 plato");
        breakdown.SaleUnit.TotalCostUsd.Should().Be(breakdown.TotalCostUsd);
        breakdown.SaleUnit.GrossProfitUsd.Should().Be(8m - breakdown.TotalCostUsd);
    }

    [Fact]
    public void Changing_a_preparation_changes_every_dish_that_uses_it()
    {
        var k = Build();
        var before = k.Calc.Calculate(k.Pasticho.Id).TotalCostUsd;

        // La carne rinde menos de lo que se creía: cada gramo listo sale más caro.
        k.Carne.UpdateYield(800m, YieldUnit.Gram);
        var after = k.Calc.Calculate(k.Pasticho.Id).TotalCostUsd;

        after.Should().BeGreaterThan(before);
        (after - before).Should().Be(120m * (8.30m / 800m) - 120m * (8.30m / 850m));
    }

    [Fact]
    public void Requirements_answer_how_much_raw_input_is_needed_for_a_target_output()
    {
        var k = Build();

        // Para obtener 1000 g de carne guisada lista (una tanda rinde 850 g):
        var lines = k.Calc.Requirements(k.Carne.Id, 1000m);

        var carne = lines.Single(l => l.IngredientName == "Carne molida cruda");
        carne.Quantity.Should().BeApproximately(1176.4706m, 0.0001m);
        carne.CostUsd.Should().BeApproximately(9.4118m, 0.0001m);
        carne.CurrentStock.Should().Be(1000m);                // no alcanza: hay 1000 g

        lines.Single(l => l.IngredientName == "Cebolla").Quantity.Should().BeApproximately(235.2941m, 0.0001m);
        lines.Sum(l => l.CostUsd).Should().BeApproximately(8.30m / 850m * 1000m, 0.0000001m);
    }

    [Fact]
    public void Requirements_for_a_dish_are_per_plate_and_go_through_preparations()
    {
        var k = Build();
        var lines = k.Calc.Requirements(k.Pasticho.Id, 10m);

        // 10 platos * 150 g de salsa = 1.5 tandas => 1.5 * 1250 g de tomate bruto.
        lines.Single(l => l.IngredientName == "Tomate").Quantity.Should().Be(1875m);
        lines.Single(l => l.IngredientName == "Bandeja de aluminio").Quantity.Should().Be(10m);
        lines.Should().NotContain(l => l.IngredientName == "Envase 1 kg");
        lines.Sum(l => l.CostUsd).Should().BeApproximately(
            k.Calc.Calculate(k.Pasticho.Id).TotalCostUsd * 10m, 0.0000001m);
    }

    [Fact]
    public void Flatten_for_sale_unit_includes_packaging_of_a_sellable_preparation()
    {
        var k = Build();
        k.Salsa.SetSaleTerms(sellingPriceUsd: 3.5m, salePortionQuantity: 500m);

        var perSale = k.Calc.FlattenForSaleUnit(k.Salsa.Id);
        perSale[k.Tomate.Id].Should().Be(625m);               // media tanda
        perSale[k.Envase.Id].Should().Be(1m);
        perSale[k.Etiqueta.Id].Should().Be(1m);

        var perBatch = k.Calc.FlattenIngredients(k.Salsa.Id);
        perBatch[k.Tomate.Id].Should().Be(1250m);
        perBatch.Should().NotContainKey(k.Envase.Id);

        var perPlate = k.Calc.FlattenForSaleUnit(k.Pasticho.Id);
        perPlate[k.Bandeja.Id].Should().Be(1m);
        perPlate.Should().NotContainKey(k.Envase.Id);
    }

    [Fact]
    public void Ingredients_without_purchases_are_reported_instead_of_silently_costing_zero()
    {
        var sinCosto = Ingredient.Create("Orégano", UseUnit.Gram);
        var envaseSinCosto = Ingredient.Create("Frasco", UseUnit.Unit, kind: IngredientKind.Packaging);
        var sal = Priced("Sal", UseUnit.Gram, 0.001m);

        var adobo = Recipe.CreateSubRecipe("Adobo", 100m, YieldUnit.Gram);
        adobo.AddIngredient(sinCosto.Id, 10m);
        adobo.AddIngredient(sal.Id, 90m);
        adobo.SetSaleTerms(2m, 100m);
        adobo.AddIngredient(envaseSinCosto.Id, 1m);

        var plato = Recipe.CreateDish("Pollo adobado", 5m);
        plato.AddSubRecipe(adobo.Id, 20m);

        var calc = new RecipeCostCalculator([sinCosto, envaseSinCosto, sal], [adobo, plato]);

        calc.Calculate(adobo.Id).IngredientsWithoutCost.Should().BeEquivalentTo(["Frasco", "Orégano"]);
        // El frasco es del adobo cuando se vende solo: no afecta al plato.
        calc.Calculate(plato.Id).IngredientsWithoutCost.Should().BeEquivalentTo(["Orégano"]);
        calc.Calculate(adobo.Id).Lines.OfType<IngredientCostLine>()
            .Single(l => l.IngredientName == "Orégano").HasCost.Should().BeFalse();
    }

    [Fact]
    public void Sale_terms_rules_are_enforced()
    {
        var dish = Recipe.CreateDish("Arepa", 3m);
        var prep = Recipe.CreateSubRecipe("Guasacaca", 500m, YieldUnit.Milliliter);

        ((Action)(() => dish.SetSaleTerms(3m, 1m))).Should().Throw<DomainException>();
        ((Action)(() => dish.ClearSaleTerms())).Should().Throw<DomainException>();
        ((Action)(() => prep.UpdateSellingPrice(4m))).Should().Throw<DomainException>();
        ((Action)(() => prep.SetSaleTerms(0m, 250m))).Should().Throw<DomainException>();
        ((Action)(() => prep.SetSaleTerms(4m, 0m))).Should().Throw<DomainException>();

        prep.SetSaleTerms(4m, 1500m);
        prep.IsSellable.Should().BeTrue();
        prep.SaleDisplayName.Should().Be("Guasacaca (1.5 L)");
        prep.UpdateSellingPrice(4.5m);
        prep.SellingPriceUsd.Should().Be(4.5m);

        prep.ClearSaleTerms();
        prep.IsSellable.Should().BeFalse();
        prep.SalePortionQuantity.Should().BeNull();
        prep.SaleDisplayName.Should().Be("Guasacaca");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(100)]
    [InlineData(150)]
    public void Waste_percentage_must_be_between_0_and_under_100(int wastePct)
    {
        var recipe = Recipe.CreateSubRecipe("X", 100m, YieldUnit.Gram);
        ((Action)(() => recipe.AddIngredient(Guid.NewGuid(), 10m, wastePct: wastePct)))
            .Should().Throw<DomainException>();
    }
}
