using FluentAssertions;
using HomeChefPro.Api.IntegrationTests.Persistence;
using HomeChefPro.Application.Catalog.Ingredients.Commands.AddPresentation;
using HomeChefPro.Application.Catalog.Ingredients.Commands.ChangeIngredientKind;
using HomeChefPro.Application.Catalog.Ingredients.Commands.CreateIngredient;
using HomeChefPro.Application.Catalog.Ingredients.Queries.GetIngredient;
using HomeChefPro.Application.Catalog.Recipes.Commands.AddIngredientComponent;
using HomeChefPro.Application.Catalog.Recipes.Commands.AddSubRecipeComponent;
using HomeChefPro.Application.Catalog.Recipes.Commands.CreateDish;
using HomeChefPro.Application.Catalog.Recipes.Commands.CreateSubRecipe;
using HomeChefPro.Application.Catalog.Recipes.Commands.RemoveComponent;
using HomeChefPro.Application.Catalog.Recipes.Commands.SetSaleTerms;
using HomeChefPro.Application.Catalog.Recipes.Commands.UpdateComponent;
using HomeChefPro.Application.Catalog.Recipes.Commands.UpdateYield;
using HomeChefPro.Application.Catalog.Recipes.Queries.GetRecipe;
using HomeChefPro.Application.Catalog.Recipes.Queries.GetRecipeCost;
using HomeChefPro.Application.Catalog.Recipes.Queries.GetRecipeRequirements;
using HomeChefPro.Application.Catalog.Recipes.Queries.ListRecipes;
using HomeChefPro.Application.Orders.Commands.CreateGuestOrder;
using HomeChefPro.Application.Orders.Queries.GetOrder;
using HomeChefPro.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace HomeChefPro.Api.IntegrationTests.Application;

/// <summary>
/// Preparaciones vendibles + merma + empaque contra una base real. Incluye la
/// verificación de que las vistas SQL y la calculadora en C# dan lo mismo.
/// </summary>
[Trait("Category", "Integration")]
[Collection("IntegrationDb")]
public class SellablePreparationFlowTests
{
    private readonly LiveDatabaseFixture _fixture;

    public SellablePreparationFlowTests(LiveDatabaseFixture fixture) => _fixture = fixture;

    private sealed record Scenario(
        Guid Salsa, Guid Carne, Guid Pasticho,
        Guid Tomate, Guid Envase, Guid Bandeja,
        Guid SalsaTomateComponent);

    /// <summary>Crea un insumo y le registra una compra para fijar su costo promedio.</summary>
    private static async Task<Guid> PricedIngredient(
        ApplicationTestHost host, string name, string unit, decimal costPerUseUnit, string kind = "food")
    {
        var id = await host.Mediator.Send(new CreateIngredientCommand(name, unit, Kind: kind));
        var pres = await host.Mediator.Send(new AddPresentationCommand(id, "Base", unit == "unit" ? "unit" : (unit == "ml" ? "l" : "kg"), 1, 1000));
        var total = costPerUseUnit * 1000m;
        await host.Db.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO ingredient_purchases
                (ingredient_id, presentation_id, quantity_purchased, unit_price_usd, total_cost_usd, recorded_by)
            VALUES ({id}, {pres}, 1, {total}, {total}, {Guid.NewGuid()})");
        return id;
    }

