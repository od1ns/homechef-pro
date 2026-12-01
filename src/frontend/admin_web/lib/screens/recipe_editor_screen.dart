import 'dart:async';

import 'package:file_picker/file_picker.dart';
import 'package:flutter/material.dart';
import 'package:homechef_shared/homechef_shared.dart';

class RecipeEditorScreen extends StatefulWidget {
  final HcpApi api;
  final String recipeId;
  const RecipeEditorScreen({super.key, required this.api, required this.recipeId});

  @override
  State<RecipeEditorScreen> createState() => _RecipeEditorScreenState();
}

class _RecipeEditorScreenState extends State<RecipeEditorScreen> {
  Recipe? _recipe;
  RecipeCost? _cost;
  Map<String, IngredientSummary> _ingredientsById = const {};
  Map<String, RecipeSummary> _recipesById = const {};
  bool _busy = true;
  String? _error;
  final _priceCtrl = TextEditingController();
  Timer? _priceDebounce;

  @override
  void initState() {
    super.initState();
    _load();
  }

  @override
  void dispose() {
    _priceDebounce?.cancel();
    super.dispose();
  }

  Future<void> _load() async {
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final recipeF = widget.api.adminGetRecipe(widget.recipeId);
      final costF = widget.api.adminGetRecipeCost(widget.recipeId);
      final ingF = widget.api.adminListIngredients(onlyActive: true);
      final allRecipesF = widget.api.adminListRecipes(includeSubRecipes: true);

      final recipe = await recipeF;
      final cost = await costF;
      final ingredients = await ingF;
      final allRecipes = await allRecipesF;

      _priceCtrl.text = recipe.sellingPriceUsd?.toStringAsFixed(2) ?? '';
      if (mounted) {
        setState(() {
          _recipe = recipe;
          _cost = cost;
          _ingredientsById = {for (final i in ingredients) i.id: i};
          _recipesById = {for (final r in allRecipes) r.id: r};
          _busy = false;
        });
      }
    } on ApiException catch (e) {
      if (mounted) {
        setState(() {
          _error = e.message;
          _busy = false;
        });
      }
    }
  }

  void _onPriceChanged(String value) {
    _priceDebounce?.cancel();
    _priceDebounce = Timer(const Duration(milliseconds: 800), () async {
      final parsed = double.tryParse(value.trim());
      if (parsed == null || parsed <= 0) return;
      try {
        await widget.api.adminUpdateSellingPrice(widget.recipeId, parsed);
        await _load();
      } on ApiException catch (e) {
        _toast(e.message);
      }
    });
  }

  Future<void> _toggleStock(bool outOfStock) async {
    try {
      await widget.api.adminToggleOutOfStock(widget.recipeId, outOfStock);
      await _load();
    } on ApiException catch (e) {
      _toast(e.message);
    }
  }

  /// Etapa 1: subir foto del plato. Abre file picker, lee bytes, sube al
  /// backend, recarga la receta con el nuevo imageUrl.
  Future<void> _uploadImage() async {
    final result = await FilePicker.platform.pickFiles(
      type: FileType.image,
      withData: true,
      allowMultiple: false,
    );
    if (result == null || result.files.isEmpty) return;
    final file = result.files.first;
    if (file.bytes == null) {
      _toast('No se pudo leer el archivo.');
      return;
    }
    final ext = (file.extension ?? 'jpg').toLowerCase();
    final contentType = ext == 'png'
        ? 'image/png'
        : (ext == 'webp' ? 'image/webp' : 'image/jpeg');

    setState(() => _busy = true);
    try {
      await widget.api.adminUploadRecipeImage(
        recipeId: widget.recipeId,
        bytes: file.bytes!,
        filename: file.name,
        contentType: contentType,
      );
      await _load();
    } on ApiException catch (e) {
      setState(() {
        _error = e.message;
        _busy = false;
      });
    } catch (e) {
      setState(() {
        _error = '$e';
        _busy = false;
      });
    }
  }

  Future<void> _addComponent() async {
    final recipe = _recipe!;
    final all = _ingredientsById.values.where((i) => !i.isPackaging).toList()
      ..sort((a, b) => a.name.compareTo(b.name));
    final packaging = _ingredientsById.values.where((i) => i.isPackaging).toList()
      ..sort((a, b) => a.name.compareTo(b.name));
    final allSubs = _recipesById.values
        .where((r) => r.isSubRecipe && r.id != widget.recipeId)
        .toList()
      ..sort((a, b) => a.name.compareTo(b.name));

    await showDialog<void>(
      context: context,
      builder: (ctx) => _AddComponentDialog(
        ingredients: all,
        packaging: packaging,
        subRecipes: allSubs,
        // En una preparación el empaque se cuenta por unidad de venta, así
        // que primero tiene que estar a la venta.
        packagingBlockedReason: recipe.isSubRecipe && !recipe.isSellable
            ? 'Esta preparación no está a la venta. Activa "Venta directa" '
                '(precio y porción) para poder agregarle empaque.'
            : null,
        packagingHint: recipe.isSubRecipe
            ? 'Cantidad por cada unidad de venta '
                '(${recipe.salePortionLabel ?? 'porción'}).'
            : 'Cantidad por cada plato.',
        onAddIngredient: (id, qty, notes, wastePct) async {
          await widget.api.adminAddIngredientComponent(
            recipeId: widget.recipeId,
            ingredientId: id,
            quantity: qty,
            notes: notes,
            wastePct: wastePct,
          );
        },
        onAddSubRecipe: (id, qty, notes, wastePct) async {
          await widget.api.adminAddSubRecipeComponent(
            recipeId: widget.recipeId,
            subRecipeId: id,
            quantity: qty,
            notes: notes,
            wastePct: wastePct,
          );
        },
      ),
    );
    await _load();
  }

  Future<void> _editComponent(
      RecipeComponent comp, String name, String unit, bool isPackaging) async {
    await showDialog<void>(
      context: context,
      builder: (_) => _EditComponentDialog(
        name: name,
        unit: unit,
        isPackaging: isPackaging,
        initial: comp,
        onSave: (qty, wastePct, notes) => widget.api.adminUpdateComponent(
          recipeId: widget.recipeId,
          componentId: comp.id,
          quantity: qty,
          wastePct: wastePct,
          notes: notes,
        ),
      ),
    );
    await _load();
  }

  Future<void> _removeComponent(RecipeComponent comp, String name) async {
    final ok = await showDialog<bool>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: const Text('Quitar componente'),
        content: Text('¿Quitar "$name" de esta receta?'),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(ctx, false),
            child: const Text('Cancelar'),
          ),
          FilledButton(
            onPressed: () => Navigator.pop(ctx, true),
            child: const Text('Quitar'),
          ),
        ],
      ),
    );
    if (ok != true) return;
    try {
      await widget.api.adminRemoveComponent(
        recipeId: widget.recipeId,
        componentId: comp.id,
      );
    } on ApiException catch (e) {
      _toast(e.message);
    }
    await _load();
  }

  Future<void> _saveYield(double yieldQuantity) async {
    try {
      await widget.api.adminUpdateYield(widget.recipeId, yieldQuantity);
      await _load();
    } on ApiException catch (e) {
      _toast(e.message);
    }
  }

  Future<void> _saveSaleTerms(double? price, double? portion) async {
    try {
      await widget.api.adminSetSaleTerms(
        widget.recipeId,
        sellingPriceUsd: price,
        salePortionQuantity: portion,
      );
      await _load();
    } on ApiException catch (e) {
      _toast(e.message);
    }
  }

  /// Una fila de la lista de componentes, con editar y quitar.
  Widget _componentTile(RecipeComponent comp) {
    final ing =
        comp.ingredientId != null ? _ingredientsById[comp.ingredientId] : null;
    final sub = comp.subRecipeId != null ? _recipesById[comp.subRecipeId] : null;
    final isPackaging = ing?.isPackaging ?? false;
    final name = comp.ingredientId != null
        ? ing?.name ?? '(insumo inactivo)'
        : sub?.name ?? '(preparación inactiva)';
    final unit =
        comp.ingredientId != null ? ing?.useUnit ?? '' : sub?.yieldUnit ?? '';
    final unitText = unitLabel(unit);

    final parts = <String>[
      '${fmtQty(comp.quantity)} $unitText',
      if (comp.wastePct > 0)
        'merma ${fmtQty(comp.wastePct)} % → se consumen '
            '${fmtQty(comp.grossQuantity)} $unitText',
      if (comp.notes != null && comp.notes!.isNotEmpty) comp.notes!,
    ];

    return Card(
      child: ListTile(
        leading: Icon(isPackaging
            ? Icons.inventory_2_outlined
            : comp.ingredientId != null
                ? Icons.eco_outlined
                : Icons.layers_outlined),
        title: Text(name),
        subtitle: Text(parts.join(' · ')),
        trailing: Row(
          mainAxisSize: MainAxisSize.min,
          children: [
            IconButton(
              icon: const Icon(Icons.edit_outlined, size: 20),
              tooltip: 'Editar cantidad y merma',
              onPressed: () => _editComponent(comp, name, unit, isPackaging),
            ),
            IconButton(
              icon: const Icon(Icons.delete_outline, size: 20),
              tooltip: 'Quitar',
              onPressed: () => _removeComponent(comp, name),
            ),
          ],
        ),
      ),
    );
  }

  void _toast(String message) =>
      ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(message)));
  // ── Etapa 2: Modificadores ────────────────────────────────────────

  Future<void> _addModifier(Recipe r) async {
    await showDialog<void>(
      context: context,
      builder: (_) => _ModifierDialog(
        recipeName: r.name,
        onSave: (name, defQty, minQty, maxQty, delta, order) async {
          await widget.api.adminCreateModifier(
            recipeId: widget.recipeId,
            name: name,
            defaultQty: defQty,
            minQty: minQty,
            maxQty: maxQty,
            priceDeltaUsd: delta,
            displayOrder: order,
          );
        },
      ),
    );
    await _load();
  }

  Future<void> _editModifier(Recipe r, RecipeModifier mod) async {
    await showDialog<void>(
      context: context,
      builder: (_) => _ModifierDialog(
        recipeName: r.name,
        initial: mod,
        onSave: (name, defQty, minQty, maxQty, delta, order) async {
          await widget.api.adminUpdateModifier(
            recipeId: widget.recipeId,
            modifierId: mod.id,
            name: name,
            defaultQty: defQty,
            minQty: minQty,
            maxQty: maxQty,
            priceDeltaUsd: delta,
            displayOrder: order,
          );
        },
      ),
    );
    await _load();
  }

  Future<void> _deleteModifier(Recipe r, RecipeModifier mod) async {
    final ok = await showDialog<bool>(
      context: context,
      builder: (_) => AlertDialog(
        title: const Text('Eliminar modificador'),
        content: Text('¿Eliminar "${mod.name}" de ${r.name}?'),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(context, false),
            child: const Text('Cancelar'),
          ),
          FilledButton(
            onPressed: () => Navigator.pop(context, true),
            child: const Text('Eliminar'),
          ),
        ],
      ),
    );
    if (ok != true) return;
    await widget.api.adminDeleteModifier(
      recipeId: widget.recipeId,
      modifierId: mod.id,
    );
    await _load();
  }

  @override
  Widget build(BuildContext context) {
    if (_busy) {
      return const Scaffold(body: Center(child: CircularProgressIndicator()));
    }
    if (_error != null || _recipe == null) {
      return Scaffold(
        appBar: AppBar(),
        body: Center(child: Text(_error ?? 'Receta no encontrada')),
      );
    }

    final palette = Theme.of(context).extension<HcpThemeExtension>()!.palette;
    final r = _recipe!;
    final c = _cost!;
    final isWide = MediaQuery.of(context).size.width >= 1100;
    final body = isWide
        ? Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Expanded(
              flex: 2,
              child: SingleChildScrollView(child: _buildLeftColumn(r)),
            ),
            const SizedBox(width: 24),
            Expanded(
              child: SingleChildScrollView(child: _buildCostPanel(c, r, palette)),
            ),
          ])
        : ListView(
            padding: const EdgeInsets.all(24),
            children: [
              _buildLeftColumn(r),
              const SizedBox(height: 24),
              _buildCostPanel(c, r, palette),
            ],
          );

    return Scaffold(
      backgroundColor: palette.bg,
      appBar: AppBar(
        backgroundColor: palette.bg,
        title: Text(r.name),
        actions: [
          IconButton(icon: const Icon(Icons.refresh), onPressed: _load),
        ],
      ),
      body: SafeArea(child: body),
    );
  }

  Widget _buildLeftColumn(Recipe r) {
    return Padding(
      padding: const EdgeInsets.all(24),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(
              r.isSubRecipe
                  ? (r.isSellable
                      ? 'Preparación (sub-receta) · a la venta'
                      : 'Preparación (sub-receta)')
                  : 'Plato',
              style: Theme.of(context).textTheme.bodySmall),
          const SizedBox(height: 4),
          Text(r.name, style: Theme.of(context).textTheme.displaySmall),
          if (r.description != null) ...[
            const SizedBox(height: 8),
            Text(r.description!, style: Theme.of(context).textTheme.bodyMedium),
          ],
          const SizedBox(height: 24),
          // Etapa 1: Foto del plato (preview + boton subir/cambiar).
          _RecipeImageCard(
            imageUrl: r.imageUrl,
            apiBase: widget.api.client.baseUri.toString(),
            onUpload: _uploadImage,
            busy: _busy,
          ),
          const SizedBox(height: 24),
          if (!r.isSubRecipe) ...[
            Row(children: [
              Expanded(
                child: TextField(
                  controller: _priceCtrl,
                  decoration: const InputDecoration(
                    labelText: 'Precio de venta (USD)',
                    prefixText: r'$ ',
                  ),
                  keyboardType:
                      const TextInputType.numberWithOptions(decimal: true),
                  onChanged: _onPriceChanged,
                ),
              ),
              const SizedBox(width: 16),
              Switch.adaptive(
                value: r.isOutOfStock,
                onChanged: _toggleStock,
              ),
              const Text('Agotado'),
            ]),
            const SizedBox(height: 24),
          ],
          if (r.isSubRecipe) ...[
            _PreparationCard(
              key: ValueKey(
                  '${r.id}-${r.yieldQuantity}-${r.sellingPriceUsd}-${r.salePortionQuantity}'),
              recipe: r,
              onSaveYield: _saveYield,
              onSaveSaleTerms: _saveSaleTerms,
              isOutOfStock: r.isOutOfStock,
              onToggleStock: _toggleStock,
            ),
            const SizedBox(height: 24),
          ],
          Row(
            mainAxisAlignment: MainAxisAlignment.spaceBetween,
            children: [
              Text('Componentes (${r.components.length})',
                  style: Theme.of(context).textTheme.titleLarge),
              ElevatedButton.icon(
                onPressed: _addComponent,
                icon: const Icon(Icons.add),
                label: const Text('Agregar'),
              ),
            ],
          ),
          const SizedBox(height: 4),
          Text(
            r.isSubRecipe
                ? 'Lo que entra a una tanda. La cantidad es la neta (lo que va a '
                    'la olla); si el insumo pierde peso al limpiarlo, indícalo '
                    'en "merma" y el sistema calcula cuánto se consume de verdad.'
                : 'Lo que lleva un plato. Puedes usar insumos y preparaciones '
                    '(salsas, guisos); el costo de cada preparación se toma de '
                    'su propia receta.',
            style: Theme.of(context).textTheme.bodySmall,
          ),
          const SizedBox(height: 12),
          if (r.components.isEmpty)
            const Text('Aún no hay componentes.')
          else ...[
            ...r.components
                .where((c) =>
                    !(_ingredientsById[c.ingredientId]?.isPackaging ?? false))
                .map(_componentTile),
            if (r.components.any(
                (c) => _ingredientsById[c.ingredientId]?.isPackaging ?? false)) ...[
              const SizedBox(height: 16),
              Text(
                r.isSubRecipe
                    ? 'Empaque (por cada ${r.salePortionLabel ?? 'unidad de venta'})'
                    : 'Empaque (por plato)',
                style: Theme.of(context).textTheme.titleMedium,
              ),
              const SizedBox(height: 4),
              Text(
                r.isSubRecipe
                    ? 'Solo cuenta cuando esta preparación se vende sola. No se '
                        'suma al costo de los platos que la usan.'
                    : 'Se suma al costo de cada plato vendido.',
                style: Theme.of(context).textTheme.bodySmall,
              ),
              const SizedBox(height: 8),
              ...r.components
                  .where((c) =>
                      _ingredientsById[c.ingredientId]?.isPackaging ?? false)
                  .map(_componentTile),
            ],
          ],
          // ── Etapa 2: Modificadores (solo platos, no sub-recetas) ─────
          if (!r.isSubRecipe) ...[
            const SizedBox(height: 24),
            Row(
              mainAxisAlignment: MainAxisAlignment.spaceBetween,
              children: [
                Text('Modificadores (${r.modifiers.length})',
                    style: Theme.of(context).textTheme.titleLarge),
                ElevatedButton.icon(
                  onPressed: () => _addModifier(r),
                  icon: const Icon(Icons.add),
                  label: const Text('Agregar'),
                ),
              ],
            ),
            const SizedBox(height: 4),
            Text(
              'Opciones que el cliente puede personalizar (ej. "Extra queso +\$0.50").',
              style: Theme.of(context).textTheme.bodySmall,
            ),
            const SizedBox(height: 12),
            if (r.modifiers.isEmpty)
              const Text('Sin modificadores todavía.')
            else
              ...r.modifiers.map((mod) => Card(
                    child: ListTile(
                      leading: Icon(
                        mod.isActive
                            ? Icons.tune_rounded
                            : Icons.tune_rounded,
                        color: mod.isActive ? null : Colors.grey,
                      ),
                      title: Text(mod.name),
                      subtitle: Text([
                        'Qty: ${mod.minQty}–${mod.maxQty} (def ${mod.defaultQty})',
                        if (mod.priceDeltaUsd != 0)
                          (mod.priceDeltaUsd > 0
                              ? '+\$${mod.priceDeltaUsd.toStringAsFixed(2)}'
                              : '-\$${mod.priceDeltaUsd.abs().toStringAsFixed(2)}'),
                        if (!mod.isActive) '(inactivo)',
                      ].join(' · ')),
                      trailing: Row(
                        mainAxisSize: MainAxisSize.min,
                        children: [
                          IconButton(
                            icon: const Icon(Icons.edit_outlined, size: 20),
                            tooltip: 'Editar',
                            onPressed: () => _editModifier(r, mod),
                          ),
                          IconButton(
                            icon: const Icon(Icons.delete_outline, size: 20),
                            tooltip: 'Eliminar',
                            onPressed: () => _deleteModifier(r, mod),
                          ),
                        ],
                      ),
                    ),
                  )),
          ], // cierra if (!r.isSubRecipe) Etapa 2 — modificadores
          // ── Etapa 3: Tags ────────────────────────────────────────────
          if (!r.isSubRecipe) ...[
            const SizedBox(height: 24),
            Text('Tags / Badges',
                style: Theme.of(context).textTheme.titleLarge),
            const SizedBox(height: 4),
            Text(
              'Visible en el menú del cliente como chips de color.',
              style: Theme.of(context).textTheme.bodySmall,
            ),
            const SizedBox(height: 12),
            _TagSelector(
              current: r.tags,
              onSave: (tags) async {
                await widget.api.adminUpdateTags(
                  recipeId: widget.recipeId,
                  tags: tags,
                );
                await _load();
              },
            ),
          ],
        ],
      ),
    );
  }

  Widget _buildCostPanel(RecipeCost c, Recipe r, HcpPalette palette) {
    final sale = c.saleUnit;
    final margin = sale?.grossMarginPct ?? 0;
    final marginColor = sale == null
        ? palette.inkMuted
        : margin < 30
            ? palette.red
            : margin < 50
                ? palette.sun
                : palette.green;
    final yieldUnit = unitLabel(c.yieldUnit ?? '');
    final text = Theme.of(context).textTheme;

    return Padding(
      padding: const EdgeInsets.all(24),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Card(
            child: Padding(
              padding: const EdgeInsets.all(20),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Row(
                    children: [
                      Icon(Icons.calculate_outlined, color: palette.accent),
                      const SizedBox(width: 8),
                      Text('Costo en cascada', style: text.titleLarge),
                    ],
                  ),
                  if (c.ingredientsWithoutCost.isNotEmpty) ...[
                    const SizedBox(height: 12),
                    Container(
                      width: double.infinity,
                      padding: const EdgeInsets.all(12),
                      decoration: BoxDecoration(
                        color: palette.redSoft,
                        borderRadius: BorderRadius.circular(8),
                      ),
                      child: Row(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Icon(Icons.warning_amber_rounded,
                              color: palette.red, size: 20),
                          const SizedBox(width: 8),
                          Expanded(
                            child: Text(
                              'El costo está incompleto. Estos insumos no tienen '
                              'ninguna compra registrada y cuentan como \$0: '
                              '${c.ingredientsWithoutCost.join(', ')}. '
                              'Registra una compra de cada uno en "Inventario".',
                              style: text.bodySmall,
                            ),
                          ),
                        ],
                      ),
                    ),
                  ],
                  const SizedBox(height: 16),
                  if (c.isSubRecipe) ...[
                    _kpi('Costo de una tanda (comida)',
                        '\$${c.totalCostUsd.toStringAsFixed(4)}', palette.ink),
                    if (c.yieldQuantity != null)
                      _kpi('La tanda rinde',
                          '${fmtQty(c.yieldQuantity!)} $yieldUnit', palette.ink),
                    if (c.costPerYieldUnit != null) ...[
                      _kpi('Costo por $yieldUnit',
                          '\$${c.costPerYieldUnit!.toStringAsFixed(6)}',
                          palette.ink),
                      if (c.yieldUnit == 'g' || c.yieldUnit == 'ml')
                        _kpi(
                            c.yieldUnit == 'g'
                                ? 'Costo por kilo'
                                : 'Costo por litro',
                            '\$${(c.costPerYieldUnit! * 1000).toStringAsFixed(4)}',
                            palette.ink),
                    ],
                    if (c.yieldPct != null && c.inputQuantity != null) ...[
                      const SizedBox(height: 4),
                      Text(
                        'Entran ${fmtQty(c.inputQuantity!)} $yieldUnit y quedan '
                        '${fmtQty(c.yieldQuantity ?? 0)} $yieldUnit listos: '
                        'rendimiento ${c.yieldPct!.toStringAsFixed(1)} %.',
                        style: text.bodySmall,
                      ),
                    ],
                  ] else ...[
                    _kpi('Comida', '\$${c.foodCostUsd.toStringAsFixed(4)}',
                        palette.ink),
                    _kpi('Empaque',
                        '\$${c.packagingCostUsd.toStringAsFixed(4)}', palette.ink),
                    _kpi('Costo por plato',
                        '\$${c.totalCostUsd.toStringAsFixed(4)}', palette.ink),
                  ],
                  if (sale != null) ...[
                    const Divider(height: 24),
                    if (c.isSubRecipe) ...[
                      Text('Venta directa: ${sale.portionLabel}',
                          style: text.titleMedium),
                      const SizedBox(height: 4),
                      _kpi('Comida', '\$${sale.foodCostUsd.toStringAsFixed(4)}',
                          palette.ink),
                      _kpi(
                          'Empaque',
                          '\$${sale.packagingCostUsd.toStringAsFixed(4)}',
                          palette.ink),
                      _kpi(
                          'Costo por unidad de venta',
                          '\$${sale.totalCostUsd.toStringAsFixed(4)}',
                          palette.ink),
                    ],
                    _kpi('Precio de venta',
                        '\$${sale.sellingPriceUsd.toStringAsFixed(2)}',
                        palette.ink),
                    _kpi(
                        'Ganancia bruta',
                        '\$${sale.grossProfitUsd.toStringAsFixed(2)}',
                        margin >= 30 ? palette.green : palette.red),
                    _kpi('Margen', '${margin.toStringAsFixed(1)}%', marginColor),
                  ] else if (c.isSubRecipe) ...[
                    const Divider(height: 24),
                    Text(
                      'Esta preparación no está a la venta: solo se usa dentro '
                      'de otras recetas. Para venderla sola (por ejemplo por '
                      'kilo), activa "Venta directa" en la columna izquierda.',
                      style: text.bodySmall,
                    ),
                  ],
                  if (c.lines.isNotEmpty) ...[
                    const Divider(height: 24),
                    Text('Desglose', style: text.titleMedium),
                    const SizedBox(height: 4),
                    Text(
                      'Toca una preparación para ver de qué está hecha.',
                      style: text.bodySmall,
                    ),
                    const SizedBox(height: 8),
                    _CostLinesTree(lines: c.lines, palette: palette),
                  ],
                  const SizedBox(height: 16),
                  Text(
                    'Los costos usan el costo promedio actual de cada insumo, '
                    'que se actualiza solo con cada compra registrada.',
                    style: text.bodySmall,
                  ),
                ],
              ),
            ),
          ),
          const SizedBox(height: 16),
          _ProductionCalculatorCard(
            api: widget.api,
            recipe: r,
            palette: palette,
          ),
        ],
      ),
    );
  }

  Widget _kpi(String label, String value, Color valueColor) {
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 4),
      child: Row(
        mainAxisAlignment: MainAxisAlignment.spaceBetween,
        children: [
          Text(label, style: Theme.of(context).textTheme.bodyMedium),
          Text(value,
              style: Theme.of(context)
                  .textTheme
                  .titleMedium
                  ?.copyWith(color: valueColor)),
        ],
      ),
    );
  }
}

