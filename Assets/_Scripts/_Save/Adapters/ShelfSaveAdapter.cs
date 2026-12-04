using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Saves what is stocked on a shelf and in which slot. Put it next to ShelfInventory and add it to that
/// object's ES3 Auto Save "Components To Save". Easy Save does not save the stocked products themselves
/// (SaveManager skips them): only their ProductDefinition and slot are saved, and AfterLoad spawns fresh
/// products into the slots. This avoids relying on Easy Save to link the shelf to respawned products.
/// </summary>
[RequireComponent(typeof(ShelfInventory))]
public class ShelfSaveAdapter : SaveParticipant
{
    // Saved by Easy Save (public fields of a listed component). Same length: one pair per stocked item.
    public List<ProductDefinition> definitions = new();
    public List<int> slotIndices = new();

    ShelfInventory _shelf;

    protected override void Awake()
    {
        base.Awake();
        _shelf = GetComponent<ShelfInventory>();
    }

    public override void BeforeSave()
    {
        var stored = new List<Carriable>();
        var storedSlots = new List<int>();
        _shelf.GetStored(stored, storedSlots);

        definitions.Clear();
        slotIndices.Clear();
        int skipped = 0;
        for (int i = 0; i < stored.Count; i++)
        {
            var definition = stored[i].TryGetComponent(out ProductCarriable product)
                ? product.Definition
                : null;
            if (definition == null)
            {
                skipped++;
                continue;
            }
            definitions.Add(definition);
            slotIndices.Add(storedSlots[i]);
        }
        if (skipped > 0)
            Debug.LogWarning(
                $"{name}: {skipped} stocked item(s) have no ProductDefinition and are not saved.",
                this
            );
    }

    public override void AfterLoad()
    {
        int count = Mathf.Min(definitions.Count, slotIndices.Count);
        int restored = 0,
            missing = 0,
            failed = 0;
        for (int i = 0; i < count; i++)
        {
            var definition = definitions[i];
            if (definition == null)
            {
                missing++;
                continue;
            }
            var slot = _shelf.GetSlot(slotIndices[i]);
            if (slot == null)
            {
                Debug.LogWarning($"{name}: slot {slotIndices[i]} does not exist.", this);
                failed++;
                continue;
            }
            var spawned = ProductPool.Spawn(definition, slot.position, slot.rotation);
            if (spawned == null)
            {
                Debug.LogWarning($"{name}: could not spawn '{definition.name}'.", this);
                failed++;
                continue;
            }
            // TryRestoreStored warns with the reason when it refuses.
            if (!_shelf.TryRestoreStored(spawned.Carriable, slotIndices[i]))
            {
                ProductPool.Release(spawned);
                failed++;
                continue;
            }
            restored++;
        }
        if (missing > 0 || failed > 0)
            Debug.LogWarning(
                $"{name}: restored {restored} of {count} saved item(s). "
                    + $"{missing} had no ProductDefinition (its saved reference did not resolve), {failed} could not be stocked.",
                this
            );
    }
}
