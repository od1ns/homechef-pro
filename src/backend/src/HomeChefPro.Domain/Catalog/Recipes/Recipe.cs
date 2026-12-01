using HomeChefPro.Domain.Common;

namespace HomeChefPro.Domain.Catalog.Recipes;

public sealed class Recipe : AggregateRoot<Guid>
{
    /// <summary>
    /// Pasada C / Fase 1C-A: tenant root. Default <c>Guid.Empty</c> (sentinel)
    /// hace que EF omita la columna en INSERT y la SQL DEFAULT inserte el
    /// piloto. Fase 2 reemplazara la sentinel por _currentChef.Id.
    /// </summary>
    public Guid ChefId { get; private set; }

    private readonly List<RecipeComponent> _components = [];
    private readonly List<RecipeModifier> _modifiers = [];

    // Etapa 3: etiquetas de dieta/estilo del plato.
    public static readonly IReadOnlySet<string> AllowedTags = new HashSet<string>(StringComparer.Ordinal)
    {
        "vegano", "vegetariano", "picante", "sin_gluten", "sin_lactosa", "nuevo", "popular"
    };

    public string Name { get; private set; } = null!;
    public string? Description { get; private set; }
    public string? Category { get; private set; }
    public bool IsSubRecipe { get; private set; }

    public string? ProcedureMarkdown { get; private set; }

    public decimal? YieldQuantity { get; private set; }
    public YieldUnit? YieldUnit { get; private set; }

    public decimal? SuggestedPriceUsd { get; private set; }
    public decimal? SellingPriceUsd { get; private set; }

    /// <summary>
    /// Solo preparaciones (sub-recetas) vendibles: cuánto se entrega por
    /// <see cref="SellingPriceUsd"/>, en <see cref="YieldUnit"/>. Ejemplo: 1000 con
    /// unidad gramos significa que se vende por kilo.
    /// </summary>
    public decimal? SalePortionQuantity { get; private set; }

    /// <summary>
    /// Se puede pedir desde el menú: todo plato, y toda preparación que tenga
    /// precio y porción de venta.
    /// </summary>
    public bool IsSellable =>
        SellingPriceUsd is > 0 && (!IsSubRecipe || SalePortionQuantity is > 0);

    /// <summary>
    /// Nombre con el que se vende. Para una preparación agrega la porción:
    /// "Salsa de tomate (1 kg)".
    /// </summary>
    public string SaleDisplayName =>
        IsSubRecipe && SalePortionQuantity is { } q && YieldUnit is { } u
            ? $"{Name} ({FormatPortion(q, u)})"
            : Name;

    public int PrepTimeMinutes { get; private set; }
    public string? ImageUrl { get; private set; }

    /// <summary>Etapa 3: etiquetas del plato (vegano, picante, etc.).</summary>
    public string[] Tags { get; private set; } = [];

    public bool IsActive { get; private set; }
    public bool IsOutOfStock { get; private set; }

