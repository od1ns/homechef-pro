-- =====================================================================
-- HomeChef Pro - Preparaciones vendibles, merma y empaque
-- =====================================================================
-- Este archivo es idempotente: se puede ejecutar sobre una base nueva
-- (después de 00..22) o sobre una base ya existente para actualizarla.
--
-- Qué agrega:
--   1. Preparaciones vendibles: una sub-receta (salsa, carne mechada...)
--      puede venderse sola. Se define un precio y una "porción de venta"
--      expresada en la unidad de rendimiento (ej. 1000 g = 1 kg).
--   2. Merma por componente: porcentaje del componente que se pierde al
--      limpiar/pelar/cocinar. La cantidad de la receta es la cantidad
--      NETA (lo que entra a la olla); el costo y el consumo usan la
--      cantidad BRUTA = neta / (1 - merma/100).
--   3. Empaque: un insumo puede ser de tipo 'packaging' (envase, bolsa,
--      etiqueta). Se compra y se lleva en inventario igual que cualquier
--      insumo. En un plato cuenta por plato. En una preparación cuenta
--      por unidad de venta y NO se traslada a los platos que la usan.
--   4. Costo unitario congelado en cada línea de pedido, para que la
--      ganancia histórica no cambie cuando cambian los precios de compra.
--
-- Definiciones de costo (deben coincidir con RecipeCostCalculator en C#):
--   * Tanda de una preparación = suma de sus componentes de comida.
--   * Costo por unidad de rendimiento = costo de la tanda / rendimiento.
--   * Unidad de venta de un plato = 1 plato (comida + empaque del plato).
--   * Unidad de venta de una preparación =
--         costo por unidad de rendimiento * porción de venta + su empaque.
-- =====================================================================

-- ---------------------------------------------------------------------
-- 1. Insumos: tipo (comida | empaque)
-- ---------------------------------------------------------------------
ALTER TABLE ingredients
    ADD COLUMN IF NOT EXISTS kind VARCHAR(12) NOT NULL DEFAULT 'food';

ALTER TABLE ingredients DROP CONSTRAINT IF EXISTS ingredient_kind_valid;
ALTER TABLE ingredients ADD  CONSTRAINT ingredient_kind_valid
    CHECK (kind IN ('food', 'packaging'));

COMMENT ON COLUMN ingredients.kind IS
'food = materia prima comestible; packaging = empaque (envase, bolsa, etiqueta)';

-- ---------------------------------------------------------------------
-- 2. Recetas: porción de venta para preparaciones vendibles
-- ---------------------------------------------------------------------
ALTER TABLE recipes
    ADD COLUMN IF NOT EXISTS sale_portion_quantity NUMERIC(12,4);

ALTER TABLE recipes DROP CONSTRAINT IF EXISTS recipe_sale_portion_valid;
ALTER TABLE recipes ADD  CONSTRAINT recipe_sale_portion_valid CHECK (
    sale_portion_quantity IS NULL
    OR (is_sub_recipe = TRUE AND sale_portion_quantity > 0)
);

-- Una preparación con precio debe decir cuánto se entrega por ese precio,
-- y una porción de venta sin precio no tiene sentido.
ALTER TABLE recipes DROP CONSTRAINT IF EXISTS recipe_sub_sale_terms_complete;
ALTER TABLE recipes ADD  CONSTRAINT recipe_sub_sale_terms_complete CHECK (
    is_sub_recipe = FALSE
    OR ((selling_price_usd IS NULL) = (sale_portion_quantity IS NULL))
);

ALTER TABLE recipes DROP CONSTRAINT IF EXISTS recipe_price_positive;
ALTER TABLE recipes ADD  CONSTRAINT recipe_price_positive CHECK (
    selling_price_usd IS NULL OR selling_price_usd > 0
);

COMMENT ON COLUMN recipes.is_sub_recipe IS
'TRUE = preparación reutilizable como componente (puede además venderse sola si tiene precio); FALSE = plato final';
COMMENT ON COLUMN recipes.sale_portion_quantity IS
'Solo preparaciones vendibles: cantidad (en yield_unit) que se entrega por selling_price_usd. Ej. 1000 con yield_unit=g => se vende por kg';

-- ---------------------------------------------------------------------
-- 3. Componentes: merma
-- ---------------------------------------------------------------------
ALTER TABLE recipe_components
    ADD COLUMN IF NOT EXISTS waste_pct NUMERIC(5,2) NOT NULL DEFAULT 0;

ALTER TABLE recipe_components DROP CONSTRAINT IF EXISTS component_waste_valid;
ALTER TABLE recipe_components ADD  CONSTRAINT component_waste_valid
    CHECK (waste_pct >= 0 AND waste_pct < 100);

COMMENT ON COLUMN recipe_components.quantity IS
'Cantidad NETA requerida (lo que realmente entra a la preparación), en use_unit del insumo o yield_unit de la sub-receta';
COMMENT ON COLUMN recipe_components.waste_pct IS
'Porcentaje que se pierde al limpiar/pelar/cocinar. Cantidad bruta = quantity / (1 - waste_pct/100)';

-- ---------------------------------------------------------------------
-- 4. Líneas de pedido: costo unitario congelado
-- ---------------------------------------------------------------------
ALTER TABLE order_items
    ADD COLUMN IF NOT EXISTS unit_cost_usd NUMERIC(12,4);

ALTER TABLE order_items DROP CONSTRAINT IF EXISTS order_item_cost_nonneg;
ALTER TABLE order_items ADD  CONSTRAINT order_item_cost_nonneg
    CHECK (unit_cost_usd IS NULL OR unit_cost_usd >= 0);

COMMENT ON COLUMN order_items.unit_cost_usd IS
'Costo por unidad vendida al momento del pedido (comida + empaque). NULL en pedidos anteriores a esta columna';

-- =====================================================================
-- Vistas
-- =====================================================================

-- ---------------------------------------------------------------------
-- recipe_ingredient_flat
-- Insumos hoja necesarios para UNA tanda (preparación) o UN plato.
--   * Aplica la merma de cada componente en cada nivel.
--   * El empaque de una preparación no forma parte de su tanda, así que
--     se excluye tanto en la raíz como al descender.
--   * El empaque de un plato sí cuenta (va en cada plato).
-- ---------------------------------------------------------------------
CREATE OR REPLACE VIEW recipe_ingredient_flat AS
WITH RECURSIVE expanded AS (
    SELECT
        rc.parent_recipe_id                                        AS root_recipe_id,
        rc.ingredient_id,
        rc.sub_recipe_id,
        (rc.quantity / (1 - rc.waste_pct / 100.0))::numeric        AS scaled_quantity,
        ARRAY[rc.parent_recipe_id]                                 AS visited_path,
        0                                                          AS depth
    FROM recipe_components rc
    JOIN recipes          root ON root.id = rc.parent_recipe_id
    LEFT JOIN ingredients i    ON i.id = rc.ingredient_id
    WHERE NOT (root.is_sub_recipe = TRUE AND COALESCE(i.kind, 'food') = 'packaging')

    UNION ALL

    SELECT
        e.root_recipe_id,
        child.ingredient_id,
        child.sub_recipe_id,
        (child.quantity / (1 - child.waste_pct / 100.0))
            * (e.scaled_quantity / NULLIF(sub.yield_quantity, 0))  AS scaled_quantity,
        e.visited_path || child.parent_recipe_id,
        e.depth + 1
    FROM expanded e
    JOIN recipes            sub   ON sub.id = e.sub_recipe_id AND sub.is_sub_recipe = TRUE
    JOIN recipe_components  child ON child.parent_recipe_id = sub.id
    LEFT JOIN ingredients   ci    ON ci.id = child.ingredient_id
    WHERE e.sub_recipe_id IS NOT NULL
      AND NOT (sub.id = ANY(e.visited_path))
      AND e.depth < 10
      AND COALESCE(ci.kind, 'food') <> 'packaging'
)
SELECT
    root_recipe_id,
    ingredient_id,
    SUM(scaled_quantity) AS total_quantity_use_unit
FROM expanded
WHERE ingredient_id IS NOT NULL
GROUP BY root_recipe_id, ingredient_id;

COMMENT ON VIEW recipe_ingredient_flat IS
'Insumos hoja por tanda (preparación) o por plato, con merma aplicada. Excluye el empaque de las preparaciones.';

-- ---------------------------------------------------------------------
-- sale_item_ingredient_flat
-- Insumos hoja necesarios para UNA unidad de venta de cada receta
-- vendible (plato o preparación con precio).
-- ---------------------------------------------------------------------
CREATE OR REPLACE VIEW sale_item_ingredient_flat AS
SELECT recipe_id, ingredient_id, SUM(quantity_use_unit) AS quantity_use_unit
FROM (
    -- Platos: un plato = una unidad de venta
    SELECT rif.root_recipe_id AS recipe_id,
           rif.ingredient_id,
           rif.total_quantity_use_unit AS quantity_use_unit
    FROM recipe_ingredient_flat rif
    JOIN recipes r ON r.id = rif.root_recipe_id
    WHERE r.is_sub_recipe = FALSE

    UNION ALL

    -- Preparaciones vendibles: la tanda escalada a la porción de venta
    SELECT r.id,
           rif.ingredient_id,
           rif.total_quantity_use_unit * (r.sale_portion_quantity / NULLIF(r.yield_quantity, 0))
    FROM recipes r
    JOIN recipe_ingredient_flat rif ON rif.root_recipe_id = r.id
    WHERE r.is_sub_recipe = TRUE
      AND r.selling_price_usd IS NOT NULL
      AND r.sale_portion_quantity IS NOT NULL

    UNION ALL

    -- ... más el empaque propio de la preparación (por unidad de venta)
    SELECT r.id,
           rc.ingredient_id,
           rc.quantity / (1 - rc.waste_pct / 100.0)
    FROM recipes r
    JOIN recipe_components rc ON rc.parent_recipe_id = r.id
    JOIN ingredients       i  ON i.id = rc.ingredient_id AND i.kind = 'packaging'
    WHERE r.is_sub_recipe = TRUE
      AND r.selling_price_usd IS NOT NULL
      AND r.sale_portion_quantity IS NOT NULL
) parts
GROUP BY recipe_id, ingredient_id;

COMMENT ON VIEW sale_item_ingredient_flat IS
'Insumos hoja (comida y empaque) por unidad de venta de cada receta vendible.';

-- ---------------------------------------------------------------------
-- sale_item_cost_usd
-- Costo por unidad de venta, separado en comida y empaque.
-- ---------------------------------------------------------------------
CREATE OR REPLACE VIEW sale_item_cost_usd AS
SELECT
    r.id                                                                    AS recipe_id,
    r.name,
    r.is_sub_recipe,
    r.is_active,
    r.selling_price_usd,
    r.sale_portion_quantity,
    r.yield_unit,
    COALESCE(SUM(f.quantity_use_unit * i.avg_cost_per_use_unit_usd)
             FILTER (WHERE i.kind = 'food'), 0)                             AS food_cost_usd,
    COALESCE(SUM(f.quantity_use_unit * i.avg_cost_per_use_unit_usd)
             FILTER (WHERE i.kind = 'packaging'), 0)                        AS packaging_cost_usd,
    COALESCE(SUM(f.quantity_use_unit * i.avg_cost_per_use_unit_usd), 0)     AS total_cost_usd
FROM recipes r
LEFT JOIN sale_item_ingredient_flat f ON f.recipe_id = r.id
LEFT JOIN ingredients               i ON i.id = f.ingredient_id
WHERE r.selling_price_usd IS NOT NULL
  AND (r.is_sub_recipe = FALSE OR r.sale_portion_quantity IS NOT NULL)
GROUP BY r.id, r.name, r.is_sub_recipe, r.is_active, r.selling_price_usd,
         r.sale_portion_quantity, r.yield_unit;

COMMENT ON VIEW sale_item_cost_usd IS
'Costo USD por unidad de venta (plato o porción de preparación), con comida y empaque separados.';

-- ---------------------------------------------------------------------
-- dish_profit_margin
-- Ahora incluye también las preparaciones vendibles. Mismas columnas.
-- ---------------------------------------------------------------------
CREATE OR REPLACE VIEW dish_profit_margin AS
SELECT
    s.recipe_id                                                     AS dish_id,
    s.name,
    s.selling_price_usd,
    s.total_cost_usd,
    (s.selling_price_usd - s.total_cost_usd)                        AS gross_profit_usd,
    CASE
        WHEN s.selling_price_usd > 0
        THEN ((s.selling_price_usd - s.total_cost_usd) / s.selling_price_usd) * 100
        ELSE 0
    END                                                             AS gross_margin_pct,
    CASE
        WHEN s.total_cost_usd > 0
        THEN (s.selling_price_usd / s.total_cost_usd)
        ELSE NULL
    END                                                             AS price_to_cost_ratio
FROM sale_item_cost_usd s
WHERE s.is_active = TRUE;

COMMENT ON VIEW dish_profit_margin IS
'Margen bruto por artículo vendible (platos y preparaciones con precio): precio de venta - costo actual.';

-- ---------------------------------------------------------------------
-- ingredient_daily_consumption
-- Usa los insumos por unidad de venta (incluye empaque y merma).
-- ---------------------------------------------------------------------
CREATE OR REPLACE VIEW ingredient_daily_consumption AS
SELECT
    o.created_at::date                                          AS sale_date,
    f.ingredient_id,
    SUM(f.quantity_use_unit * oi.quantity)                      AS qty_consumed_use_unit
FROM orders o
JOIN order_items               oi ON oi.order_id = o.id
JOIN sale_item_ingredient_flat f  ON f.recipe_id = oi.dish_id
WHERE o.status = 'delivered'
  AND o.created_at >= NOW() - INTERVAL '90 days'
GROUP BY o.created_at::date, f.ingredient_id;

-- ---------------------------------------------------------------------
-- sales_daily_summary
-- La ganancia usa el costo congelado en el pedido; si el pedido es
-- anterior a esa columna, usa el costo actual como aproximación.
-- ---------------------------------------------------------------------
CREATE OR REPLACE VIEW sales_daily_summary AS
SELECT
    o.created_at::date                                      AS sale_date,
    COUNT(DISTINCT o.id)                                    AS orders_count,
    SUM(o.total_usd)                                        AS revenue_usd,
    SUM(o.total_usd - COALESCE(item_cost.cost_usd, 0))      AS gross_profit_usd
FROM orders o
LEFT JOIN LATERAL (
    SELECT SUM(COALESCE(oi.unit_cost_usd, s.total_cost_usd, 0) * oi.quantity) AS cost_usd
    FROM order_items oi
    LEFT JOIN sale_item_cost_usd s ON s.recipe_id = oi.dish_id
    WHERE oi.order_id = o.id
) item_cost ON TRUE
WHERE o.status = 'delivered'
  AND o.created_at >= NOW() - INTERVAL '90 days'
GROUP BY o.created_at::date
ORDER BY sale_date DESC;