    private static async Task<Scenario> BuildAsync(ApplicationTestHost host, string tag)
    {
        var tomate = await PricedIngredient(host, $"Tomate {tag}", "g", 0.002m);
        var cebolla = await PricedIngredient(host, $"Cebolla {tag}", "g", 0.0015m);
        var aceite = await PricedIngredient(host, $"Aceite {tag}", "ml", 0.004m);
        var carneCruda = await PricedIngredient(host, $"Carne cruda {tag}", "g", 0.008m);
        var pasta = await PricedIngredient(host, $"Pasta {tag}", "g", 0.003m);
        var queso = await PricedIngredient(host, $"Queso {tag}", "g", 0.010m);
        var envase = await PricedIngredient(host, $"Envase {tag}", "unit", 0.25m, "packaging");
        var etiqueta = await PricedIngredient(host, $"Etiqueta {tag}", "unit", 0.05m, "packaging");
        var bandeja = await PricedIngredient(host, $"Bandeja {tag}", "unit", 0.30m, "packaging");

        var salsa = await host.Mediator.Send(new CreateSubRecipeCommand(
            $"Salsa de tomate {tag}", 1000m, "g", SellingPriceUsd: 6m, SalePortionQuantity: 1000m));
        var salsaTomate = await host.Mediator.Send(new AddIngredientComponentCommand(salsa, tomate, 1000m, WastePct: 20m));
        await host.Mediator.Send(new AddIngredientComponentCommand(salsa, cebolla, 200m));
        await host.Mediator.Send(new AddIngredientComponentCommand(salsa, aceite, 50m));
        await host.Mediator.Send(new AddIngredientComponentCommand(salsa, envase, 1m));
        await host.Mediator.Send(new AddIngredientComponentCommand(salsa, etiqueta, 1m));

        var carne = await host.Mediator.Send(new CreateSubRecipeCommand($"Carne guisada {tag}", 850m, "g"));
        await host.Mediator.Send(new AddIngredientComponentCommand(carne, carneCruda, 1000m));
        await host.Mediator.Send(new AddIngredientComponentCommand(carne, cebolla, 200m));

        var pasticho = await host.Mediator.Send(new CreateDishCommand($"Pasticho {tag}", 8m));
        await host.Mediator.Send(new AddIngredientComponentCommand(pasticho, pasta, 100m));
        await host.Mediator.Send(new AddIngredientComponentCommand(pasticho, queso, 60m));
        await host.Mediator.Send(new AddSubRecipeComponentCommand(pasticho, salsa, 150m));
        await host.Mediator.Send(new AddSubRecipeComponentCommand(pasticho, carne, 120m, WastePct: 5m));
        await host.Mediator.Send(new AddIngredientComponentCommand(pasticho, bandeja, 1m));

        return new Scenario(salsa, carne, pasticho, tomate, envase, bandeja, salsaTomate);
    }

    [Fact]
    public async Task Sellable_preparation_is_costed_per_sale_unit_with_packaging()
    {
        await using var host = new ApplicationTestHost(_fixture);
        var s = await BuildAsync(host, "A1");

        var cost = await host.Mediator.Send(new GetRecipeCostQuery(s.Salsa));

        cost.TotalCostUsd.Should().BeApproximately(3.00m, 0.0001m);       // tanda: solo comida
        cost.CostPerYieldUnit.Should().BeApproximately(0.003m, 0.000001m);
        cost.PackagingCostUsd.Should().BeApproximately(0.30m, 0.0001m);
        cost.SaleUnit.Should().NotBeNull();
        cost.SaleUnit!.PortionLabel.Should().Be("1 kg");
        cost.SaleUnit.TotalCostUsd.Should().BeApproximately(3.30m, 0.0001m);
        cost.SaleUnit.GrossMarginPct.Should().BeApproximately(45m, 0.01m);
        cost.Lines.Should().Contain(l => l.Kind == "packaging");
        cost.Lines.Single(l => l.RefId == s.Tomate).GrossQuantity.Should().Be(1250m);

        var dto = await host.Mediator.Send(new GetRecipeQuery(s.Salsa));
        dto.IsSellable.Should().BeTrue();
        dto.SalePortionLabel.Should().Be("1 kg");
        dto.Components.Single(c => c.Id == s.SalsaTomateComponent).WastePct.Should().Be(20m);
    }

    [Fact]
    public async Task Dish_cost_rolls_up_preparations_without_their_packaging()
    {
        await using var host = new ApplicationTestHost(_fixture);
        var s = await BuildAsync(host, "A2");

        var cost = await host.Mediator.Send(new GetRecipeCostQuery(s.Pasticho));

        // 0.30 pasta + 0.60 queso + 150 g salsa a 0.003 + (120/0.95) g carne a 8.30/850 + 0.30 bandeja
        var carne = 120m / 0.95m * (8.30m / 850m);
        cost.FoodCostUsd.Should().BeApproximately(0.30m + 0.60m + 0.45m + carne, 0.0001m);
        cost.PackagingCostUsd.Should().BeApproximately(0.30m, 0.0001m);
        cost.TotalCostUsd.Should().BeApproximately(cost.FoodCostUsd + 0.30m, 0.0001m);
        cost.IngredientsWithoutCost.Should().BeEmpty();
    }

