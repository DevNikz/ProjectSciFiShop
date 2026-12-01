using System.Collections;
using DG.Tweening;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Changes scene behind a full-screen fade, with a loading bar. One persistent object, made on first use
/// from the Resources/SceneTransition prefab (like InputManager). With no prefab it still changes scene,
/// just without the fade. With waitForSave the cover stays up until SaveManager has put the loaded
/// save back (SaveSession.IsLoading turns false), so the player never sees the world being rebuilt.
/// Prefab layout: see SETUP.md.
/// </summary>
public class SceneTransition : MonoBehaviour
{
    static SceneTransition _instance;
    static bool _quitting;

    public static SceneTransition Instance
    {
        get
        {
            if (_instance == null && !_quitting)
                Create();
            return _instance;
        }
    }

    [Header("Cover (all optional: no Cover = scenes change without a fade)")]
    [Tooltip("Black full-screen group that fades in and out. Its object is hidden while idle.")]
    [SerializeField]
    CanvasGroup cover;

    [Tooltip("Image set to Filled (Horizontal). Shows the load progress.")]
    [SerializeField]
    Image barFill;

    [SerializeField]
    TMP_Text label;

    [Header("Scenes")]
    [Tooltip("Scene ReturnToMenu loads. It must be in Build Settings.")]
    [SerializeField]
    string menuSceneName = "_MainMenu";

    [Header("Timing")]
    [Tooltip("Seconds to fade in and again to fade out.")]
    [SerializeField, Min(0f)]
    float fadeSeconds = 0.4f;

    [Tooltip("How long to wait for a loaded save before the cover lifts anyway (s).")]
    [SerializeField, Min(1f)]
    float saveWaitTimeout = 10f;

    [Tooltip("How fast the bar catches up with the real progress (fill per second).")]
    [SerializeField, Min(0.1f)]
    float barSpeed = 2f;

    [Header("Text")]
    [SerializeField]
    string loadingText = "Loading...";

    [SerializeField]
    string loadingSaveText = "Loading save...";

    bool _busy;

    /// <summary>True while a scene change is running. Further LoadScene calls are ignored.</summary>
    public bool IsBusy => _busy;

    // Reset statics for "Enter Play Mode without Domain Reload".
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        _instance = null;
        _quitting = false;
    }

    // Uses the Resources/SceneTransition prefab if present, else a bare object (no fade).
    static void Create()
    {
        var prefab = Resources.Load<SceneTransition>("SceneTransition");
        if (prefab != null)
            Instantiate(prefab);
        else
            new GameObject("[SceneTransition]").AddComponent<SceneTransition>();
    }

    void Awake()
    {
        if (_instance != null && _instance != this)
        {
            Destroy(gameObject);
            return;
        }
        _instance = this;
        transform.SetParent(null); // DontDestroyOnLoad needs a root object
        DontDestroyOnLoad(gameObject);

        if (cover == null)
            Debug.LogWarning(
                $"{name}: no Cover (is there a Resources/SceneTransition prefab?), so scenes change without a fade.",
                this
            );
        SetCoverVisible(false);
    }

    void OnApplicationQuit() => _quitting = true;

    void OnDestroy()
    {
        if (_instance == this)
            _instance = null;
    }

    /// <summary>Loads the menu scene behind the fade.</summary>
    public bool ReturnToMenu() => LoadScene(menuSceneName, false);

    /// <summary>
    /// Fades out, loads the scene, then fades back in. False (nothing changed) if a change is already
    /// running or the scene is not in Build Settings. waitForSave keeps the cover up until
    /// SaveSession.IsLoading is false.
    /// </summary>
    public bool LoadScene(string sceneName, bool waitForSave)
    {
        if (_busy)
        {
            Debug.LogWarning($"{name}: already changing scene, '{sceneName}' was ignored.", this);
            return false;
        }
        if (!Application.CanStreamedLevelBeLoaded(sceneName))
        {
            Debug.LogError(
                $"{name}: scene '{sceneName}' is not in Build Settings, so it can't be loaded.",
                this
            );
            return false;
        }
        if (cover == null)
        {
            SceneManager.LoadScene(sceneName);
            return true;
        }

        _busy = true;
        StartCoroutine(Run(sceneName, waitForSave));
        return true;
    }

    IEnumerator Run(string sceneName, bool waitForSave)
    {
        var input = InputManager.Instance;
        if (input != null)
            input.EnterUIMode(this); // frees the cursor and blocks gameplay input until the cover lifts

        SetCoverVisible(true);
        cover.alpha = 0f;
        SetLabel(loadingText);
        float shown = 0f;
        SetBar(shown);
        yield return Fade(1f);

        var op = SceneManager.LoadSceneAsync(sceneName);
        if (op == null)
        {
            Debug.LogError($"{name}: loading scene '{sceneName}' did not start.", this);
        }
        else
        {
            op.allowSceneActivation = false;
            while (op.progress < 0.9f) // Unity holds a scene at 0.9 until it may activate
            {
                shown = Mathf.MoveTowards(
                    shown,
                    op.progress / 0.9f,
                    barSpeed * Time.unscaledDeltaTime
                );
                SetBar(shown);
                yield return null;
            }
            SetBar(1f);
            op.allowSceneActivation = true;
            while (!op.isDone)
                yield return null;

            if (waitForSave && SaveSession.IsLoading)
                yield return WaitForSave();
            yield return null; // one more frame so the loaded world has settled
        }

        yield return Fade(0f);
        SetCoverVisible(false);

        input = InputManager.Instance; // the new scene may have brought its own
        if (input != null)
            input.ExitUIMode(this);
        _busy = false;
    }

    IEnumerator WaitForSave()
    {
        SetLabel(loadingSaveText);
        float giveUpAt = Time.realtimeSinceStartup + saveWaitTimeout;
        while (SaveSession.IsLoading && Time.realtimeSinceStartup < giveUpAt)
            yield return null;

        if (SaveSession.IsLoading)
        {
            Debug.LogWarning(
                $"{name}: the save did not finish loading within {saveWaitTimeout:0} s (is there a SaveManager in the scene?). Showing the game anyway.",
                this
            );
            SaveSession.EndLoad();
        }
    }

    // Unscaled and tied to this object, so a paused game or a destroyed object can't strand the cover.
    YieldInstruction Fade(float alpha) =>
        cover
            .DOFade(alpha, fadeSeconds)
            .SetEase(Ease.InOutSine)
            .SetUpdate(true)
            .SetLink(gameObject)
            .WaitForCompletion();

    void SetCoverVisible(bool visible)
    {
        if (cover == null)
            return;
        cover.gameObject.SetActive(visible);
        cover.blocksRaycasts = visible;
        cover.interactable = visible;
    }

    void SetBar(float value)
    {
        if (barFill != null)
            barFill.fillAmount = Mathf.Clamp01(value);
    }

    void SetLabel(string text)
    {
        if (label != null)
            label.text = text;
    }
}