    public MenuType MenuType { get; private set; }
    public DateTimeOffset? SpecialFrom { get; private set; }
    public DateTimeOffset? SpecialTo { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public IReadOnlyList<RecipeComponent> Components => _components.AsReadOnly();
    public IReadOnlyList<RecipeModifier> Modifiers => _modifiers.AsReadOnly();

    private Recipe() { }

    private Recipe(
        Guid id,
        string name,
        string? description,
        string? category,
        bool isSubRecipe,
        decimal? yieldQuantity,
        YieldUnit? yieldUnit,
        decimal? sellingPriceUsd,
        int prepTimeMinutes,
        MenuType menuType,
        DateTimeOffset? specialFrom,
        DateTimeOffset? specialTo,
        DateTimeOffset now)
    {
        Id = id;
        Name = name;
        Description = description;
        Category = category;
        IsSubRecipe = isSubRecipe;
        YieldQuantity = yieldQuantity;
        YieldUnit = yieldUnit;
        SellingPriceUsd = sellingPriceUsd;
        PrepTimeMinutes = prepTimeMinutes;
        MenuType = menuType;
        SpecialFrom = specialFrom;
        SpecialTo = specialTo;
        IsActive = true;
        IsOutOfStock = false;
        CreatedAt = now;
        UpdatedAt = now;
    }

    public static Recipe CreateDish(
        string name,
        decimal sellingPriceUsd,
        int prepTimeMinutes = 0,
        MenuType menuType = MenuType.Fixed,
        DateTimeOffset? specialFrom = null,
        DateTimeOffset? specialTo = null,
        string? description = null,
        string? category = null,
        TimeProvider? clock = null,
        Guid? id = null)
    {
        ValidateName(name);
        if (sellingPriceUsd <= 0)
            throw new DomainException("Selling price must be positive for a dish.");
        if (prepTimeMinutes < 0)
            throw new DomainException("Prep time cannot be negative.");
        ValidateSpecialWindow(menuType, specialFrom, specialTo);

        var now = (clock ?? TimeProvider.System).GetUtcNow();
        return new Recipe(
            id ?? Guid.NewGuid(),
            name.Trim(),
            string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            string.IsNullOrWhiteSpace(category) ? null : category.Trim(),
            isSubRecipe: false,
            yieldQuantity: null,
            yieldUnit: null,
            sellingPriceUsd: sellingPriceUsd,
            prepTimeMinutes: prepTimeMinutes,
            menuType: menuType,
            specialFrom: specialFrom,
            specialTo: specialTo,
            now: now);
    }

    public static Recipe CreateSubRecipe(
        string name,
        decimal yieldQuantity,
        YieldUnit yieldUnit,
        int prepTimeMinutes = 0,
        string? description = null,
        string? category = null,
        TimeProvider? clock = null,
        Guid? id = null)
    {
        ValidateName(name);
        if (yieldQuantity <= 0)
            throw new DomainException("Sub-recipe yield quantity must be positive.");
        if (prepTimeMinutes < 0)
            throw new DomainException("Prep time cannot be negative.");

        var now = (clock ?? TimeProvider.System).GetUtcNow();
        return new Recipe(
            id ?? Guid.NewGuid(),
            name.Trim(),
            string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            string.IsNullOrWhiteSpace(category) ? null : category.Trim(),
            isSubRecipe: true,
            yieldQuantity: yieldQuantity,
            yieldUnit: yieldUnit,
            sellingPriceUsd: null,
            prepTimeMinutes: prepTimeMinutes,
            menuType: MenuType.Fixed,
            specialFrom: null,
            specialTo: null,
            now: now);
    }

    public RecipeComponent AddIngredient(
        Guid ingredientId,
        decimal quantity,
        string? notes = null,
        int displayOrder = 0,
        TimeProvider? clock = null,
        Guid? id = null,
        decimal wastePct = 0m)
    {
        if (_components.Any(c => c.IngredientId == ingredientId))
            throw new DomainException(
                $"Recipe '{Name}' already contains ingredient {ingredientId}.");

        var component = RecipeComponent.ForIngredient(
            parentRecipeId: Id,
            ingredientId: ingredientId,
            quantity: quantity,
            notes: notes,
            displayOrder: displayOrder,
            clock: clock,
            id: id,
            wastePct: wastePct);
        _components.Add(component);
        // No Touch: trigger SQL maneja updated_at.
        return component;
    }

    public RecipeComponent AddSubRecipe(
        Guid subRecipeId,
        decimal quantity,
        string? notes = null,
        int displayOrder = 0,
        TimeProvider? clock = null,
        Guid? id = null,
        decimal wastePct = 0m)
    {
        if (subRecipeId == Id)
            throw new DomainException("A recipe cannot contain itself.");
        if (_components.Any(c => c.SubRecipeId == subRecipeId))
            throw new DomainException(
                $"Recipe '{Name}' already contains sub-recipe {subRecipeId}.");

        var component = RecipeComponent.ForSubRecipe(
            parentRecipeId: Id,
            subRecipeId: subRecipeId,
            quantity: quantity,
            notes: notes,
            displayOrder: displayOrder,
            clock: clock,
            id: id,
            wastePct: wastePct);
        _components.Add(component);
        // No Touch: trigger SQL maneja updated_at.
        return component;
    }

    public void RemoveComponent(Guid componentId, TimeProvider? clock = null)
    {
        var component = _components.FirstOrDefault(c => c.Id == componentId)
            ?? throw new DomainException($"Component {componentId} not found in recipe '{Name}'.");
        _components.Remove(component);
        Touch(clock);
    }

    public void UpdateSellingPrice(decimal sellingPriceUsd, TimeProvider? clock = null)
    {
        if (IsSubRecipe && SalePortionQuantity is null)
            throw new DomainException(
                "This preparation is not for sale yet: set its sale portion and price together.");
        if (sellingPriceUsd <= 0)
            throw new DomainException("Selling price must be positive.");
        SellingPriceUsd = sellingPriceUsd;
        Touch(clock);
    }

    /// <summary>
    /// Pone a la venta una preparación: por <paramref name="sellingPriceUsd"/> se
    /// entrega <paramref name="salePortionQuantity"/> en la unidad de rendimiento.
    /// </summary>
    public void SetSaleTerms(decimal sellingPriceUsd, decimal salePortionQuantity, TimeProvider? clock = null)
    {
        if (!IsSubRecipe)
            throw new DomainException("Dishes are sold per plate: use the selling price only.");
        if (sellingPriceUsd <= 0)
            throw new DomainException("Selling price must be positive.");
        if (salePortionQuantity <= 0)
            throw new DomainException("Sale portion must be positive.");
        SellingPriceUsd = sellingPriceUsd;
        SalePortionQuantity = salePortionQuantity;
        Touch(clock);
    }

    /// <summary>Deja de vender la preparación; sigue sirviendo como componente.</summary>
    public void ClearSaleTerms(TimeProvider? clock = null)
    {
        if (!IsSubRecipe)
            throw new DomainException("A dish must always have a selling price.");
        SellingPriceUsd = null;
        SalePortionQuantity = null;
        if (MenuType == MenuType.DailySpecial)
        {
            MenuType = MenuType.Fixed;
            SpecialFrom = null;
            SpecialTo = null;
        }
        Touch(clock);
    }

    public void RecordSuggestedPrice(decimal suggestedPriceUsd, TimeProvider? clock = null)
    {
        if (suggestedPriceUsd < 0)
            throw new DomainException("Suggested price cannot be negative.");
        SuggestedPriceUsd = suggestedPriceUsd;
        Touch(clock);
    }

    public void UpdateYield(decimal yieldQuantity, YieldUnit yieldUnit, TimeProvider? clock = null)
    {
        if (!IsSubRecipe)
            throw new DomainException("Dishes (non-sub-recipes) cannot have a yield.");
        if (yieldQuantity <= 0)
            throw new DomainException("Yield quantity must be positive.");
        YieldQuantity = yieldQuantity;
        YieldUnit = yieldUnit;
        Touch(clock);
    }

    public void UpdateProcedure(string? markdown, TimeProvider? clock = null)
    {
        ProcedureMarkdown = string.IsNullOrWhiteSpace(markdown) ? null : markdown;
        Touch(clock);
    }

    public void UpdatePrepTime(int minutes, TimeProvider? clock = null)
    {
        if (minutes < 0)
            throw new DomainException("Prep time cannot be negative.");
        PrepTimeMinutes = minutes;
        Touch(clock);
    }

    public void UpdateImage(string? imageUrl, TimeProvider? clock = null)
    {
        ImageUrl = string.IsNullOrWhiteSpace(imageUrl) ? null : imageUrl.Trim();
        Touch(clock);
    }

    public void MarkOutOfStock(TimeProvider? clock = null)
    {
        IsOutOfStock = true;
        Touch(clock);
    }

    public void MarkBackInStock(TimeProvider? clock = null)
    {
        IsOutOfStock = false;
        Touch(clock);
    }

    public void PromoteToDailySpecial(DateTimeOffset from, DateTimeOffset to, TimeProvider? clock = null)
    {
        if (!IsSellable)
            throw new DomainException("Only sellable recipes can be promoted to daily special.");
        if (from >= to)
            throw new DomainException("Daily special window: 'from' must be before 'to'.");
        MenuType = MenuType.DailySpecial;
        SpecialFrom = from;
        SpecialTo = to;
        Touch(clock);
    }

    public void DemoteToFixedMenu(TimeProvider? clock = null)
    {
        MenuType = MenuType.Fixed;
        SpecialFrom = null;
        SpecialTo = null;
        Touch(clock);
    }

    // ─────────────────────────────────────────────
    // Etapa 2: modificadores de receta
    // ─────────────────────────────────────────────

    public RecipeModifier AddModifier(
        string name,
        int defaultQty = 0,
        int minQty = 0,
        int maxQty = 1,
        decimal priceDeltaUsd = 0m,
        int displayOrder = 0,
        TimeProvider? clock = null,
        Guid? id = null)
    {
        if (IsSubRecipe)
            throw new DomainException("Las sub-recetas no pueden tener modificadores.");
        var modifier = RecipeModifier.Create(
            recipeId: Id,
            name: name,
            defaultQty: defaultQty,
            minQty: minQty,
            maxQty: maxQty,
            priceDeltaUsd: priceDeltaUsd,
            displayOrder: displayOrder,
            clock: clock,
            id: id);
        _modifiers.Add(modifier);
        return modifier;
    }

    public void UpdateModifier(
        Guid modifierId,
        string name,
        int defaultQty,
        int minQty,
        int maxQty,
        decimal priceDeltaUsd,
        int displayOrder,
        TimeProvider? clock = null)
    {
        var modifier = _modifiers.FirstOrDefault(m => m.Id == modifierId)
            ?? throw new DomainException($"Modificador {modifierId} no encontrado en la receta '{Name}'.");
        modifier.Update(name, defaultQty, minQty, maxQty, priceDeltaUsd, displayOrder, clock);
        Touch(clock);
    }

    public void RemoveModifier(Guid modifierId, TimeProvider? clock = null)
    {
        var modifier = _modifiers.FirstOrDefault(m => m.Id == modifierId)
            ?? throw new DomainException($"Modificador {modifierId} no encontrado en la receta '{Name}'.");
        modifier.Deactivate(clock);
        Touch(clock);
    }

    /// <summary>
    /// Etapa 3: reemplaza las etiquetas del plato.
    /// Solo se aceptan valores de <see cref="AllowedTags"/>.
    /// </summary>
    public void UpdateTags(IEnumerable<string> tags, TimeProvider? clock = null)
    {
        var normalized = tags
            .Select(t => t.Trim().ToLowerInvariant())
            .Where(t => t.Length > 0)
            .Distinct()
            .ToArray();

        var invalid = normalized.Where(t => !AllowedTags.Contains(t)).ToArray();
        if (invalid.Length > 0)
            throw new DomainException(
                $"Tags no válidos: {string.Join(", ", invalid)}. " +
                $"Valores permitidos: {string.Join(", ", AllowedTags)}.");

        Tags = normalized;
        Touch(clock);
    }

    public void Deactivate(TimeProvider? clock = null)
    {
        IsActive = false;
        Touch(clock);
    }

    public void Activate(TimeProvider? clock = null)
    {
        IsActive = true;
        Touch(clock);
    }

    public bool IsOnMenuAt(DateTimeOffset at) =>
        IsActive
        && IsSellable
        && !IsOutOfStock
        && (MenuType == MenuType.Fixed
            || (SpecialFrom is { } f && SpecialTo is { } t && at >= f && at < t));

    /// <summary>"1000 g" se muestra como "1 kg"; "1500 ml" como "1.5 L".</summary>
    public static string FormatPortion(decimal quantity, YieldUnit unit)
    {
        static string N(decimal v) =>
            decimal.Round(v, 3).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

        return unit switch
        {
            Recipes.YieldUnit.Gram => quantity >= 1000m ? $"{N(quantity / 1000m)} kg" : $"{N(quantity)} g",
            Recipes.YieldUnit.Milliliter => quantity >= 1000m ? $"{N(quantity / 1000m)} L" : $"{N(quantity)} ml",
            Recipes.YieldUnit.Portion => quantity == 1m ? "1 porción" : $"{N(quantity)} porciones",
            _ => quantity == 1m ? "1 unidad" : $"{N(quantity)} unidades",
        };
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("Recipe name is required.");
        if (name.Length > 200)
            throw new DomainException("Recipe name must be at most 200 characters.");
    }

    private static void ValidateSpecialWindow(MenuType menuType, DateTimeOffset? from, DateTimeOffset? to)
    {
        if (menuType != MenuType.DailySpecial) return;
        if (from is null || to is null)
            throw new DomainException("Daily specials require both 'from' and 'to'.");
        if (from >= to)
            throw new DomainException("Daily special window: 'from' must be before 'to'.");
    }

    private void Touch(TimeProvider? clock) =>
        UpdatedAt = (clock ?? TimeProvider.System).GetUtcNow();
}
