# Costeo de recetas: preparaciones vendibles, merma y empaque

Vigente desde el 1 de diciembre de 2026 (archivo de esquema
`src\database\schema\23_sellable_preparations.sql`).

## 1. Conceptos

| Concepto | Qué es | Ejemplo |
|---|---|---|
| **Insumo de comida** | Materia prima que se compra. Su costo es el promedio ponderado de las compras registradas. | Tomate, carne molida cruda |
| **Insumo de empaque** | Envase, bolsa, etiqueta. Se compra y se lleva en inventario igual que la comida, pero se costea por unidad vendida. | Envase de 1 kg, bandeja de aluminio |
| **Preparación (sub-receta)** | Algo que se cocina por tandas y se usa dentro de otras recetas. Tiene un **rendimiento**: cuánto queda listo por tanda. Puede además venderse sola. | Salsa de tomate, carne molida guisada, carne mechada |
| **Plato** | Lo que se vende por unidad. Puede llevar insumos y preparaciones. | Pasticho |
| **Merma** | Porcentaje de un componente que se pierde al limpiar, pelar o cocinar. | Tomate: 20 % |
| **Porción de venta** | Cuánto de una preparación se entrega por su precio, en la unidad de rendimiento. | 1000 g = se vende por kilo |

## 2. Fórmulas

```
cantidad bruta de un componente = cantidad neta / (1 - merma / 100)

costo de una línea de insumo      = cantidad bruta * costo promedio del insumo
costo de una línea de preparación = cantidad bruta * (comida de la tanda / rendimiento)

tanda de una preparación = suma de sus líneas de comida   (su empaque NO entra)
costo por unidad de rendimiento = tanda / rendimiento

plato = líneas de comida + líneas de empaque del plato

unidad de venta de una preparación =
      costo por unidad de rendimiento * porción de venta
    + líneas de empaque de la preparación
```

Reglas que se derivan de lo anterior:

- La cantidad que se escribe en la receta es la **neta** (lo que entra a la
  olla). Con merma, el sistema costea y descuenta la cantidad **bruta**.
- El empaque de una preparación se indica **por unidad de venta** y solo
  cuenta cuando la preparación se vende sola. No se suma al costo de los
  platos que la usan.
- Si cambia el precio de compra de un insumo, o el rendimiento de una
  preparación, cambia el costo de todas las recetas que dependen de ella.
- Un insumo sin compras registradas tiene costo 0. El panel lo avisa en rojo
  ("El costo está incompleto").

## 3. Ejemplo: pasticho con salsa y carne

| Receta | Línea | Cálculo | Costo |
|---|---|---|---|
| Salsa de tomate (rinde 1000 g) | Tomate, 1000 g netos, merma 20 % | 1250 g × $0,002 | $2,50 |
| | Cebolla 200 g | × $0,0015 | $0,30 |
| | Aceite 50 ml | × $0,004 | $0,20 |
| | **Tanda** | | **$3,00** → $0,003 por gramo |
| Salsa vendida por kilo a $6,00 | Comida: 1000 g × $0,003 | | $3,00 |
| | Empaque: envase $0,25 + etiqueta $0,05 | | $0,30 |
| | **Costo por kilo vendido** | | **$3,30** (margen 45 %) |
| Carne guisada (rinde 850 g) | Carne cruda 1000 g + cebolla 200 g | | $8,30 → $0,009765 por gramo |
| Pasticho (1 plato, $8,00) | Pasta 100 g + queso 60 g | | $0,90 |
| | Salsa 150 g × $0,003 | | $0,45 |
| | Carne guisada 120 g × $0,009765 | | $1,17 |
| | Bandeja de aluminio | | $0,30 |
| | **Costo por plato** | | **$2,82** (margen 64,7 %) |

"¿Cuánto necesito para obtener 1 kg de carne guisada?": 1000 ÷ 850 = 1,176
tandas → 1176,47 g de carne cruda y 235,29 g de cebolla, $9,76.

## 4. Cómo se usa en el panel administrativo

1. **Crear el empaque.** Menú lateral "Inventario" → botón "Nuevo insumo" →
   en "Tipo" elegir "Empaque (envase, bolsa, etiqueta)". Luego abrir el insumo
   y registrar una compra para que tenga costo.
2. **Crear la preparación.** Menú lateral "Menú y recetas" → botón "Nueva
   preparación" (arriba a la derecha) → nombre y rendimiento de una tanda.
3. **Agregar componentes.** En la pantalla de la preparación, botón "Agregar"
   → pestaña "Insumo" → elegir el insumo, escribir "Cantidad neta" y, si
   aplica, "Merma %".
4. **Corregir el rendimiento real.** Tarjeta "Rendimiento de una tanda" →
   escribir cuánto pesó la tanda ya lista → botón "Guardar rendimiento".
5. **Venderla sola (opcional).** Tarjeta "Venta directa" → activar el
   interruptor → "Porción de venta" (1000 = por kilo) y "Precio de esa
   porción" → botón "Guardar venta". Después, botón "Agregar" → pestaña
   "Empaque" para sumar el envase y la etiqueta.
6. **Usarla en un plato.** En la pantalla del plato, botón "Agregar" →
   pestaña "Preparación" → elegir la preparación y la cantidad que lleva un
   plato.
7. **Ver el costo.** Columna derecha "Costo en cascada". Cada preparación del
   desglose se puede tocar para ver de qué está hecha.
8. **Planificar producción.** Tarjeta "¿Cuánto necesito?" → escribir la
   cantidad deseada → botón "Calcular".

## 5. Dónde está cada cosa en el código

| Tema | Archivo |
|---|---|
| Cálculo (única fuente en el servidor) | `src\backend\src\HomeChefPro.Domain\Catalog\Recipes\Services\RecipeCostCalculator.cs` |
| Columnas y vistas SQL (reportes) | `src\database\schema\23_sellable_preparations.sql` |
| Pantalla del panel | `src\frontend\admin_web\lib\screens\recipe_editor_screen.dart` |
| Pruebas de la calculadora | `src\backend\tests\HomeChefPro.Domain.Tests\Catalog\SellablePreparationCostTests.cs` |
| Pruebas contra base real (incluye "C# y SQL dan lo mismo") | `src\backend\tests\HomeChefPro.Api.IntegrationTests\Application\SellablePreparationFlowTests.cs` |

Las vistas SQL (`recipe_full_cost_usd`, `sale_item_cost_usd`,
`dish_profit_margin`) repiten las mismas fórmulas para los reportes. La prueba
`Sql_views_and_csharp_calculator_agree` falla si alguna de las dos cambia y la
otra no.

## 6. Lo que este costeo no incluye

- Mano de obra, gas, electricidad y otros gastos fijos.
- Descuento automático de inventario al vender: el consumo se sigue
  calculando a partir de los pedidos entregados (vista
  `ingredient_daily_consumption`), no se resta de la existencia.
- Costo de los modificadores que elige el cliente ("extra queso").