    [Fact]
    public async Task Sql_views_and_csharp_calculator_agree()
    {
        await using var host = new ApplicationTestHost(_fixture);
        var s = await BuildAsync(host, "A3");

        foreach (var recipeId in new[] { s.Salsa, s.Carne, s.Pasticho })
        {
            var cs = await host.Mediator.Send(new GetRecipeCostQuery(recipeId));

            // Costo de tanda / plato.
            var sqlBatch = await host.Db.Database
                .SqlQuery<decimal>($"SELECT total_cost_usd::numeric(20,8) AS \"Value\" FROM recipe_full_cost_usd WHERE recipe_id = {recipeId}")
                .SingleAsync();
            sqlBatch.Should().BeApproximately(cs.TotalCostUsd, 0.000001m, $"batch cost of {cs.RecipeName}");

            // Costo por unidad de venta (solo recetas vendibles).
            var sqlSale = await host.Db.Database
                .SqlQuery<decimal>($"SELECT total_cost_usd::numeric(20,8) AS \"Value\" FROM sale_item_cost_usd WHERE recipe_id = {recipeId}")
                .ToListAsync();
            if (cs.SaleUnit is null)
                sqlSale.Should().BeEmpty($"{cs.RecipeName} is not for sale");
            else
                sqlSale.Single().Should().BeApproximately(cs.SaleUnit.TotalCostUsd, 0.000001m, $"sale cost of {cs.RecipeName}");
        }

        // El margen del reporte incluye a la preparación vendible.
        var margins = await host.Db.Database
            .SqlQuery<Guid>($"SELECT dish_id AS \"Value\" FROM dish_profit_margin")
            .ToListAsync();
        margins.Should().Contain(s.Salsa).And.Contain(s.Pasticho).And.NotContain(s.Carne);
    }

    [Fact]
    public async Task Requirements_tell_how_much_raw_input_yields_one_kilo()
    {
        await using var host = new ApplicationTestHost(_fixture);
        var s = await BuildAsync(host, "A4");

        var req = await host.Mediator.Send(new GetRecipeRequirementsQuery(s.Carne, 1000m));

        req.TargetUnit.Should().Be("g");
        req.Batches.Should().BeApproximately(1000m / 850m, 0.0001m);
        req.Lines.Should().HaveCount(2);
        req.Lines[0].Quantity.Should().BeApproximately(1176.4706m, 0.001m);   // carne cruda
        req.TotalCostUsd.Should().BeApproximately(8.30m / 850m * 1000m, 0.0001m);
        req.Lines[0].HasEnoughStock.Should().BeFalse();                          // solo se compraron 1000 g
    }

    [Fact]
    public async Task Editing_components_and_yield_changes_cost()
    {
        await using var host = new ApplicationTestHost(_fixture);
        var s = await BuildAsync(host, "A5");

        // Sin merma en el tomate: 1000 g * 0.002 = 2.00 en vez de 2.50.
        await host.Mediator.Send(new UpdateComponentCommand(s.Salsa, s.SalsaTomateComponent, 1000m, 0m));
        (await host.Mediator.Send(new GetRecipeCostQuery(s.Salsa))).TotalCostUsd
            .Should().BeApproximately(2.50m, 0.0001m);

        // La tanda en realidad rinde 800 g: el costo por gramo sube.
        await host.Mediator.Send(new UpdateYieldCommand(s.Salsa, 800m));
        (await host.Mediator.Send(new GetRecipeCostQuery(s.Salsa))).CostPerYieldUnit
            .Should().BeApproximately(2.50m / 800m, 0.000001m);

        await host.Mediator.Send(new RemoveComponentCommand(s.Salsa, s.SalsaTomateComponent));
        (await host.Mediator.Send(new GetRecipeCostQuery(s.Salsa))).TotalCostUsd
            .Should().BeApproximately(0.50m, 0.0001m);

        var act = () => host.Mediator.Send(new UpdateYieldCommand(s.Pasticho, 10m));
        await act.Should().ThrowAsync<DomainException>();
    }

