using System.Collections;
using DG.Tweening;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Changes scene behind a full-screen fade, with a loading bar. One persistent object, made on first use
/// from the Resources/SceneTransition prefab (like InputManager). With no prefab (or a prefab with no
/// Cover) the cover, bar and label are built in code, looking like UIStyle.Transition. With waitForSave the cover stays up until SaveManager has put the loaded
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

    [Header("Cover (all optional: no Cover = built in code from the UI Style)")]
    [Tooltip("Black full-screen group that fades in and out. Its object is hidden while idle.")]
    [SerializeField]
    CanvasGroup cover;

    [Tooltip("Image set to Filled (Horizontal). Shows the load progress.")]
    [SerializeField]
    Image barFill;

    [SerializeField]
    TMP_Text label;

    [Header("Generated UI (only used when there is no Cover)")]
    [Tooltip("Look of the generated cover. Empty = Resources/UIStyle, else the default look.")]
    [SerializeField]
    UIStyle style;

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
    Texture2D _whiteTexture;
    Sprite _whiteSprite;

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
            BuildCover();
        SetCoverVisible(false);
    }

    void OnApplicationQuit() => _quitting = true;

    void OnDestroy()
    {
        if (_instance == this)
            _instance = null;
        if (_whiteSprite != null)
            Destroy(_whiteSprite);
        if (_whiteTexture != null)
            Destroy(_whiteTexture);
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

    // Style order: assigned asset, Resources/UIStyle, built-in default.
    UIStyle ResolveStyle()
    {
        if (style != null)
            return style;
        var resourceStyle = Resources.Load<UIStyle>("UIStyle");
        return resourceStyle != null ? resourceStyle : UIStyle.Fallback;
    }

    // Builds Canvas > Cover (CanvasGroup) > Track > Fill, and Label. Bar and label sit under the cover so
    // they hide and fade with it. On failure the cover stays null and scenes change without a fade.
    void BuildCover()
    {
        GameObject canvasObject = null;
        try
        {
            var look = ResolveStyle().Transition;

            var canvasRect = CreateUIObject("Canvas", transform);
            canvasObject = canvasRect.gameObject;
            var canvas = canvasObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = short.MaxValue;
            var scaler = canvasObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;
            canvasObject.AddComponent<GraphicRaycaster>();

            var coverImage = CreateImage("Cover", canvasRect, look.coverColor);
            coverImage.raycastTarget = true;
            StretchToParent(coverImage.rectTransform);
            var coverGroup = coverImage.gameObject.AddComponent<CanvasGroup>();

            var track = CreateImage("Bar", coverImage.rectTransform, look.barTrackColor);
            var trackRect = track.rectTransform;
            AnchorToBottomCenter(trackRect, look.barWidth, look.barHeight, look.barBottomOffset);

            var fill = CreateImage("Fill", trackRect, look.barFillColor);
            StretchToParent(fill.rectTransform);
            fill.sprite = GetWhiteSprite();
            fill.type = Image.Type.Filled;
            fill.fillMethod = Image.FillMethod.Horizontal;
            fill.fillOrigin = (int)Image.OriginHorizontal.Left;
            fill.fillAmount = 0f;

            var labelRect = CreateUIObject("Label", coverImage.rectTransform);
            float labelHeight = look.labelStyle.size * 2f;
            AnchorToBottomCenter(
                labelRect,
                look.barWidth,
                labelHeight,
                look.barBottomOffset + look.barHeight + look.labelGap
            );
            var text = labelRect.gameObject.AddComponent<TextMeshProUGUI>();
            text.raycastTarget = false;
            look.labelStyle.Apply(text);

            cover = coverGroup;
            barFill = fill;
            label = text;
        }
        catch (System.Exception e)
        {
            Debug.LogWarning(
                $"{name}: could not build the cover ({e.Message}), so scenes change without a fade.",
                this
            );
            if (canvasObject != null)
                Destroy(canvasObject);
            cover = null;
            barFill = null;
            label = null;
        }
    }

    static RectTransform CreateUIObject(string objectName, Transform parent)
    {
        var rect = new GameObject(objectName, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        return rect;
    }

    static void StretchToParent(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
    }

    static void AnchorToBottomCenter(RectTransform rect, float width, float height, float bottom)
    {
        rect.anchorMin = new Vector2(0.5f, 0f);
        rect.anchorMax = new Vector2(0.5f, 0f);
        rect.pivot = new Vector2(0.5f, 0f);
        rect.sizeDelta = new Vector2(width, height);
        rect.anchoredPosition = new Vector2(0f, bottom);
    }

    static Image CreateImage(string objectName, Transform parent, Color color)
    {
        var image = CreateUIObject(objectName, parent).gameObject.AddComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
        return image;
    }

    // A filled Image needs a sprite, so the bar gets a 1x1 white one.
    Sprite GetWhiteSprite()
    {
        if (_whiteSprite == null)
        {
            _whiteTexture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            _whiteTexture.SetPixel(0, 0, Color.white);
            _whiteTexture.Apply();
            _whiteSprite = Sprite.Create(
                _whiteTexture,
                new Rect(0f, 0f, 1f, 1f),
                new Vector2(0.5f, 0.5f)
            );
        }
        return _whiteSprite;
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
