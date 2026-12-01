using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Owns the line at one checkout. Queue slot 0 is the customer currently being served.
/// A cashier can call CompleteCheckout(CurrentCustomer) after payment succeeds.
/// </summary>
[DisallowMultipleComponent]
public class CustomerQueue : MonoBehaviour
{
    [SerializeField]
    Transform checkoutPoint;

    [SerializeField]
    Transform exitPoint;

    [Tooltip(
        "Waiting positions behind the checkout point, ordered nearest-to-farthest from the cashier."
    )]
    [SerializeField]
    Transform[] queueSlots = Array.Empty<Transform>();

    [Header("Slot Generation")]
    [Tooltip(
        "How many waiting slots to generate behind the Checkout Point. Capacity is this plus the checkout spot."
    )]
    [SerializeField, Min(0)]
    int generatedSlotCount = 5;

    [Tooltip(
        "Distance in metres between generated slots, along the Checkout Point's back direction (-forward)."
    )]
    [SerializeField, Min(0.1f)]
    float slotSpacing = 1f;

    [Tooltip(
        "Replace Queue Slots with generated ones when the scene starts. Turn off to keep hand-placed slots."
    )]
    [SerializeField]
    bool generateOnAwake = true;

    [Header("Testing")]
    [Tooltip(
        "For testing movement before the cashier exists, automatically finish the front customer's checkout."
    )]
    [SerializeField]
    bool autoCompleteCheckout;

    [SerializeField, Min(0.1f)]
    float automaticCheckoutDelay = 3f;

    const string GeneratedContainerName = "Generated Queue Slots";

    readonly List<CustomerAI> customers = new();

    public event Action<CustomerAI> CustomerReady;
    public event Action QueueChanged;

    public CustomerAI CurrentCustomer => customers.Count > 0 ? customers[0] : null;
    public int Count => customers.Count;
    public Transform ExitPoint => exitPoint;

    /// <summary>True when every queue slot and the checkout spot are taken. Join refuses new customers.</summary>
    public bool IsFull => customers.Count > (queueSlots != null ? queueSlots.Length : 0);

    void Awake()
    {
        if (generateOnAwake)
            GenerateQueueSlots();
    }

    public bool Join(CustomerAI customer)
    {
        if (customer == null || customers.Contains(customer))
            return false;
        if (checkoutPoint == null)
        {
            Debug.LogError($"{name}: assign a Checkout Point before spawning customers.", this);
            return false;
        }
        if (IsFull)
            return false;

        customers.Add(customer);
        customer.SetQueue(this);
        RefreshDestinations();
        QueueChanged?.Invoke();
        return true;
    }

    /// <summary>Slot in the line (0 = being served), or -1 if the customer is not in it.</summary>
    public int IndexOf(CustomerAI customer) => customers.IndexOf(customer);

    /// <summary>
    /// Load: joins and re-sorts the line by each customer's saved slot, so customers can rejoin in any order.
    /// </summary>
    public bool JoinRestored(CustomerAI customer)
    {
        if (customer == null || customers.Contains(customer) || checkoutPoint == null || IsFull)
            return false;

        customers.Add(customer);
        customers.Sort((a, b) => a.SavedQueueIndex.CompareTo(b.SavedQueueIndex));
        customer.SetQueue(this);
        RefreshDestinations();
        QueueChanged?.Invoke();
        return true;
    }

    public void Leave(CustomerAI customer)
    {
        if (customer == null || !customers.Remove(customer))
            return;

        RefreshDestinations();
        QueueChanged?.Invoke();
    }

    /// <summary>Called by the cashier only after the order and payment have been accepted.</summary>
    public bool CompleteCheckout(CustomerAI customer)
    {
        if (customer == null || customer != CurrentCustomer || !customer.IsReadyForCheckout)
            return false;

        customers.RemoveAt(0);
        customer.LeaveStore();
        RefreshDestinations();
        QueueChanged?.Invoke();
        return true;
    }

    [ContextMenu("Complete Current Customer")]
    void CompleteCurrentCustomer()
    {
        if (CurrentCustomer != null)
            CompleteCheckout(CurrentCustomer);
    }