/// Texto de una unidad para mostrar: 'portion' -> 'porción', 'unit' -> 'unidad'.
String unitLabel(String unit) => switch (unit) {
      'portion' => 'porción',
      'unit' => 'unidad',
      _ => unit,
    };

/// Número sin ceros de relleno: 1000 -> "1000", 1176.4706 -> "1176.47".
String fmtQty(double v) {
  final fixed = v.toStringAsFixed(v.abs() < 10 ? 3 : 2);
  if (!fixed.contains('.')) return fixed;
  return fixed.replaceFirst(RegExp(r'0+$'), '').replaceFirst(RegExp(r'\.$'), '');
}

double? _parseNum(String raw) =>
    double.tryParse(raw.trim().replaceAll(',', '.'));

class _AddComponentDialog extends StatefulWidget {
  final List<IngredientSummary> ingredients;
  final List<IngredientSummary> packaging;
  final List<RecipeSummary> subRecipes;
  final String? packagingBlockedReason;
  final String packagingHint;
  final Future<void> Function(String id, double qty, String? notes, double wastePct)
      onAddIngredient;
  final Future<void> Function(String id, double qty, String? notes, double wastePct)
      onAddSubRecipe;

  const _AddComponentDialog({
    required this.ingredients,
    required this.packaging,
    required this.subRecipes,
    required this.packagingBlockedReason,
    required this.packagingHint,
    required this.onAddIngredient,
    required this.onAddSubRecipe,
  });

