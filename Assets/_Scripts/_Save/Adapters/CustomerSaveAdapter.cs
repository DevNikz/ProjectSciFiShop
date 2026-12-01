using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Saves one customer: where it stands, what it is doing, its place in the checkout line and what it carries.
/// Put it on the Customer prefab (next to CustomerAI) and add it to that prefab's ES3 Auto Save
/// "Components To Save". The prefab also needs an ES3Prefab. Do not save the Transform, the children or
/// CustomerAI with Easy Save: this component moves the customer the NavMesh way, and height, cash and what
/// the customer wants are re-rolled on load.
/// Products are saved as references (the products are ES3Prefab Carriables). If a reference does not
/// resolve, a fresh product is spawned from its saved ProductDefinition.
/// </summary>
[RequireComponent(typeof(CustomerAI))]
public class CustomerSaveAdapter : SaveParticipant
{
    // Saved by Easy Save (public fields of a listed component).
    public Vector3 position;
    public float yaw;
    public CustomerState state;
    public bool isInQueue;
    public int queueIndex = -1;
    public float remainingLifetime = -1f;

    // Same length: one pair per carried product.
    public List<Carriable> basketProducts = new();
    public List<ProductDefinition> basketDefinitions = new();

    CustomerAI _customer;

    protected override void Awake()
    {
        base.Awake();
        _customer = GetComponent<CustomerAI>();
    }

    public override void BeforeSave()
    {
        position = transform.position;
        yaw = transform.eulerAngles.y;
        state = _customer.State;
        isInQueue = _customer.IsInQueue;
        queueIndex =
            isInQueue && _customer.CheckoutQueue != null
                ? _customer.CheckoutQueue.IndexOf(_customer)
                : -1;
        remainingLifetime = _customer.RemainingLifetime;

        _customer.GetBasket(basketProducts);
        basketDefinitions.Clear();
        foreach (var carriable in basketProducts)
            basketDefinitions.Add(
                carriable.TryGetComponent(out ProductCarriable product) ? product.Definition : null
            );
    }

    public override void BeforeLoad() => _customer.DiscardForLoad();

    public override void AfterLoad()
    {
        _customer.WarpTo(position, yaw);

        if (state == CustomerState.Leaving)
        {
            _customer.LeaveStore();
            return;
        }

        _customer.RestoreBasket(ResolveBasket());
        if (isInQueue && queueIndex >= 0)
            _customer.ResumeInQueue(queueIndex);
        else
            _customer.ResumeShopping(remainingLifetime);
    }

    // The saved products, with a fresh one spawned for each reference that did not resolve.
    List<Carriable> ResolveBasket()
    {
        var resolved = new List<Carriable>();
        int count = Mathf.Max(basketProducts.Count, basketDefinitions.Count);
        int respawned = 0,
            lost = 0;
        for (int i = 0; i < count; i++)
        {
            var carriable = i < basketProducts.Count ? basketProducts[i] : null;
            if (carriable == null)
            {
                var definition = i < basketDefinitions.Count ? basketDefinitions[i] : null;
                var spawned =
                    definition != null
                        ? ProductPool.Spawn(definition, transform.position, transform.rotation)
                        : null;
                if (spawned == null)
                {
                    lost++;
                    continue;
                }
                carriable = spawned.Carriable;
                respawned++;
            }
            resolved.Add(carriable);
        }
        if (respawned > 0 || lost > 0)
            Debug.LogWarning(
                $"{name}: {respawned} basket item(s) were respawned from their definition, {lost} could not be restored.",
                this
            );
        return resolved;
    }
}
