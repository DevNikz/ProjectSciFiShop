using UnityEngine;

/// <summary>Physics LOD for Interactables that have a Carriable. The frozen flag lives on the Carriable.</summary>
public class CarriablePhysicsLOD : PhysicsLODBase<Carriable>
{
    protected override bool TryGetItem(Interactable source, out Carriable item) =>
        source.TryGetComponent(out item);

    protected override Rigidbody GetBody(Carriable item) => item.Body;

    // A stocked product is held in place by its shelf (kinematic): the LOD must not thaw it.
    protected override bool IsBusy(Carriable item) =>
        item.IsHeld || item.IsClaimed || IsStocked(item);

    static bool IsStocked(Carriable item) =>
        item.TryGetComponent(out ShelfProduct product) && product.Shelf != null;

    protected override bool IsFrozen(Carriable item) => item.IsLodFrozen;

    protected override void SetFrozen(Carriable item, bool frozen) => item.IsLodFrozen = frozen;
}