  @override
  State<_AddComponentDialog> createState() => _AddComponentDialogState();
}

class _AddComponentDialogState extends State<_AddComponentDialog>
    with SingleTickerProviderStateMixin {
  static const _tabIngredient = 0;
  static const _tabSubRecipe = 1;
  static const _tabPackaging = 2;

  late final TabController _tab = TabController(length: 3, vsync: this)
    ..addListener(() {
      if (mounted) setState(() {});
    });
  String _search = '';
  String? _selectedIngredientId;
  String? _selectedSubId;
  String? _selectedPackagingId;
  final _qtyCtrl = TextEditingController();
  final _wasteCtrl = TextEditingController();
  final _notesCtrl = TextEditingController();
  bool _busy = false;
  String? _error;

  @override
  void dispose() {
    _tab.dispose();
    _qtyCtrl.dispose();
    _wasteCtrl.dispose();
    _notesCtrl.dispose();
    super.dispose();
  }

  /// Unidad del elemento seleccionado en la pestaña actual, para rotular
  /// el campo de cantidad.
  String get _selectedUnit {
    switch (_tab.index) {
      case _tabIngredient:
        return widget.ingredients
                .where((i) => i.id == _selectedIngredientId)
                .map((i) => i.useUnit)
                .firstOrNull ??
            '';
      case _tabSubRecipe:
        return widget.subRecipes
                .where((r) => r.id == _selectedSubId)
                .map((r) => r.yieldUnit ?? '')
                .firstOrNull ??
            '';
      default:
        return widget.packaging
                .where((i) => i.id == _selectedPackagingId)
                .map((i) => i.useUnit)
                .firstOrNull ??
            '';
    }
  }

  void _fail(String message) => setState(() {
        _error = message;
        _busy = false;
      });

  Future<void> _submit() async {
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final qty = _parseNum(_qtyCtrl.text) ?? 0;
      if (qty <= 0) return _fail('La cantidad debe ser mayor que cero.');

      final isPackaging = _tab.index == _tabPackaging;
      final waste = isPackaging || _wasteCtrl.text.trim().isEmpty
          ? 0.0
          : _parseNum(_wasteCtrl.text);
      if (waste == null || waste < 0 || waste >= 100) {
        return _fail('La merma debe ser un porcentaje entre 0 y 99.');
      }

      final notes = _notesCtrl.text.trim().isEmpty
          ? null
          : _notesCtrl.text.trim();

      switch (_tab.index) {
        case _tabIngredient:
          if (_selectedIngredientId == null) return _fail('Selecciona un insumo.');
          await widget.onAddIngredient(_selectedIngredientId!, qty, notes, waste);
        case _tabSubRecipe:
          if (_selectedSubId == null) return _fail('Selecciona una preparación.');
          await widget.onAddSubRecipe(_selectedSubId!, qty, notes, waste);
        default:
          if (widget.packagingBlockedReason != null) {
            return _fail(widget.packagingBlockedReason!);
          }
          if (_selectedPackagingId == null) return _fail('Selecciona un empaque.');
          await widget.onAddIngredient(_selectedPackagingId!, qty, notes, 0);
      }
      if (mounted) Navigator.pop(context);
    } on ApiException catch (e) {
      _fail(e.message);
    }
  }

  @override
  Widget build(BuildContext context) {
    final isPackaging = _tab.index == _tabPackaging;
    final unit = unitLabel(_selectedUnit);
    final qty = _parseNum(_qtyCtrl.text) ?? 0;
    final waste = _parseNum(_wasteCtrl.text) ?? 0;
    final showGross = !isPackaging && qty > 0 && waste > 0 && waste < 100;

    return AlertDialog(
      title: const Text('Agregar componente'),
      content: SizedBox(
        width: 560,
        height: 540,
        child: Column(children: [
          TabBar(
            controller: _tab,
            tabs: const [
              Tab(text: 'Insumo'),
              Tab(text: 'Preparación'),
              Tab(text: 'Empaque'),
            ],
          ),
          const SizedBox(height: 12),
          TextField(
            decoration: const InputDecoration(
              prefixIcon: Icon(Icons.search),
              hintText: 'Buscar…',
            ),
            onChanged: (v) => setState(() => _search = v.toLowerCase()),
          ),
          const SizedBox(height: 8),
          Expanded(
            child: TabBarView(
              controller: _tab,
              children: [
                _list<IngredientSummary>(
                  items: widget.ingredients
                      .where((i) =>
                          _search.isEmpty || i.name.toLowerCase().contains(_search))
                      .toList(),
                  isSelected: (i) => i.id == _selectedIngredientId,
                  label: (i) => i.name,
                  subtitle: (i) =>
                      '${i.useUnit} · existencia ${i.currentStockUseUnit.toStringAsFixed(0)}'
                      '${i.avgCostPerUseUnitUsd <= 0 ? ' · sin costo (falta registrar una compra)' : ''}',
                  onSelect: (i) => setState(() => _selectedIngredientId = i.id),
                  emptyText: 'Sin resultados',
                ),
                _list<RecipeSummary>(
                  items: widget.subRecipes
                      .where((r) =>
                          _search.isEmpty || r.name.toLowerCase().contains(_search))
                      .toList(),
                  isSelected: (r) => r.id == _selectedSubId,
                  label: (r) => r.name,
                  subtitle: (r) => [
                    if (r.yieldQuantity != null)
                      'rinde ${fmtQty(r.yieldQuantity!)} ${unitLabel(r.yieldUnit ?? '')} por tanda',
                    if (r.isSellable) 'también se vende sola',
                  ].join(' · '),
                  onSelect: (r) => setState(() => _selectedSubId = r.id),
                  emptyText: 'No hay preparaciones. Créalas en "Recetas" con '
                      'el botón "Nueva preparación".',
                ),
                _list<IngredientSummary>(
                  items: widget.packaging
                      .where((i) =>
                          _search.isEmpty || i.name.toLowerCase().contains(_search))
                      .toList(),
                  isSelected: (i) => i.id == _selectedPackagingId,
                  label: (i) => i.name,
                  subtitle: (i) =>
                      '${unitLabel(i.useUnit)} · \$${i.avgCostPerUseUnitUsd.toStringAsFixed(4)} c/u'
                      '${i.avgCostPerUseUnitUsd <= 0 ? ' · sin costo (falta registrar una compra)' : ''}',
                  onSelect: (i) => setState(() => _selectedPackagingId = i.id),
                  emptyText: 'No hay empaques. Créalos en "Inventario" → '
                      '"Nuevo insumo" eligiendo el tipo "Empaque".',
                ),
              ],
            ),
          ),
          const SizedBox(height: 12),
          Row(children: [
            Expanded(
              child: TextField(
                controller: _qtyCtrl,
                decoration: InputDecoration(
                  labelText: isPackaging
                      ? 'Cantidad'
                      : 'Cantidad neta${unit.isEmpty ? '' : ' ($unit)'}',
                ),
                keyboardType: const TextInputType.numberWithOptions(decimal: true),
                onChanged: (_) => setState(() {}),
              ),
            ),
            if (!isPackaging) ...[
              const SizedBox(width: 12),
              SizedBox(
                width: 110,
                child: TextField(
                  controller: _wasteCtrl,
                  decoration: const InputDecoration(
                    labelText: 'Merma %',
                    hintText: '0',
                  ),
                  keyboardType:
                      const TextInputType.numberWithOptions(decimal: true),
                  onChanged: (_) => setState(() {}),
                ),
              ),
            ],
            const SizedBox(width: 12),
            Expanded(
              child: TextField(
                controller: _notesCtrl,
                decoration: const InputDecoration(labelText: 'Notas (opcional)'),
              ),
            ),
          ]),
          const SizedBox(height: 8),
          Align(
            alignment: Alignment.centerLeft,
            child: Text(
              isPackaging
                  ? (widget.packagingBlockedReason ?? widget.packagingHint)
                  : showGross
                      ? 'Con ${fmtQty(waste)} % de merma, para ${fmtQty(qty)} $unit netos '
                          'se consumen ${fmtQty(qty / (1 - waste / 100))} $unit.'
                      : 'Merma: porcentaje que se pierde al limpiar o pelar. '
                          'Ejemplo: si de 1000 g de tomate quedan 800 g, la merma es 20.',
              style: Theme.of(context).textTheme.bodySmall,
            ),
          ),
          if (_error != null) ...[
            const SizedBox(height: 8),
            Text(_error!, style: const TextStyle(color: Colors.red)),
          ],
        ]),
      ),
      actions: [
        TextButton(
            onPressed: () => Navigator.pop(context),
            child: const Text('Cancelar')),
        ElevatedButton(
          onPressed: _busy ? null : _submit,
          child: _busy
              ? const SizedBox(
                  height: 18,
                  width: 18,
                  child: CircularProgressIndicator(strokeWidth: 2))
              : const Text('Agregar'),
        ),
      ],
    );
  }

  Widget _list<T>({
    required List<T> items,
    required bool Function(T) isSelected,
    required String Function(T) label,
    required String Function(T) subtitle,
    required ValueChanged<T> onSelect,
    required String emptyText,
  }) {
    if (items.isEmpty) {
      return Center(
        child: Padding(
          padding: const EdgeInsets.all(16),
          child: Text(emptyText, textAlign: TextAlign.center),
        ),
      );
    }
    return ListView.separated(
      itemCount: items.length,
      separatorBuilder: (_, __) => const Divider(height: 1),
      itemBuilder: (_, i) {
        final it = items[i];
        return ListTile(
          dense: true,
          title: Text(label(it)),
          subtitle: Text(subtitle(it)),
          trailing:
              isSelected(it) ? const Icon(Icons.check_circle) : null,
          onTap: () => onSelect(it),
        );
      },
    );
  }
}

