using System;
using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(Interactable))]
public class ShelfInventory : MonoBehaviour
{
    [SerializeField]
    string shelfName = "Shelf";

    [Tooltip(
        "Empty transforms marking item pivots. One product fits in each slot. Used only when there is no Shelf Slot Layout."
    )]
    [SerializeField]
    Transform[] slots = Array.Empty<Transform>();

    [Tooltip(
        "Optional. Each layout supplies slots (generated grid or scene references), in this order, and replaces the Slots list above. Empty = every Shelf Slot Layout on this object and its children, in hierarchy order."
    )]
    [SerializeField]
    ShelfSlotLayout[] slotLayouts = Array.Empty<ShelfSlotLayout>();

    [Tooltip(
        "Where customers stand to collect products. Place this on the floor in front of the shelf. Falls back to one metre in front of the shelf."
    )]
    [SerializeField]
    Transform customerPickupPoint;

    public Vector3 CustomerPickupPosition =>
        customerPickupPoint != null
            ? customerPickupPoint.position
            : transform.position + transform.forward;

    [Serializable]
    struct AutoFillEntry
    {
        [Tooltip("Product to spawn. Its prefab needs a ShelfProduct.")]
        public ProductDefinition definition;

        [Tooltip("Units to spawn (min 0).")]
        public int count;
    }

    [Header("Debug")]
    [Tooltip("Debug: fill this shelf with the items below when the game starts.")]
    [SerializeField]
    bool autoFillOnStart;

    [Tooltip("Debug: what to spawn, in order, until the shelf is full.")]
    [SerializeField]
    AutoFillEntry[] autoFillItems = Array.Empty<AutoFillEntry>();

    sealed class Entry
    {
        public Carriable item;
        public ShelfProduct product;
        public Transform slot;
        public Transform previousParent;
        public bool gravity;
        public bool kinematic;
        public int storedFrame;
        public CustomerAI customer;
    }

    readonly List<Entry> entries = new();
    readonly HashSet<Transform> reserved = new(); // slots claimed by items still flying in from a box
    Interactable interactable;
    public event Action Changed;
    public event Action<string> PlacementRejected;
    public string ShelfName => shelfName;
    public int Count => entries.Count;
    List<Transform> activeSlots; // built on first use: the stock UI can ask before this Awake runs
    IReadOnlyList<Transform> ActiveSlots => activeSlots ??= BuildActiveSlots();
    public int Capacity => ActiveSlots.Count;

    /// <summary>Available physical stock, excluding items another shopper already reserved.</summary>
    public void GetAvailableProducts(List<ProductCarriable> products)
    {
        foreach (var entry in entries)
            if (
                entry.customer == null
                && entry.item != null
                && entry.item.isActiveAndEnabled
                && entry.item.TryGetComponent<ProductCarriable>(out var product)
                && product.Definition != null
            )
                products.Add(product);
    }

    public bool TryReserveProduct(ProductCarriable product, CustomerAI customer)
    {
        if (product == null)
            return false;
        // Match by GameObject: entry.item is the Carriable, product is its ProductCarriable companion.
        var entry = entries.Find(candidate =>
            candidate.item != null && candidate.item.gameObject == product.gameObject
        );
        if (!isActiveAndEnabled || customer == null || entry == null || entry.customer != null)
            return false;
        entry.customer = customer;
        return true;
    }

    public bool TryCollectProduct(ProductCarriable product, CustomerAI customer)
    {
        if (product == null)
            return false;
        var entry = entries.Find(candidate =>
            candidate.item != null && candidate.item.gameObject == product.gameObject
        );
        if (!isActiveAndEnabled || entry == null || customer == null || entry.customer != customer)
            return false;
        ReleaseEntry(entry);
        return true;
    }

    public void ReleaseCustomerReservations(CustomerAI customer)
    {
        foreach (var entry in entries)
            if (entry.customer == customer)
                entry.customer = null;
    }

    void Awake() => interactable = GetComponent<Interactable>();