    [Fact]
    public async Task Only_sellable_preparations_reach_the_menu_and_can_be_ordered()
    {
        await using var host = new ApplicationTestHost(_fixture);
        var s = await BuildAsync(host, "A6");

        var menu = await host.Mediator.Send(new ListRecipesQuery(
            IncludeSubRecipes: true, OnlyActive: true, OnlyOnMenu: true, OnlySellable: true));
        menu.Should().Contain(r => r.Id == s.Salsa && r.SalePortionLabel == "1 kg");
        menu.Should().Contain(r => r.Id == s.Pasticho);
        menu.Should().NotContain(r => r.Id == s.Carne);

        // Pedido: 2 kg de salsa + 1 pasticho.
        var orderId = (await host.Mediator.Send(new CreateGuestOrderCommand(
            GuestFullName: "Cliente Prueba",
            GuestPhone: "+58 412-555-0199",
            DeliveryType: "pickup",
            Items: [new OrderLineInput(s.Salsa, 2), new OrderLineInput(s.Pasticho, 1)]))).Id;

        var order = await host.Mediator.Send(new GetOrderQuery(orderId));
        order.TotalUsd.Should().Be(20m);                                          // 2*6 + 8

        var items = await host.Db.OrderItems.AsNoTracking()
            .Where(i => i.OrderId == orderId).ToListAsync();
        var salsaItem = items.Single(i => i.DishId == s.Salsa);
        salsaItem.DishNameSnapshot.Should().EndWith("(1 kg)");
        salsaItem.UnitCostUsd.Should().Be(3.30m);                                 // costo congelado
        items.Single(i => i.DishId == s.Pasticho).UnitCostUsd.Should().NotBeNull();

        // La carne guisada no está a la venta: no se puede pedir.
        var act = () => host.Mediator.Send(new CreateGuestOrderCommand(
            GuestFullName: "Cliente Prueba",
            GuestPhone: "+58 412-555-0199",
            DeliveryType: "pickup",
            Items: [new OrderLineInput(s.Carne, 1)]));
        await act.Should().ThrowAsync<Exception>();

        // Retirar la salsa de la venta la saca del menú pero sigue en el pasticho.
        await host.Mediator.Send(new SetSaleTermsCommand(s.Salsa, null, null));
        (await host.Mediator.Send(new ListRecipesQuery(
            IncludeSubRecipes: true, OnlyOnMenu: true, OnlySellable: true)))
            .Should().NotContain(r => r.Id == s.Salsa);
        (await host.Mediator.Send(new GetRecipeCostQuery(s.Pasticho))).TotalCostUsd.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Consumption_view_counts_sale_units_including_packaging()
    {
        await using var host = new ApplicationTestHost(_fixture);
        var s = await BuildAsync(host, "A7");

        var perSale = await host.Db.Database
            .SqlQuery<decimal>($"SELECT quantity_use_unit::numeric(20,6) AS \"Value\" FROM sale_item_ingredient_flat WHERE recipe_id = {s.Salsa} AND ingredient_id = {s.Tomate}")
            .SingleAsync();
        perSale.Should().Be(1250m);

        var envasePerSale = await host.Db.Database
            .SqlQuery<decimal>($"SELECT quantity_use_unit::numeric(20,6) AS \"Value\" FROM sale_item_ingredient_flat WHERE recipe_id = {s.Salsa} AND ingredient_id = {s.Envase}")
            .SingleAsync();
        envasePerSale.Should().Be(1m);

        // El envase de la salsa no aparece en el pasticho; la bandeja sí.
        var pastichoIngredients = await host.Db.Database
            .SqlQuery<Guid>($"SELECT ingredient_id AS \"Value\" FROM sale_item_ingredient_flat WHERE recipe_id = {s.Pasticho}")
            .ToListAsync();
        pastichoIngredients.Should().Contain(s.Bandeja).And.NotContain(s.Envase);
    }

    [Fact]
    public async Task Packaging_rules_and_cycles_are_rejected_with_clear_errors()
    {
        await using var host = new ApplicationTestHost(_fixture);
        var s = await BuildAsync(host, "A8");

        // Empaque en una preparación que no está a la venta.
        var act = () => host.Mediator.Send(new AddIngredientComponentCommand(s.Carne, s.Envase, 1m));
        await act.Should().ThrowAsync<DomainException>();

        // Un plato no puede ser componente.
        var act2 = () => host.Mediator.Send(new AddSubRecipeComponentCommand(s.Salsa, s.Pasticho, 10m));
        await act2.Should().ThrowAsync<DomainException>();

        // Ciclo: la carne usa la salsa, y la salsa intenta usar la carne.
        await host.Mediator.Send(new AddSubRecipeComponentCommand(s.Carne, s.Salsa, 100m));
        var act3 = () => host.Mediator.Send(new AddSubRecipeComponentCommand(s.Salsa, s.Carne, 50m));
        await act3.Should().ThrowAsync<DomainException>();

        // Cambiar el tipo de un insumo. Se usa un contexto nuevo (como en una
        // petición HTTP real) porque la compra registrada con SQL directo cambió
        // la fila después de que este contexto la cargó.
        await using var fresh = new ApplicationTestHost(_fixture);
        await fresh.Mediator.Send(new ChangeIngredientKindCommand(s.Bandeja, "food"));
        (await fresh.Mediator.Send(new GetIngredientQuery(s.Bandeja))).Kind.Should().Be("food");
    }
}