/// Editar cantidad neta, merma y notas de un componente existente.
class _EditComponentDialog extends StatefulWidget {
  final String name;
  final String unit;
  final bool isPackaging;
  final RecipeComponent initial;
  final Future<void> Function(double qty, double wastePct, String? notes) onSave;

  const _EditComponentDialog({
    required this.name,
    required this.unit,
    required this.isPackaging,
    required this.initial,
    required this.onSave,
  });

  @override
  State<_EditComponentDialog> createState() => _EditComponentDialogState();
}

class _EditComponentDialogState extends State<_EditComponentDialog> {
  late final _qtyCtrl =
      TextEditingController(text: fmtQty(widget.initial.quantity));
  late final _wasteCtrl = TextEditingController(
      text: widget.initial.wastePct > 0 ? fmtQty(widget.initial.wastePct) : '');
  late final _notesCtrl = TextEditingController(text: widget.initial.notes ?? '');
  bool _busy = false;
  String? _error;

  @override
  void dispose() {
    _qtyCtrl.dispose();
    _wasteCtrl.dispose();
    _notesCtrl.dispose();
    super.dispose();
  }

  Future<void> _submit() async {
    final qty = _parseNum(_qtyCtrl.text) ?? 0;
    final waste = widget.isPackaging || _wasteCtrl.text.trim().isEmpty
        ? 0.0
        : _parseNum(_wasteCtrl.text);
    if (qty <= 0) {
      setState(() => _error = 'La cantidad debe ser mayor que cero.');
      return;
    }
    if (waste == null || waste < 0 || waste >= 100) {
      setState(() => _error = 'La merma debe ser un porcentaje entre 0 y 99.');
      return;
    }
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final notes = _notesCtrl.text.trim();
      await widget.onSave(qty, waste, notes.isEmpty ? null : notes);
      if (mounted) Navigator.pop(context);
    } on ApiException catch (e) {
      setState(() {
        _error = e.message;
        _busy = false;
      });
    }
  }

  @override
  Widget build(BuildContext context) {
    final unit = unitLabel(widget.unit);
    final qty = _parseNum(_qtyCtrl.text) ?? 0;
    final waste = _parseNum(_wasteCtrl.text) ?? 0;
    return AlertDialog(
      title: Text('Editar: ${widget.name}'),
      content: SizedBox(
        width: 420,
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            TextField(
              controller: _qtyCtrl,
              decoration: InputDecoration(
                labelText: widget.isPackaging
                    ? 'Cantidad ($unit)'
                    : 'Cantidad neta ($unit)',
              ),
              keyboardType: const TextInputType.numberWithOptions(decimal: true),
              onChanged: (_) => setState(() {}),
            ),
            if (!widget.isPackaging) ...[
              const SizedBox(height: 12),
              TextField(
                controller: _wasteCtrl,
                decoration: const InputDecoration(
                  labelText: 'Merma % (lo que se pierde al limpiar o pelar)',
                  hintText: '0',
                ),
                keyboardType:
                    const TextInputType.numberWithOptions(decimal: true),
                onChanged: (_) => setState(() {}),
              ),
              if (qty > 0 && waste > 0 && waste < 100) ...[
                const SizedBox(height: 6),
                Text(
                  'Se consumen ${fmtQty(qty / (1 - waste / 100))} $unit '
                  'para obtener ${fmtQty(qty)} $unit netos.',
                  style: Theme.of(context).textTheme.bodySmall,
                ),
              ],
            ],
            const SizedBox(height: 12),
            TextField(
              controller: _notesCtrl,
              decoration: const InputDecoration(labelText: 'Notas (opcional)'),
            ),
            if (_error != null) ...[
              const SizedBox(height: 8),
              Text(_error!, style: const TextStyle(color: Colors.red)),
            ],
          ],
        ),
      ),
      actions: [
        TextButton(
          onPressed: () => Navigator.pop(context),
          child: const Text('Cancelar'),
        ),
        ElevatedButton(
          onPressed: _busy ? null : _submit,
          child: const Text('Guardar'),
        ),
      ],
    );
  }
}

