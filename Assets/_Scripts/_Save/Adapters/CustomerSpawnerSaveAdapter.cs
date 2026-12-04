using UnityEngine;

/// <summary>
/// Saves the customer spawner's wait until the next customer. Put it next to CustomerSpawner and add it to
/// that object's ES3 Auto Save "Components To Save". The customers themselves are saved by CustomerSaveAdapter;
/// after a load this one makes the spawner track them again and carry on from the saved wait.
/// </summary>
[RequireComponent(typeof(CustomerSpawner))]
public class CustomerSpawnerSaveAdapter : SaveParticipant
{
    // Saved by Easy Save (public fields of a listed component).
    public float secondsUntilNextSpawn;

    CustomerSpawner _spawner;

    protected override void Awake()
    {
        base.Awake();
        _spawner = GetComponent<CustomerSpawner>();
    }

    public override void BeforeSave() => secondsUntilNextSpawn = _spawner.SecondsUntilNextSpawn;

    public override void BeforeLoad() => _spawner.PauseForLoad();

    public override void AfterLoad() => _spawner.RestoreAfterLoad(secondsUntilNextSpawn);
}