    // Every layout's slots in order. With no layout at all, the old Slots list is used.
    List<Transform> BuildActiveSlots()
    {
        var layouts =
            slotLayouts != null && slotLayouts.Length > 0
                ? slotLayouts
                : GetComponentsInChildren<ShelfSlotLayout>(true);
        var list = new List<Transform>();
        int found = 0;
        foreach (var layout in layouts)
        {
            if (layout == null)
                continue;
            found++;
            list.AddRange(layout.Slots);
        }
        if (found == 0 && slots != null)
            list.AddRange(slots);
        return list;
    }

    void OnEnable() => interactable.OnInteractEvent += HandleInteract;

    void Start()
    {
        if (!autoFillOnStart)
            return;
        if (!string.IsNullOrEmpty(SaveSession.PendingSlot)) // the save puts the stock back
            Debug.Log($"{name}: auto-fill skipped, a save is about to load.", this);
        else
            AutoFill();
    }

    [ContextMenu("Debug: fill shelf now")]
    void AutoFill()
    {
        if (!Application.isPlaying)
        {
            Debug.LogWarning($"{name}: enter Play Mode to fill the shelf.", this);
            return;
        }

        int free = Capacity - Count - reserved.Count;
        int stocked = 0;
        bool stopped = false;
        foreach (var fill in autoFillItems)
        {
            if (stopped)
                break;
            var prefab = fill.definition != null ? fill.definition.Prefab : null;
            if (prefab == null || prefab.GetComponent<ShelfProduct>() == null)
            {
                Debug.LogWarning(
                    $"{name}: auto-fill entry has no definition, prefab or ShelfProduct, skipped.",
                    this
                );
                continue;
            }

            for (int i = 0; i < fill.count; i++)
            {
                if (free <= 0)
                {
                    Debug.LogWarning($"{name}: shelf full, auto-fill stopped.", this);
                    stopped = true;
                    break;
                }
                var item = ProductPool.Spawn(
                    fill.definition,
                    transform.position,
                    Quaternion.identity
                );
                if (item == null)
                {
                    Debug.LogWarning($"{name}: could not spawn '{prefab.name}'.", this);
                    stopped = true;
                    break;
                }
                if (!TryStoreFromBox(item.Carriable))
                {
                    ProductPool.Release(item);
                    Debug.LogWarning(
                        $"{name}: could not stock '{prefab.name}', auto-fill stopped.",
                        this
                    );
                    stopped = true;
                    break;
                }
                free--;
                stocked++;
            }
        }
        Debug.Log($"{name}: auto-fill stocked {stocked} item(s).", this);
        Changed?.Invoke();
    }

    void OnValidate()
    {
        if (autoFillItems == null)
            return;
        for (int i = 0; i < autoFillItems.Length; i++)
        {
            var fill = autoFillItems[i];
            fill.count = Mathf.Max(0, fill.count);
            autoFillItems[i] = fill;

            if (fill.definition == null)
                Debug.LogWarning($"{name}: auto-fill entry {i} has no definition.", this);
            else if (fill.definition.Prefab == null)
                Debug.LogWarning($"{name}: '{fill.definition.name}' has no prefab.", this);
            else if (fill.definition.Prefab.GetComponent<ShelfProduct>() == null)
                Debug.LogWarning(
                    $"{name}: prefab '{fill.definition.Prefab.name}' has no ShelfProduct.",
                    this
                );
        }
    }

    void OnDisable()
    {
        if (interactable != null)
            interactable.OnInteractEvent -= HandleInteract;
        while (entries.Count > 0)
            ReleaseEntry(entries[entries.Count - 1], defer: true); // parent may be deactivating
        reserved.Clear();
    }

    void HandleInteract(Interactor who)
    {
        if (who != null && !who.IsHolding && entries.Count > 0)
            TryTake(entries[entries.Count - 1].item, who);
    }

    public Transform GetPlacementSlot(Carriable item)
    {
        if (
            item == null
            || item.GetComponent<ShelfProduct>() == null
            || item.GetComponent<ShelfProduct>().Shelf != null
        )
            return null;
        foreach (var slot in ActiveSlots)
            if (
                slot != null
                && !reserved.Contains(slot)
                && !entries.Exists(entry => entry.slot == slot)
            )
                return slot;
        return null;
    }