/// Rendimiento y venta directa de una preparación.
class _PreparationCard extends StatefulWidget {
  final Recipe recipe;
  final Future<void> Function(double yieldQuantity) onSaveYield;
  final Future<void> Function(double? price, double? portion) onSaveSaleTerms;
  final bool isOutOfStock;
  final ValueChanged<bool> onToggleStock;

  const _PreparationCard({
    super.key,
    required this.recipe,
    required this.onSaveYield,
    required this.onSaveSaleTerms,
    required this.isOutOfStock,
    required this.onToggleStock,
  });

  @override
  State<_PreparationCard> createState() => _PreparationCardState();
}

class _PreparationCardState extends State<_PreparationCard> {
  late final _yieldCtrl = TextEditingController(
      text: widget.recipe.yieldQuantity == null
          ? ''
          : fmtQty(widget.recipe.yieldQuantity!));
  late final _priceCtrl = TextEditingController(
      text: widget.recipe.sellingPriceUsd?.toStringAsFixed(2) ?? '');
  late final _portionCtrl = TextEditingController(
      text: widget.recipe.salePortionQuantity == null
          ? ''
          : fmtQty(widget.recipe.salePortionQuantity!));
  late bool _forSale = widget.recipe.isSellable;
  String? _error;

  @override
  void dispose() {
    _yieldCtrl.dispose();
    _priceCtrl.dispose();
    _portionCtrl.dispose();
    super.dispose();
  }

