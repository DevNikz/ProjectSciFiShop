using System.Collections;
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
    readonly List<Carriable> _restored = new(); // TEMP DIAGNOSTIC: what AfterLoad stocked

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
        int nulls = 0; // TEMP DIAGNOSTIC
        foreach (var definition in definitions)
            if (definition == null)
                nulls++;
        Debug.Log(
            $"{name}: [diag] AfterLoad frame={Time.frameCount}: {definitions.Count} definition(s), {nulls} null, "
                + $"{slotIndices.Count} slot index(es). {DescribeWorldProducts()}",
            this
        );

        _restored.Clear();
        int missing = 0,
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
            _restored.Add(spawned.Carriable);
        }
        if (missing > 0 || failed > 0)
            Debug.LogWarning(
                $"{name}: restored {_restored.Count} of {count} saved item(s). "
                    + $"{missing} had no ProductDefinition (its saved reference did not resolve), {failed} could not be stocked.",
                this
            );
        StartCoroutine(WatchAfterLoad()); // TEMP DIAGNOSTIC
    }

    // TEMP DIAGNOSTIC: how many products exist in the scene right now.
    static string DescribeWorldProducts()
    {
        var all = FindObjectsByType<ProductCarriable>(
            FindObjectsInactive.Include,
            FindObjectsSortMode.None
        );
        int active = 0;
        foreach (var p in all)
            if (p.gameObject.activeInHierarchy)
                active++;
        return $"Products in scene: {all.Length} ({active} active).";
    }

    // TEMP DIAGNOSTIC: where is each restored item at +0.1, 0.5, 1 and 2 seconds?
    IEnumerator WatchAfterLoad()
    {
        float[] checkpoints = { 0.1f, 0.5f, 1f, 2f };
        float elapsed = 0f;
        foreach (float t in checkpoints)
        {
            yield return new WaitForSeconds(t - elapsed);
            elapsed = t;
            var lines = new System.Text.StringBuilder(
                $"{name}: [load watch +{t}s] frame={Time.frameCount} {_restored.Count} restored, "
                    + $"{_shelf.Count} stocked. {DescribeWorldProducts()}"
            );
            int shown = 0;
            foreach (var item in _restored)
            {
                if (++shown > 3)
                    break;
                if (item == null)
                {
                    lines.Append("\n  (destroyed)");
                    continue;
                }
                bool stocked = item.TryGetComponent(out ShelfProduct p) && p.Shelf == _shelf;
                var renderer = item.GetComponentInChildren<Renderer>(true);
                lines.Append(
                    $"\n  {item.name}: activeInHierarchy={item.gameObject.activeInHierarchy} "
                        + $"stocked={stocked} kinematic={(item.Body != null && item.Body.isKinematic)} "
                        + $"parent={(item.transform.parent != null ? item.transform.parent.name : "none")} "
                        + $"pos={item.transform.position} renderer={(renderer != null ? renderer.enabled.ToString() : "none")}"
                );
            }
            Debug.Log(lines.ToString(), this);
        }
    }
}