    /// <summary>Newest stocked item of this product (null productId = any product), else null.</summary>
    public Carriable FindLastStored(string productId)
    {
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            var entry = entries[i];
            if (entry.item == null || entry.product == null)
                continue;
            if (productId == null || entry.product.ProductId == productId)
                return entry.item;
        }
        return null;
    }

    /// <summary>The stocked items and the index of the slot each one sits in (for saving).</summary>
    public void GetStored(List<Carriable> items, List<int> slotIndices)
    {
        items.Clear();
        slotIndices.Clear();
        foreach (var entry in entries)
        {
            if (entry.item == null)
                continue;
            int index = -1;
            for (int i = 0; i < ActiveSlots.Count; i++)
                if (ActiveSlots[i] == entry.slot)
                {
                    index = i;
                    break;
                }
            if (index < 0)
                continue;
            items.Add(entry.item);
            slotIndices.Add(index);
        }
    }

    /// <summary>
    /// For loading a save: stocks the item in that slot. An item that comes back inactive (or still
    /// waiting in the pool) is woken up first. False, with a warning saying why, if it can't be stocked.
    /// </summary>
    public bool TryRestoreStored(Carriable item, int slotIndex)
    {
        if (item == null)
            return RejectRestore(item, "the saved item is missing");
        if (slotIndex < 0 || slotIndex >= ActiveSlots.Count)
            return RejectRestore(
                item,
                $"slot {slotIndex} does not exist ({ActiveSlots.Count} slots)"
            );
        var slot = ActiveSlots[slotIndex];
        if (slot == null)
            return RejectRestore(item, $"slot {slotIndex} was destroyed");
        var product = item.GetComponent<ShelfProduct>();
        if (product == null)
            return RejectRestore(item, "it has no ShelfProduct");
        if (product.Shelf != null)
            return RejectRestore(item, "it is already on a shelf");
        if (entries.Exists(entry => entry.slot == slot))
            return RejectRestore(item, $"slot {slotIndex} is taken");

        item.transform.SetParent(null, true); // so "previous parent" is the world, not the saved slot
        EnsureAwake(item);
        if (item.Body == null)
            return RejectRestore(item, "it has no Rigidbody (it never woke up)");
        StoreAtSlot(item, product, slot);
        return true;
    }

    bool RejectRestore(Carriable item, string reason)
    {
        string itemName = item != null ? item.name : "(missing)";
        Debug.LogWarning($"{name}: could not restore '{itemName}': {reason}.", this);
        return false;
    }

    // A stocked item must be active. Saves can bring it back inactive, disabled, or still idle in the pool.
    void EnsureAwake(Carriable item)
    {
        bool pooledIdle = CarriablePool.IsPooledIdle(item);
        bool activeSelf = item.gameObject.activeSelf;
        if (!pooledIdle && activeSelf && item.enabled && item.gameObject.activeInHierarchy)
            return;

        Debug.LogWarning(
            $"{name}: '{item.name}' was not awake when restored (activeSelf {activeSelf}, "
                + $"activeInHierarchy {item.gameObject.activeInHierarchy}, Carriable enabled {item.enabled}, "
                + $"pooled idle {pooledIdle}). Waking it up.",
            item
        );
        if (pooledIdle)
            CarriablePool.TryClaimIdle(item); // in use again, so the pool never hands it out a second time
        if (!item.gameObject.activeSelf)
            item.gameObject.SetActive(true);
        item.enabled = true;
    }

    /// <summary>The slot at this index (the order GetStored uses), or null if there is no such slot.</summary>
    public Transform GetSlot(int slotIndex) =>
        slotIndex >= 0 && slotIndex < ActiveSlots.Count ? ActiveSlots[slotIndex] : null;

    public Transform GetStoredSlot(ShelfProduct product)
    {
        var entry = entries.Find(candidate => candidate.product == product);
        return entry != null ? entry.slot : null;
    }

    public bool TryStore(Carriable item)
    {
        if (!isActiveAndEnabled || item == null || !item.IsHeld || item.Body == null)
            return false;
        var product = item.GetComponent<ShelfProduct>();
        if (product == null || product.Shelf != null)
        {
            PlacementRejected?.Invoke("This item cannot be stocked");
            return false;
        }
        var slot = GetPlacementSlot(item);
        if (slot == null)
        {
            PlacementRejected?.Invoke("Shelf full");
            return false;
        }

        item.Drop();
        StoreAtSlot(item, product, slot);
        return true;
    }

    /// <summary>Stores an item that was just released from a CardboardBox.</summary>
    public bool TryStoreFromBox(Carriable item)
    {
        if (!isActiveAndEnabled || item == null || item.Body == null)
            return false;
        var product = item.GetComponent<ShelfProduct>();
        var slot = GetPlacementSlot(item);
        if (product == null || slot == null)
            return false;
        StoreAtSlot(item, product, slot);
        return true;
    }

    /// <summary>Claims a free slot for an item about to arrive from a box. Null (and PlacementRejected) if it can't.</summary>
    public Transform TryReserveSlot(Carriable item)
    {
        if (!isActiveAndEnabled || item == null)
            return null;
        var product = item.GetComponent<ShelfProduct>();
        if (product == null || product.Shelf != null)
        {
            PlacementRejected?.Invoke("This item cannot be stocked");
            return null;
        }
        var slot = GetPlacementSlot(item);
        if (slot == null)
        {
            PlacementRejected?.Invoke("Shelf full");
            return null;
        }
        reserved.Add(slot);
        return slot;
    }

    public void CancelReservation(Transform slot)
    {
        if (slot != null)
            reserved.Remove(slot);
    }

    /// <summary>Stores an item that arrived at a slot claimed with TryReserveSlot. The claim is used up either way.</summary>
    public bool TryStoreFromBox(Carriable item, Transform reservedSlot)
    {
        if (reservedSlot == null || !reserved.Remove(reservedSlot))
            return false;
        if (!isActiveAndEnabled || item == null || item.Body == null)
            return false;
        var product = item.GetComponent<ShelfProduct>();
        if (
            product == null
            || product.Shelf != null
            || entries.Exists(entry => entry.slot == reservedSlot)
        )
            return false;
        StoreAtSlot(item, product, reservedSlot);
        return true;
    }

    void StoreAtSlot(Carriable item, ShelfProduct product, Transform slot)
    {
        var body = item.Body;
        var entry = new Entry
        {
            item = item,
            product = product,
            slot = slot,
            previousParent = item.transform.parent,
            gravity = body.useGravity,
            kinematic = body.isKinematic,
            storedFrame = Time.frameCount,
        };
        if (item.IsLodFrozen) // the LOD made it kinematic: the loose state to give back is a normal body
        {
            entry.kinematic = false;
            item.IsLodFrozen = false;
        }
        body.linearVelocity = Vector3.zero;
        body.angularVelocity = Vector3.zero;
        body.useGravity = false;
        body.isKinematic = true;
        PlaceAtSlot(item, product, slot);
        product.Shelf = this;
        entries.Add(entry);
        Changed?.Invoke();
    }

    static void PlaceAtSlot(Carriable item, ShelfProduct product, Transform slot)
    {
        item.transform.SetParent(slot, false);
        item.transform.localPosition = product.PlacementOffset;
        item.transform.localRotation = product.PlacementRotation;
    }

    // A stocked item must stay kinematic on its slot. Anything that makes it dynamic lets it fall.
    static bool IsPinnedToSlot(Entry entry) =>
        entry.item.Body != null
        && entry.item.Body.isKinematic
        && entry.item.transform.parent == entry.slot;

    void RepinEntry(Entry entry)
    {
        var item = entry.item;
        Debug.LogWarning(
            $"{name}: '{item.name}' was made dynamic while stocked (IsLodFrozen {item.IsLodFrozen}, "
                + $"{Time.frameCount - entry.storedFrame} frame(s) after stocking). Pinning it back.",
            item
        );
        var body = item.Body;
        if (!body.isKinematic) // velocity can't be set on a kinematic body
        {
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
        }
        body.useGravity = false;
        body.isKinematic = true;
        item.IsLodFrozen = false;
        PlaceAtSlot(item, entry.product, entry.slot);
    }

    public bool TryTake(Carriable item, Interactor who)
    {
        var entry = entries.Find(candidate => candidate.item == item);
        if (entry == null || item == null || who == null || who.Carrier.AreHandsFull)
            return false;
        item.transform.SetParent(entry.previousParent, true);
        item.Body.isKinematic = entry.kinematic;
        item.Body.useGravity = entry.gravity;
        if (!who.Carrier.TryGrab(item))
        {
            item.Body.isKinematic = true;
            item.Body.useGravity = false;
            PlaceAtSlot(item, entry.product, entry.slot);
            return false;
        }
        entry.product.Shelf = null;
        entries.Remove(entry);
        Changed?.Invoke();
        return true;
    }

    /// <param name="defer">True when called while a parent may be deactivating: the item is put back in the world next frame.</param>
    public void Release(Carriable item, bool defer = false)
    {
        var entry = entries.Find(candidate => candidate.item == item);
        if (entry != null)
            ReleaseEntry(entry, defer);
    }

    void ReleaseEntry(Entry entry, bool defer = false)
    {
        // TEMP DIAGNOSTIC: who is taking items off the shelf (the stack names the caller).
        Debug.LogWarning(
            $"{name}: [diag] ReleaseEntry '{(entry.item != null ? entry.item.name : "(destroyed)")}' "
                + $"defer={defer} frame={Time.frameCount}\n{new System.Diagnostics.StackTrace(1, true)}",
            this
        );
        if (entry.product != null)
            entry.product.Shelf = null;
        entries.Remove(entry);
        if (defer)
            NextFrame.Run(() => RestoreItemToWorld(entry)); // SetParent is illegal during deactivation
        else
            RestoreItemToWorld(entry);
        Changed?.Invoke();
    }

    void RestoreItemToWorld(Entry entry)
    {
        if (entry.item == null || entry.item.Body == null)
            return;
        // Taken or stocked again before the deferred step ran: leave it alone.
        if (entry.product != null && entry.product.Shelf != null)
            return;
        entry.item.transform.SetParent(entry.previousParent, true);
        entry.item.Body.isKinematic = entry.kinematic;
        entry.item.Body.useGravity = entry.gravity;
    }

    public void GetStock(Dictionary<string, int> stock, Dictionary<string, string> names)
    {
        stock.Clear();
        names.Clear();
        foreach (var entry in entries)
        {
            if (entry.product == null)
                continue;
            string id = entry.product.ProductId;
            stock.TryGetValue(id, out int count);
            stock[id] = count + 1;
            names[id] = entry.product.DisplayName;
        }
    }

    void LateUpdate()
    {
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            string reason = GetDropReason(entries[i]);
            if (reason == null)
            {
                if (!IsPinnedToSlot(entries[i]))
                    RepinEntry(entries[i]);
                continue;
            }
            Debug.Log($"{name}: an item left the shelf ({reason}).", this);
            ReleaseEntry(entries[i]);
        }
    }

    // Null while the entry is still properly stocked.
    static string GetDropReason(Entry entry)
    {
        if (entry.item == null)
            return "it was destroyed";
        if (entry.product == null)
            return $"'{entry.item.name}' lost its ShelfProduct";
        if (entry.slot == null)
            return $"'{entry.item.name}' lost its slot";
        if (entry.item.IsHeld)
            return $"'{entry.item.name}' was picked up";
        if (entry.item.IsClaimed)
            return $"'{entry.item.name}' was grabbed";
        if (entry.item.transform.parent != entry.slot)
            return $"'{entry.item.name}' was moved off its slot";
        return null;
    }
}