  Future<void> _saveYield() async {
    final y = _parseNum(_yieldCtrl.text);
    if (y == null || y <= 0) {
      setState(() => _error = 'El rendimiento debe ser mayor que cero.');
      return;
    }
    setState(() => _error = null);
    await widget.onSaveYield(y);
  }

  Future<void> _saveSale() async {
    final price = _parseNum(_priceCtrl.text);
    final portion = _parseNum(_portionCtrl.text);
    if (price == null || price <= 0 || portion == null || portion <= 0) {
      setState(() => _error =
          'Para vender esta preparación indica el precio y la porción de venta, ambos mayores que cero.');
      return;
    }
    setState(() => _error = null);
    await widget.onSaveSaleTerms(price, portion);
  }

  Future<void> _toggleForSale(bool value) async {
    setState(() {
      _forSale = value;
      _error = null;
    });
    // Apagar el interruptor retira la preparación de la venta de inmediato.
    if (!value && widget.recipe.isSellable) {
      await widget.onSaveSaleTerms(null, null);
    }
  }

  @override
  Widget build(BuildContext context) {
    final r = widget.recipe;
    final unit = unitLabel(r.yieldUnit ?? '');
    final text = Theme.of(context).textTheme;
    return Card(
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text('Rendimiento de una tanda', style: text.titleMedium),
            const SizedBox(height: 4),
            Text(
              'Cuánto queda listo después de cocinar todos los componentes de '
              'abajo. Pésalo al terminar: las carnes y salsas pierden peso al '
              'cocinarse, y de este número depende el costo por $unit.',
              style: text.bodySmall,
            ),
            const SizedBox(height: 12),
            Row(children: [
              Expanded(
                child: TextField(
                  controller: _yieldCtrl,
                  decoration: InputDecoration(labelText: 'Rinde ($unit)'),
                  keyboardType:
                      const TextInputType.numberWithOptions(decimal: true),
                ),
              ),
              const SizedBox(width: 12),
              OutlinedButton(
                onPressed: _saveYield,
                child: const Text('Guardar rendimiento'),
              ),
            ]),
            const Divider(height: 32),
            Row(children: [
              Expanded(
                child: Text('Venta directa', style: text.titleMedium),
              ),
              Switch.adaptive(value: _forSale, onChanged: _toggleForSale),
            ]),
            Text(
              _forSale
                  ? 'Esta preparación aparece en el menú del cliente y se puede '
                      'pedir sola. Sigue sirviendo como componente de otros platos.'
                  : 'Actívalo para vender esta preparación sola (por ejemplo '
                      'salsa por kilo). Si está apagado solo se usa dentro de '
                      'otras recetas.',
              style: text.bodySmall,
            ),
            if (_forSale) ...[
              const SizedBox(height: 12),
              Row(children: [
                Expanded(
                  child: TextField(
                    controller: _portionCtrl,
                    decoration: InputDecoration(
                      labelText: 'Porción de venta ($unit)',
                      helperText: r.yieldUnit == 'g'
                          ? '1000 = se vende por kilo'
                          : r.yieldUnit == 'ml'
                              ? '1000 = se vende por litro'
                              : 'Cuánto se entrega por ese precio',
                    ),
                    keyboardType:
                        const TextInputType.numberWithOptions(decimal: true),
                  ),
                ),
                const SizedBox(width: 12),
                Expanded(
                  child: TextField(
                    controller: _priceCtrl,
                    decoration: const InputDecoration(
                      labelText: 'Precio de esa porción (USD)',
                      prefixText: r'$ ',
                      helperText: ' ',
                    ),
                    keyboardType:
                        const TextInputType.numberWithOptions(decimal: true),
                  ),
                ),
              ]),
              const SizedBox(height: 8),
              Row(children: [
                FilledButton(
                  onPressed: _saveSale,
                  child: const Text('Guardar venta'),
                ),
                const Spacer(),
                if (r.isSellable) ...[
                  Switch.adaptive(
                    value: widget.isOutOfStock,
                    onChanged: widget.onToggleStock,
                  ),
                  const Text('Agotado'),
                ],
              ]),
            ],
            if (_error != null) ...[
              const SizedBox(height: 8),
              Text(_error!, style: const TextStyle(color: Colors.red)),
            ],
          ],
        ),
      ),
    );
  }
}

/// Desglose de costo con sub-recetas desplegables (cualquier profundidad).
class _CostLinesTree extends StatelessWidget {
  final List<RecipeCostLine> lines;
  final HcpPalette palette;
  final int depth;

  const _CostLinesTree({
    required this.lines,
    required this.palette,
    this.depth = 0,
  });

  @override
  Widget build(BuildContext context) {
    // Primero la comida, al final el empaque.
    final food = lines.where((l) => !l.isPackaging);
    final packaging = lines.where((l) => l.isPackaging).toList(growable: false);
    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        for (final line in food) _row(context, line),
        if (packaging.isNotEmpty) ...[
          Padding(
            padding: const EdgeInsets.only(top: 8, bottom: 2),
            child: Text('Empaque',
                style: Theme.of(context)
                    .textTheme
                    .labelMedium
                    ?.copyWith(color: palette.inkMuted)),
          ),
          for (final line in packaging) _row(context, line),
        ],
      ],
    );
  }

  Widget _row(BuildContext context, RecipeCostLine line) {
    final text = Theme.of(context).textTheme;
    final unit = unitLabel(line.unitLabel);
    final qty = line.wastePct > 0
        ? '${fmtQty(line.grossQuantity)} $unit (neto ${fmtQty(line.quantity)}, merma ${fmtQty(line.wastePct)} %)'
        : '${fmtQty(line.quantity)} $unit';

    final header = Row(
      children: [
        Icon(
          line.isPackaging
              ? Icons.inventory_2_outlined
              : line.isSubRecipe
                  ? Icons.layers_outlined
                  : Icons.eco_outlined,
          size: 16,
          color: line.hasCost ? palette.inkSoft : palette.red,
        ),
        const SizedBox(width: 8),
        Expanded(
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(line.refName, maxLines: 1, overflow: TextOverflow.ellipsis),
              Text(
                line.hasCost ? qty : '$qty · sin costo registrado',
                style: text.bodySmall
                    ?.copyWith(color: line.hasCost ? null : palette.red),
              ),
            ],
          ),
        ),
        const SizedBox(width: 12),
        Text('\$${line.lineCostUsd.toStringAsFixed(4)}', style: text.labelMedium),
      ],
    );

    final sub = line.subBreakdown;
    if (sub == null || sub.lines.isEmpty) {
      return Padding(
        padding: const EdgeInsets.symmetric(vertical: 4),
        child: header,
      );
    }

    // Solo la comida de la sub-receta se traslada al padre: se ocultan sus
    // líneas de empaque para que la suma visible cuadre.
    final subFoodLines =
        sub.lines.where((l) => !l.isPackaging).toList(growable: false);
    final subUnit = unitLabel(sub.yieldUnit ?? '');
    return Theme(
      data: Theme.of(context).copyWith(dividerColor: Colors.transparent),
      child: ExpansionTile(
        tilePadding: EdgeInsets.zero,
        childrenPadding: const EdgeInsets.only(left: 20, bottom: 8),
        title: header,
        children: [
          Align(
            alignment: Alignment.centerLeft,
            child: Text(
              'Una tanda cuesta \$${sub.totalCostUsd.toStringAsFixed(4)} y rinde '
              '${fmtQty(sub.yieldQuantity ?? 0)} $subUnit → '
              '\$${(sub.costPerYieldUnit ?? 0).toStringAsFixed(6)} por $subUnit. '
              'Composición de la tanda completa:',
              style: text.bodySmall,
            ),
          ),
          const SizedBox(height: 4),
          _CostLinesTree(lines: subFoodLines, palette: palette, depth: depth + 1),
        ],
      ),
    );
  }
}