    /// <summary>Rebuilds Queue Slots as a straight line behind the Checkout Point.</summary>
    [ContextMenu("Generate Queue Slots")]
    void GenerateQueueSlots()
    {
        if (checkoutPoint == null)
        {
            Debug.LogError($"{name}: assign a Checkout Point before generating queue slots.", this);
            return;
        }

#if UNITY_EDITOR
        if (!Application.isPlaying)
            UnityEditor.Undo.RecordObject(this, "Generate Queue Slots");
#endif
        ClearGeneratedSlots();

        var container = new GameObject(GeneratedContainerName).transform;
        container.SetParent(transform, false);
        var slots = new Transform[generatedSlotCount];
        for (int i = 0; i < slots.Length; i++)
        {
            var slot = new GameObject($"Queue {i + 1}").transform;
            slot.SetParent(container, false);
            slot.SetPositionAndRotation(
                checkoutPoint.position - checkoutPoint.forward * (slotSpacing * (i + 1)),
                checkoutPoint.rotation
            );
            slots[i] = slot;
        }
        queueSlots = slots;

#if UNITY_EDITOR
        if (!Application.isPlaying)
        {
            UnityEditor.Undo.RegisterCreatedObjectUndo(
                container.gameObject,
                "Generate Queue Slots"
            );
            UnityEditor.EditorUtility.SetDirty(this);
        }
#endif
    }

    void ClearGeneratedSlots()
    {
        var existing = transform.Find(GeneratedContainerName);
        if (existing == null)
            return;

#if UNITY_EDITOR
        if (!Application.isPlaying)
        {
            UnityEditor.Undo.DestroyObjectImmediate(existing.gameObject);
            return;
        }
#endif
        existing.SetParent(null); // Destroy is deferred; detach so it is not found again
        Destroy(existing.gameObject);
    }

    internal void NotifyCustomerReady(CustomerAI customer)
    {
        if (customer == CurrentCustomer)
        {
            CustomerReady?.Invoke(customer);
            CustomerNotificationUI.Show("Customer arrived at checkout");
            // The Register owns payment completion. Keep the old automatic route only as a
            // fallback for the queue-only prototype scene where no Register is present.
            bool connectedToCashier = customer.BeginCashierCheckout();
            if (autoCompleteCheckout && !connectedToCashier)
                StartCoroutine(CompleteAfterDelay(customer));
        }
    }

    IEnumerator CompleteAfterDelay(CustomerAI customer)
    {
        yield return new WaitForSeconds(automaticCheckoutDelay);
        if (customer == CurrentCustomer && customer.IsReadyForCheckout)
            CompleteCheckout(customer);
    }

    void RefreshDestinations()
    {
        customers.RemoveAll(customer => customer == null);
        for (int index = 0; index < customers.Count; index++)
        {
            var customer = customers[index];
            if (customer == null)
                continue;

            customer.SetQueuePosition(index, GetTargetFor(index));
        }
    }

    // Keeps the prototype queue locked to its authored marker positions.
    void LateUpdate() => RefreshDestinations();

    Transform GetTargetFor(int index)
    {
        if (index == 0)
            return checkoutPoint;

        if (queueSlots != null && queueSlots.Length > 0)
            return queueSlots[Mathf.Min(index - 1, queueSlots.Length - 1)];
        return checkoutPoint;
    }

    void OnValidate()
    {
        if (queueSlots == null)
            queueSlots = Array.Empty<Transform>();
    }

    void OnDrawGizmos()
    {
        DrawMarker(checkoutPoint, Color.green, "Checkout");
        DrawMarker(exitPoint, Color.red, "Exit");

        if (queueSlots == null)
            return;

        for (int i = 0; i < queueSlots.Length; i++)
        {
            var slot = queueSlots[i];
            DrawMarker(slot, Color.yellow, $"Queue {i + 1}");
            if (i == 0 && checkoutPoint != null && slot != null)
                Gizmos.DrawLine(checkoutPoint.position, slot.position);
            else if (i > 0 && slot != null && queueSlots[i - 1] != null)
                Gizmos.DrawLine(queueSlots[i - 1].position, slot.position);
        }
    }

    static void DrawMarker(Transform marker, Color color, string label)
    {
        if (marker == null)
            return;

        Gizmos.color = color;
        Gizmos.DrawWireSphere(marker.position, 0.3f);
#if UNITY_EDITOR
        UnityEditor.Handles.Label(marker.position + Vector3.up * 0.4f, label);
#endif
    }
}
