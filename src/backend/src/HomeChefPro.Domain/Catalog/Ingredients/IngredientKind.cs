using HomeChefPro.Domain.Common;

namespace HomeChefPro.Domain.Catalog.Ingredients;

public enum IngredientKind
{
    [DbValue("food")]      Food,
    [DbValue("packaging")] Packaging,
}