/// "¿Cuánto necesito para obtener X?": convierte una cantidad objetivo en
/// los insumos crudos que hay que tener, con su costo y existencia.
class _ProductionCalculatorCard extends StatefulWidget {
  final HcpApi api;
  final Recipe recipe;
  final HcpPalette palette;

  const _ProductionCalculatorCard({
    required this.api,
    required this.recipe,
    required this.palette,
  });

  @override
  State<_ProductionCalculatorCard> createState() =>
      _ProductionCalculatorCardState();
}

class _ProductionCalculatorCardState extends State<_ProductionCalculatorCard> {
  late final _qtyCtrl = TextEditingController(
    text: widget.recipe.isSubRecipe
        ? ((widget.recipe.yieldUnit == 'g' || widget.recipe.yieldUnit == 'ml')
            ? '1000'
            : '1')
        : '10',
  );
  RecipeRequirements? _result;
  bool _busy = false;
  String? _error;

  @override
  void dispose() {
    _qtyCtrl.dispose();
    super.dispose();
  }

  Future<void> _calculate() async {
    final qty = _parseNum(_qtyCtrl.text);
    if (qty == null || qty <= 0) {
      setState(() => _error = 'Escribe una cantidad mayor que cero.');
      return;
    }
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      final result =
          await widget.api.adminGetRecipeRequirements(widget.recipe.id, qty);
      if (mounted) {
        setState(() {
          _result = result;
          _busy = false;
        });
      }
    } on ApiException catch (e) {
      if (mounted) {
        setState(() {
          _error = e.message;
          _busy = false;
        });
      }
    }
  }

  @override
  Widget build(BuildContext context) {
    final r = widget.recipe;
    final palette = widget.palette;
    final text = Theme.of(context).textTheme;
    final unit = r.isSubRecipe ? unitLabel(r.yieldUnit ?? '') : 'platos';
    final res = _result;

    return Card(
      child: Padding(
        padding: const EdgeInsets.all(20),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(children: [
              Icon(Icons.scale_outlined, color: palette.accent),
              const SizedBox(width: 8),
              Expanded(
                child: Text('¿Cuánto necesito?', style: text.titleLarge),
              ),
            ]),
            const SizedBox(height: 4),
            Text(
              r.isSubRecipe
                  ? 'Escribe cuánto quieres obtener ya listo y verás los '
                      'insumos crudos necesarios, contando merma y rendimiento.'
                  : 'Escribe cuántos platos quieres preparar y verás todos los '
                      'insumos necesarios, incluyendo los de cada preparación.',
              style: text.bodySmall,
            ),
            const SizedBox(height: 12),
            Row(children: [
              Expanded(
                child: TextField(
                  controller: _qtyCtrl,
                  decoration:
                      InputDecoration(labelText: 'Quiero obtener ($unit)'),
                  keyboardType:
                      const TextInputType.numberWithOptions(decimal: true),
                  onSubmitted: (_) => _calculate(),
                ),
              ),
              const SizedBox(width: 12),
              FilledButton(
                onPressed: _busy ? null : _calculate,
                child: const Text('Calcular'),
              ),
            ]),
            if (_error != null) ...[
              const SizedBox(height: 8),
              Text(_error!, style: const TextStyle(color: Colors.red)),
            ],
            if (res != null) ...[
              const Divider(height: 24),
              if (res.isSubRecipe)
                Text(
                  'Equivale a ${fmtQty(res.batches)} tanda(s) de esta receta.',
                  style: text.bodySmall,
                ),
              const SizedBox(height: 4),
              for (final line in res.lines)
                Padding(
                  padding: const EdgeInsets.symmetric(vertical: 4),
                  child: Row(children: [
                    Icon(
                      line.hasEnoughStock
                          ? Icons.check_circle_outline
                          : Icons.error_outline,
                      size: 16,
                      color: line.hasEnoughStock ? palette.green : palette.red,
                    ),
                    const SizedBox(width: 8),
                    Expanded(
                      child: Column(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Text(line.ingredientName,
                              maxLines: 1, overflow: TextOverflow.ellipsis),
                          Text(
                            line.hasEnoughStock
                                ? 'hay ${fmtQty(line.currentStock)} ${unitLabel(line.useUnit)}'
                                : 'hay ${fmtQty(line.currentStock)} ${unitLabel(line.useUnit)} · '
                                    'faltan ${fmtQty(line.quantity - line.currentStock)}',
                            style: text.bodySmall?.copyWith(
                                color: line.hasEnoughStock ? null : palette.red),
                          ),
                        ],
                      ),
                    ),
                    Text(
                        '${fmtQty(line.quantity)} ${unitLabel(line.useUnit)}',
                        style: text.labelMedium),
                    const SizedBox(width: 12),
                    SizedBox(
                      width: 70,
                      child: Text('\$${line.costUsd.toStringAsFixed(2)}',
                          textAlign: TextAlign.right, style: text.bodySmall),
                    ),
                  ]),
                ),
              const Divider(height: 24),
              Row(
                mainAxisAlignment: MainAxisAlignment.spaceBetween,
                children: [
                  Text('Costo total', style: text.bodyMedium),
                  Text('\$${res.totalCostUsd.toStringAsFixed(2)}',
                      style: text.titleMedium),
                ],
              ),
            ],
          ],
        ),
      ),
    );
  }
}


/// Etapa 1: card que muestra la foto del plato + boton subir/cambiar.
class _RecipeImageCard extends StatelessWidget {
  final String? imageUrl;
  final String apiBase;
  final VoidCallback onUpload;
  final bool busy;

  const _RecipeImageCard({
    required this.imageUrl,
    required this.apiBase,
    required this.onUpload,
    required this.busy,
  });

  @override
  Widget build(BuildContext context) {
    final palette = Theme.of(context).extension<HcpThemeExtension>()!.palette;
    final hasImage = imageUrl != null && imageUrl!.isNotEmpty;
    // imageUrl viene como path absoluto del API (ej. /api/uploads/{chef}/recipes/x.png).
    // Para renderizar desde admin_web necesitamos prefijo absoluto.
    final fullUrl = hasImage
        ? (imageUrl!.startsWith('http')
            ? imageUrl!
            : '${apiBase.replaceAll(RegExp(r'/$'), '')}$imageUrl')
        : null;

    return Card(
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Text('Foto del plato',
                style: Theme.of(context).textTheme.titleMedium),
            const SizedBox(height: 12),
            if (hasImage)
              ClipRRect(
                borderRadius: BorderRadius.circular(12),
                child: AspectRatio(
                  aspectRatio: 16 / 9,
                  child: Image.network(
                    fullUrl!,
                    fit: BoxFit.cover,
                    errorBuilder: (_, __, ___) => Container(
                      color: palette.bg,
                      child: const Center(child: Icon(Icons.broken_image)),
                    ),
                  ),
                ),
              )
            else
              Container(
                height: 180,
                decoration: BoxDecoration(
                  color: palette.bg,
                  borderRadius: BorderRadius.circular(12),
                ),
                child: Center(
                  child: Icon(Icons.image_outlined,
                      size: 64, color: palette.inkMuted),
                ),
              ),
            const SizedBox(height: 12),
            ElevatedButton.icon(
              onPressed: busy ? null : onUpload,
              icon: const Icon(Icons.upload),
              label: Text(hasImage ? 'Cambiar foto' : 'Subir foto'),
            ),
          ],
        ),
      ),
    );
  }
}

// =====================================================================
// Etapa 2: Dialogo de creacion / edicion de modificador
// =====================================================================

typedef _ModifierSaveCallback = Future<void> Function(
  String name, int defaultQty, int minQty, int maxQty,
  double priceDeltaUsd, int displayOrder);

class _ModifierDialog extends StatefulWidget {
  final String recipeName;
  final RecipeModifier? initial;
  final _ModifierSaveCallback onSave;

  const _ModifierDialog({
    required this.recipeName,
    required this.onSave,
    this.initial,
  });

  @override
  State<_ModifierDialog> createState() => _ModifierDialogState();
}

class _ModifierDialogState extends State<_ModifierDialog> {
  final _formKey = GlobalKey<FormState>();
  late final TextEditingController _nameCtrl;
  late final TextEditingController _deltaCtrl;
  late final TextEditingController _minCtrl;
  late final TextEditingController _maxCtrl;
  late final TextEditingController _defCtrl;
  late final TextEditingController _orderCtrl;
  bool _saving = false;

  @override
  void initState() {
    super.initState();
    final m = widget.initial;
    _nameCtrl  = TextEditingController(text: m?.name ?? '');
    _deltaCtrl = TextEditingController(text: m?.priceDeltaUsd.toStringAsFixed(2) ?? '0.00');
    _minCtrl   = TextEditingController(text: '${m?.minQty ?? 0}');
    _maxCtrl   = TextEditingController(text: '${m?.maxQty ?? 1}');
    _defCtrl   = TextEditingController(text: '${m?.defaultQty ?? 0}');
    _orderCtrl = TextEditingController(text: '${m?.displayOrder ?? 0}');
  }

  @override
  void dispose() {
    for (final c in [_nameCtrl, _deltaCtrl, _minCtrl, _maxCtrl, _defCtrl, _orderCtrl]) {
      c.dispose();
    }
    super.dispose();
  }

  Future<void> _submit() async {
    if (!_formKey.currentState!.validate()) return;
    setState(() => _saving = true);
    try {
      await widget.onSave(
        _nameCtrl.text.trim(),
        int.parse(_defCtrl.text.trim()),
        int.parse(_minCtrl.text.trim()),
        int.parse(_maxCtrl.text.trim()),
        double.parse(_deltaCtrl.text.trim()),
        int.parse(_orderCtrl.text.trim()),
      );
      if (mounted) Navigator.pop(context);
    } catch (e) {
      if (mounted) {
        ScaffoldMessenger.of(context).showSnackBar(
          SnackBar(content: Text('Error: $e')),
        );
      }
    } finally {
      if (mounted) setState(() => _saving = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final isEdit = widget.initial != null;
    return AlertDialog(
      title: Text(isEdit ? 'Editar modificador' : 'Nuevo modificador'),
      content: SizedBox(
        width: 380,
        child: Form(
          key: _formKey,
          child: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              TextFormField(
                controller: _nameCtrl,
                decoration: const InputDecoration(
                  labelText: 'Nombre',
                  hintText: 'Ej: Extra queso, Sin cebolla, Aguacate',
                ),
                validator: (v) =>
                    v == null || v.trim().isEmpty ? 'Requerido' : null,
                textCapitalization: TextCapitalization.sentences,
              ),
              const SizedBox(height: 12),
              Row(children: [
                Expanded(
                  child: TextFormField(
                    controller: _deltaCtrl,
                    decoration: const InputDecoration(
                      labelText: 'Delta precio (USD)',
                      prefixText: r'$ ',
                      hintText: '0.50 o -0.30',
                    ),
                    keyboardType: const TextInputType.numberWithOptions(
                        decimal: true, signed: true),
                    validator: (v) =>
                        double.tryParse(v ?? '') == null ? 'Numero requerido' : null,
                  ),
                ),
                const SizedBox(width: 12),
                Expanded(
                  child: TextFormField(
                    controller: _orderCtrl,
                    decoration: const InputDecoration(labelText: 'Orden visual'),
                    keyboardType: TextInputType.number,
                    validator: (v) =>
                        int.tryParse(v ?? '') == null ? 'Entero requerido' : null,
                  ),
                ),
              ]),
              const SizedBox(height: 12),
              Row(children: [
                Expanded(
                  child: TextFormField(
                    controller: _minCtrl,
                    decoration: const InputDecoration(labelText: 'Cant. min'),
                    keyboardType: TextInputType.number,
                    validator: (v) {
                      final n = int.tryParse(v ?? '');
                      if (n == null) return 'Entero';
                      if (n < 0) return '>= 0';
                      return null;
                    },
                  ),
                ),
                const SizedBox(width: 12),
                Expanded(
                  child: TextFormField(
                    controller: _maxCtrl,
                    decoration: const InputDecoration(labelText: 'Cant. max'),
                    keyboardType: TextInputType.number,
                    validator: (v) {
                      final max = int.tryParse(v ?? '');
                      final min = int.tryParse(_minCtrl.text);
                      if (max == null) return 'Entero';
                      if (min != null && max < min) return '>= min';
                      return null;
                    },
                  ),
                ),
                const SizedBox(width: 12),
                Expanded(
                  child: TextFormField(
                    controller: _defCtrl,
                    decoration: const InputDecoration(labelText: 'Cant. def.'),
                    keyboardType: TextInputType.number,
                    validator: (v) {
                      final def = int.tryParse(v ?? '');
                      final min = int.tryParse(_minCtrl.text) ?? 0;
                      final max = int.tryParse(_maxCtrl.text) ?? 1;
                      if (def == null) return 'Entero';
                      if (def < min || def > max) return '$min–$max';
                      return null;
                    },
                  ),
                ),
              ]),
            ],
          ),
        ),
      ),
      actions: [
        TextButton(
          onPressed: _saving ? null : () => Navigator.pop(context),
          child: const Text('Cancelar'),
        ),
        FilledButton(
          onPressed: _saving ? null : _submit,
          child: _saving
              ? const SizedBox(
                  width: 18, height: 18,
                  child: CircularProgressIndicator(strokeWidth: 2),
                )
              : Text(isEdit ? 'Guardar' : 'Crear'),
        ),
      ],
    );
  }
}

// ── Etapa 3: selector de tags ─────────────────────────────────────────────────

/// Mapa de tags permitidos → (icono, label, color).
const Map<String, (String, String, Color)> _allowedTags = {
  'vegano':      ('🌿', 'Vegano',      Color(0xFF2E7D32)),
  'vegetariano': ('🥗', 'Vegetariano', Color(0xFF558B2F)),
  'picante':     ('🌶', 'Picante',     Color(0xFFB71C1C)),
  'sin_gluten':  ('🌾', 'Sin gluten',  Color(0xFF1565C0)),
  'sin_lactosa': ('🥛', 'Sin lactosa', Color(0xFF6A1B9A)),
  'nuevo':       ('✨', 'Nuevo',        Color(0xFFE65100)),
  'popular':     ('🔥', 'Popular',     Color(0xFFAD1457)),
};

/// Widget de chips multi-selección para asignar tags al plato.
class _TagSelector extends StatefulWidget {
  final List<String> current;
  final Future<void> Function(List<String> tags) onSave;

  const _TagSelector({required this.current, required this.onSave});

  @override
  State<_TagSelector> createState() => _TagSelectorState();
}

class _TagSelectorState extends State<_TagSelector> {
  late Set<String> _selected;
  bool _saving = false;

  @override
  void initState() {
    super.initState();
    _selected = Set<String>.from(widget.current);
  }

  @override
  void didUpdateWidget(_TagSelector old) {
    super.didUpdateWidget(old);
    // Sincronizar si la receta se recargó.
    if (old.current != widget.current) {
      _selected = Set<String>.from(widget.current);
    }
  }

  Future<void> _toggle(String tag) async {
    final next = Set<String>.from(_selected);
    if (next.contains(tag)) {
      next.remove(tag);
    } else {
      next.add(tag);
    }
    setState(() {
      _selected = next;
      _saving = true;
    });
    try {
      await widget.onSave(next.toList());
    } finally {
      if (mounted) setState(() => _saving = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    return Wrap(
      spacing: 8,
      runSpacing: 8,
      children: [
        for (final entry in _allowedTags.entries)
          FilterChip(
            label: Text('${entry.value.$1} ${entry.value.$2}'),
            selected: _selected.contains(entry.key),
            onSelected: _saving ? null : (_) => _toggle(entry.key),
            selectedColor: entry.value.$3.withValues(alpha: 0.2),
            checkmarkColor: entry.value.$3,
            labelStyle: TextStyle(
              color: _selected.contains(entry.key)
                  ? entry.value.$3
                  : null,
              fontWeight: _selected.contains(entry.key)
                  ? FontWeight.w600
                  : FontWeight.normal,
            ),
            side: _selected.contains(entry.key)
                ? BorderSide(color: entry.value.$3, width: 1.5)
                : null,
          ),
      ],
    );
  }
}
