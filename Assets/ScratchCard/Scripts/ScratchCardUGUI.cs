using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Events;
using UnityEngine.UI;

namespace ScratchCard
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(RawImage))]
    public sealed class ScratchCardUGUI : UIBehaviour, IPointerDownHandler, IDragHandler, IPointerUpHandler
    {
        private const int NoPointer = int.MinValue;
        private const string ShaderResourcePath = "Shaders/UIScratchCover";
        private const string ShaderName = "UI/ScratchCard/Cover";

        private static readonly int ScratchMaskId = Shader.PropertyToID("_ScratchMask");
        private static readonly int ScratchMaskScaleOffsetId = Shader.PropertyToID("_ScratchMaskScaleOffset");

        [Header("References")]
        [SerializeField] private RawImage coverImage;
        [SerializeField] private Material materialTemplate;
        [SerializeField] private Texture2D brushTexture;

        [Header("Mask")]
        [SerializeField, Min(32)] private int maskTextureSize = 512;
        [SerializeField] private FilterMode maskFilterMode = FilterMode.Point;
        [SerializeField] private bool resetOnEnable = true;

        [Header("Brush")]
        [SerializeField, Min(1f)] private float brushRadius = 40f;
        [SerializeField, Range(0.05f, 1f)] private float brushSpacing = 0.35f;
        [SerializeField, Range(0.01f, 1f)] private float brushStrength = 1f;
        [SerializeField] private bool smoothBrushFalloff;
        [SerializeField] private bool smoothBrushTextureSampling = true;

        [Header("Grain Brush")]
        [SerializeField] private bool useRandomGrain = true;
        [SerializeField, Min(2)] private int grainBlockSize = 2;
        [SerializeField] private bool alignGrainToMaskGrid = true;
        [SerializeField] private bool quantizeBrushToGrainGrid = true;
        [SerializeField, Range(0f, 1f)] private float grainDensity = 0.65f;
        [SerializeField, Range(0f, 1f)] private float grainStrengthJitter = 0.35f;
        [SerializeField, Range(0f, 1f)] private float cleanCenterRadius = 0.45f;
        [SerializeField, Range(0f, 1f)] private float grainEdgeBlend = 0.35f;
        [SerializeField, Range(0f, 1f)] private float edgeDensityMultiplier = 0.4f;
        [SerializeField, Range(0f, 1f)] private float edgeJitterMultiplier = 1f;
        [SerializeField, Range(0f, 1f)] private float edgeChipChance = 0.18f;
        [SerializeField, Range(0f, 1f)] private float edgeStepJitter = 0.2f;
        [SerializeField] private bool randomizeGrainEveryStamp = true;
        [SerializeField] private int grainSeed = 12037;

        [Header("Interaction")]
        [SerializeField] private bool interactable = true;
        [SerializeField] private bool scratchOnPointerDown = true;
        [SerializeField] private bool disableInteractionWhenComplete;

        [Header("Completion")]
        [SerializeField, Range(0f, 1f)] private float completeThreshold = 0.7f;
        [SerializeField, Range(0f, 0.1f)] private float progressEventStep = 0.01f;
        [SerializeField] private UnityEvent<float> onProgressChanged = new UnityEvent<float>();
        [SerializeField] private UnityEvent onCompleted = new UnityEvent();

        private readonly Color32 coveredPixel = new Color32(0, 0, 0, 255);
        private readonly Color32 revealedPixel = new Color32(255, 255, 255, 255);

        private RectTransform rectTransformCache;
        private Material runtimeMaterial;
        private Texture2D maskTexture;
        private Color32[] maskPixels;
        private float revealedAmount;
        private int activePointerId = NoPointer;
        private Vector2 lastScratchUv;
        private bool hasLastScratchUv;
        private bool isComplete;
        private float lastReportedProgress = -1f;
        private int grainStampIndex;
        private int stampGridOriginX;
        private int stampGridOriginY;

        private Color32[] cachedBrushPixels;
        private int cachedBrushWidth;
        private int cachedBrushHeight;
        private bool warnedUnreadableBrush;

        private bool hasDirtyPixels;

        public float Progress
        {
            get
            {
                if (maskPixels == null || maskPixels.Length == 0)
                {
                    return 0f;
                }

                return Mathf.Clamp01(revealedAmount / maskPixels.Length);
            }
        }

        public bool IsComplete => isComplete;
        public Texture2D MaskTexture => maskTexture;

        public UnityEvent<float> OnProgressChanged => onProgressChanged;
        public UnityEvent OnCompleted => onCompleted;

        protected override void Awake()
        {
            base.Awake();
            CacheReferences();
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            CacheReferences();
            CacheBrushTexture();
            SetupMaterial();
            EnsureMaskTexture();
            RefreshMaterialProperties();

            if (resetOnEnable)
            {
                ResetScratch();
            }
        }

        protected override void OnDestroy()
        {
            ReleaseRuntimeMaterial();
            ReleaseMaskTexture();
            base.OnDestroy();
        }

        protected override void OnRectTransformDimensionsChange()
        {
            base.OnRectTransformDimensionsChange();
            RefreshMaterialProperties();
        }

        private void LateUpdate()
        {
            RefreshMaterialProperties();

            if (hasDirtyPixels)
            {
                ApplyDirtyPixels();
                RaiseProgressIfNeeded(false);
                CheckCompletion();
            }
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (!CanScratch() || activePointerId != NoPointer)
            {
                return;
            }

            if (!TryGetPointerUv(eventData, out Vector2 uv))
            {
                return;
            }

            activePointerId = eventData.pointerId;
            hasLastScratchUv = true;
            lastScratchUv = uv;

            if (scratchOnPointerDown)
            {
                StampAtUv(uv);
            }
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (!CanScratch() || eventData.pointerId != activePointerId)
            {
                return;
            }

            if (TryGetPointerUv(eventData, out Vector2 uv))
            {
                ScratchLineTo(uv);
            }
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            if (eventData.pointerId != activePointerId)
            {
                return;
            }

            activePointerId = NoPointer;
            hasLastScratchUv = false;
        }

        public void SetInteractable(bool value)
        {
            interactable = value;

            if (!interactable)
            {
                activePointerId = NoPointer;
                hasLastScratchUv = false;
            }
        }

        public void ResetScratch()
        {
            CacheReferences();
            CacheBrushTexture();
            SetupMaterial();
            EnsureMaskTexture();

            for (int i = 0; i < maskPixels.Length; i++)
            {
                maskPixels[i] = coveredPixel;
            }

            revealedAmount = 0f;
            isComplete = false;
            activePointerId = NoPointer;
            hasLastScratchUv = false;
            grainStampIndex = 0;
            lastReportedProgress = -1f;
            interactable = true;

            maskTexture.SetPixels32(maskPixels);
            maskTexture.Apply(false, false);
            RefreshMaterialProperties();
            RaiseProgressIfNeeded(true);
        }

        public void RevealAll()
        {
            CacheReferences();
            SetupMaterial();
            EnsureMaskTexture();

            for (int i = 0; i < maskPixels.Length; i++)
            {
                maskPixels[i] = revealedPixel;
            }

            revealedAmount = maskPixels.Length;
            MarkWholeMaskDirty();
            ApplyDirtyPixels();
            isComplete = false;
            RaiseProgressIfNeeded(true);
            CheckCompletion();
        }

        public void ScratchAtNormalizedUv(Vector2 uv)
        {
            if (!CanScratch())
            {
                return;
            }

            uv.x = Mathf.Clamp01(uv.x);
            uv.y = Mathf.Clamp01(uv.y);
            StampAtUv(uv);
        }

        private void CacheReferences()
        {
            if (coverImage == null)
            {
                coverImage = GetComponent<RawImage>();
            }

            if (rectTransformCache == null)
            {
                rectTransformCache = transform as RectTransform;
            }
        }

        private bool CanScratch()
        {
            return isActiveAndEnabled &&
                   interactable &&
                   (!isComplete || !disableInteractionWhenComplete) &&
                   maskPixels != null &&
                   coverImage != null;
        }

        private void SetupMaterial()
        {
            if (coverImage == null)
            {
                return;
            }

            if (runtimeMaterial != null)
            {
                coverImage.material = runtimeMaterial;
                return;
            }

            Material source = null;

            if (materialTemplate != null)
            {
                source = materialTemplate;
            }
            else if (coverImage.material != null && coverImage.material.HasProperty(ScratchMaskId))
            {
                source = coverImage.material;
            }

            if (source != null)
            {
                runtimeMaterial = new Material(source);
            }
            else
            {
                Shader shader = Resources.Load<Shader>(ShaderResourcePath);
                if (shader == null)
                {
                    shader = Shader.Find(ShaderName);
                }

                if (shader == null)
                {
                    Debug.LogError($"ScratchCardUGUI could not find shader '{ShaderName}'.", this);
                    enabled = false;
                    return;
                }

                runtimeMaterial = new Material(shader);
            }

            runtimeMaterial.name = $"{name} Scratch Cover (Instance)";
            coverImage.material = runtimeMaterial;
        }

        private void ReleaseRuntimeMaterial()
        {
            if (runtimeMaterial == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                Destroy(runtimeMaterial);
            }
            else
            {
                DestroyImmediate(runtimeMaterial);
            }

            runtimeMaterial = null;
        }

        private void EnsureMaskTexture()
        {
            int size = Mathf.Max(32, maskTextureSize);

            bool needsTexture = maskTexture == null ||
                                maskTexture.width != size ||
                                maskTexture.height != size ||
                                maskPixels == null ||
                                maskPixels.Length != size * size;

            if (needsTexture)
            {
                ReleaseMaskTexture();

                maskTexture = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
                {
                    name = $"{name} Scratch Mask",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = maskFilterMode
                };

                maskPixels = new Color32[size * size];

                for (int i = 0; i < maskPixels.Length; i++)
                {
                    maskPixels[i] = coveredPixel;
                }

                maskTexture.SetPixels32(maskPixels);
                maskTexture.Apply(false, false);
                revealedAmount = 0f;
            }
        }

        private void ReleaseMaskTexture()
        {
            if (maskTexture == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                Destroy(maskTexture);
            }
            else
            {
                DestroyImmediate(maskTexture);
            }

            maskTexture = null;
            maskPixels = null;
            revealedAmount = 0f;
            hasDirtyPixels = false;
        }

        private void RefreshMaterialProperties()
        {
            if (runtimeMaterial == null || coverImage == null)
            {
                return;
            }

            if (maskTexture != null)
            {
                if (maskTexture.filterMode != maskFilterMode)
                {
                    maskTexture.filterMode = maskFilterMode;
                }

                runtimeMaterial.SetTexture(ScratchMaskId, maskTexture);
            }

            Rect uvRect = coverImage.uvRect;
            float scaleX = Mathf.Approximately(uvRect.width, 0f) ? 1f : 1f / uvRect.width;
            float scaleY = Mathf.Approximately(uvRect.height, 0f) ? 1f : 1f / uvRect.height;
            runtimeMaterial.SetVector(
                ScratchMaskScaleOffsetId,
                new Vector4(scaleX, scaleY, -uvRect.x * scaleX, -uvRect.y * scaleY));
        }

        private void CacheBrushTexture()
        {
            cachedBrushPixels = null;
            cachedBrushWidth = 0;
            cachedBrushHeight = 0;

            if (brushTexture == null)
            {
                return;
            }

            try
            {
                cachedBrushPixels = brushTexture.GetPixels32();
                cachedBrushWidth = brushTexture.width;
                cachedBrushHeight = brushTexture.height;
            }
            catch (UnityException)
            {
                if (!warnedUnreadableBrush)
                {
                    Debug.LogWarning(
                        $"ScratchCardUGUI brush texture '{brushTexture.name}' is not readable. Falling back to the built-in soft circle brush.",
                        this);
                    warnedUnreadableBrush = true;
                }

                cachedBrushPixels = null;
                cachedBrushWidth = 0;
                cachedBrushHeight = 0;
            }
        }

        private bool TryGetPointerUv(PointerEventData eventData, out Vector2 uv)
        {
            uv = default;

            if (rectTransformCache == null)
            {
                return false;
            }

            Camera eventCamera = eventData.pressEventCamera != null
                ? eventData.pressEventCamera
                : eventData.enterEventCamera;

            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    rectTransformCache,
                    eventData.position,
                    eventCamera,
                    out Vector2 localPoint))
            {
                return false;
            }

            Rect rect = rectTransformCache.rect;
            uv = new Vector2(
                Mathf.InverseLerp(rect.xMin, rect.xMax, localPoint.x),
                Mathf.InverseLerp(rect.yMin, rect.yMax, localPoint.y));

            return uv.x >= 0f && uv.x <= 1f && uv.y >= 0f && uv.y <= 1f;
        }

        private void ScratchLineTo(Vector2 uv)
        {
            if (!hasLastScratchUv)
            {
                StampAtUv(uv);
                lastScratchUv = uv;
                hasLastScratchUv = true;
                return;
            }

            float distanceInMaskPixels = Vector2.Distance(lastScratchUv, uv) * Mathf.Max(1, maskTextureSize);
            float spacing = Mathf.Max(1f, brushRadius * brushSpacing);
            int steps = Mathf.Max(1, Mathf.CeilToInt(distanceInMaskPixels / spacing));

            for (int i = 1; i <= steps; i++)
            {
                float t = (float)i / steps;
                StampAtUv(Vector2.Lerp(lastScratchUv, uv, t));
            }

            lastScratchUv = uv;
        }

        private void StampAtUv(Vector2 uv)
        {
            EnsureMaskTexture();

            int size = maskTexture.width;
            float radius = Mathf.Max(1f, brushRadius);
            float centerX = uv.x * (size - 1);
            float centerY = uv.y * (size - 1);
            int minX = Mathf.Clamp(Mathf.FloorToInt(centerX - radius), 0, size - 1);
            int maxX = Mathf.Clamp(Mathf.CeilToInt(centerX + radius), 0, size - 1);
            int minY = Mathf.Clamp(Mathf.FloorToInt(centerY - radius), 0, size - 1);
            int maxY = Mathf.Clamp(Mathf.CeilToInt(centerY + radius), 0, size - 1);
            int grainSalt = useRandomGrain && randomizeGrainEveryStamp ? grainStampIndex++ : 0;
            int blockSize = Mathf.Max(2, grainBlockSize);
            stampGridOriginX = Mathf.FloorToInt(centerX - radius) / blockSize;
            stampGridOriginY = Mathf.FloorToInt(centerY - radius) / blockSize;

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    GetBrushSamplePosition(x, y, centerX, centerY, radius, out float sampleX, out float sampleY);
                    float normalizedX = (sampleX - centerX) / radius;
                    float normalizedY = (sampleY - centerY) / radius;
                    float amount = EvaluateBrush(normalizedX, normalizedY) * brushStrength;
                    amount *= EvaluateGrain(x, y, normalizedX, normalizedY, grainSalt);

                    if (amount <= 0f)
                    {
                        continue;
                    }

                    int index = y * size + x;
                    Color32 current = maskPixels[index];
                    int oldValue = current.r;
                    int nextValue = oldValue + Mathf.RoundToInt((255 - oldValue) * amount);

                    if (nextValue <= oldValue)
                    {
                        continue;
                    }

                    byte value = (byte)Mathf.Clamp(nextValue, 0, 255);
                    maskPixels[index] = new Color32(value, value, value, 255);
                    revealedAmount = Mathf.Min(maskPixels.Length, revealedAmount + (nextValue - oldValue) / 255f);
                    MarkDirtyPixel();
                }
            }
        }

        private void GetBrushSamplePosition(int x, int y, float centerX, float centerY, float radius, out float sampleX, out float sampleY)
        {
            if (!useRandomGrain || !quantizeBrushToGrainGrid)
            {
                sampleX = x;
                sampleY = y;
                return;
            }

            int blockSize = Mathf.Max(2, grainBlockSize);
            int baseX;
            int baseY;

            if (alignGrainToMaskGrid)
            {
                baseX = Mathf.FloorToInt(x / (float)blockSize) * blockSize;
                baseY = Mathf.FloorToInt(y / (float)blockSize) * blockSize;
            }
            else
            {
                baseX = (Mathf.FloorToInt(x / (float)blockSize) - stampGridOriginX) * blockSize + Mathf.FloorToInt(centerX - radius);
                baseY = (Mathf.FloorToInt(y / (float)blockSize) - stampGridOriginY) * blockSize + Mathf.FloorToInt(centerY - radius);
            }

            sampleX = baseX + (blockSize - 1) * 0.5f;
            sampleY = baseY + (blockSize - 1) * 0.5f;
        }

        private float EvaluateBrush(float normalizedX, float normalizedY)
        {
            float sqrDistance = normalizedX * normalizedX + normalizedY * normalizedY;

            if (sqrDistance > 1f)
            {
                return 0f;
            }

            if (cachedBrushPixels == null || cachedBrushPixels.Length == 0)
            {
                if (!smoothBrushFalloff)
                {
                    return 1f;
                }

                float distance = Mathf.Sqrt(sqrDistance);

                if (distance <= 0.72f)
                {
                    return 1f;
                }

                return Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(0.72f, 1f, distance));
            }

            float u = Mathf.Clamp01(normalizedX * 0.5f + 0.5f);
            float v = Mathf.Clamp01(normalizedY * 0.5f + 0.5f);
            return smoothBrushTextureSampling ? SampleBrushBilinear(u, v) : SampleBrushPoint(u, v);
        }

        private float SampleBrushBilinear(float u, float v)
        {
            float x = u * (cachedBrushWidth - 1);
            float y = v * (cachedBrushHeight - 1);
            int x0 = Mathf.Clamp(Mathf.FloorToInt(x), 0, cachedBrushWidth - 1);
            int y0 = Mathf.Clamp(Mathf.FloorToInt(y), 0, cachedBrushHeight - 1);
            int x1 = Mathf.Min(x0 + 1, cachedBrushWidth - 1);
            int y1 = Mathf.Min(y0 + 1, cachedBrushHeight - 1);
            float tx = x - x0;
            float ty = y - y0;

            float a = Mathf.Lerp(GetBrushAmount(x0, y0), GetBrushAmount(x1, y0), tx);
            float b = Mathf.Lerp(GetBrushAmount(x0, y1), GetBrushAmount(x1, y1), tx);
            return Mathf.Lerp(a, b, ty);
        }

        private float SampleBrushPoint(float u, float v)
        {
            int x = Mathf.Clamp(Mathf.RoundToInt(u * (cachedBrushWidth - 1)), 0, cachedBrushWidth - 1);
            int y = Mathf.Clamp(Mathf.RoundToInt(v * (cachedBrushHeight - 1)), 0, cachedBrushHeight - 1);
            return GetBrushAmount(x, y);
        }

        private float GetBrushAmount(int x, int y)
        {
            Color32 pixel = cachedBrushPixels[y * cachedBrushWidth + x];
            float brightness = Mathf.Max(pixel.r, Mathf.Max(pixel.g, pixel.b)) / 255f;
            float alpha = pixel.a / 255f;
            return brightness * alpha;
        }

        private float EvaluateGrain(int x, int y, float normalizedX, float normalizedY, int salt)
        {
            if (!useRandomGrain)
            {
                return 1f;
            }

            float distance01 = Mathf.Clamp01(Mathf.Sqrt(normalizedX * normalizedX + normalizedY * normalizedY));
            float grainT = Mathf.InverseLerp(cleanCenterRadius, 1f, distance01);

            if (grainT <= 0f)
            {
                return 1f;
            }

            grainT = Mathf.SmoothStep(0f, 1f, grainT);
            int blockSize = Mathf.Max(2, grainBlockSize);
            int blockX = alignGrainToMaskGrid ? Mathf.FloorToInt(x / (float)blockSize) : Mathf.FloorToInt(x / (float)blockSize) - stampGridOriginX;
            int blockY = alignGrainToMaskGrid ? Mathf.FloorToInt(y / (float)blockSize) : Mathf.FloorToInt(y / (float)blockSize) - stampGridOriginY;

            float density = Mathf.Lerp(1f, Mathf.Clamp01(grainDensity * Mathf.Lerp(1f, edgeDensityMultiplier, grainT)), Mathf.Clamp01(grainEdgeBlend + grainT * (1f - grainEdgeBlend)));

            if (Hash01(blockX, blockY, salt) > density)
            {
                return 0f;
            }

            float edgeBand = Mathf.InverseLerp(0.72f, 1f, distance01);
            edgeBand = Mathf.Clamp01(edgeBand + (Hash01(blockX - 19, blockY + 31, salt + 7) - 0.5f) * edgeStepJitter);

            if (edgeBand > 0f && Hash01(blockX + 53, blockY + 97, salt + 29) < edgeChipChance * edgeBand)
            {
                return 0f;
            }

            float jitterStrength = grainStrengthJitter * Mathf.Lerp(0f, edgeJitterMultiplier, grainT);

            if (jitterStrength <= 0f)
            {
                return 1f;
            }

            float jitter = Hash01(blockX + 101, blockY - 47, salt + 19);
            return Mathf.Lerp(1f - jitterStrength, 1f, jitter);
        }

        private float Hash01(int x, int y, int salt)
        {
            unchecked
            {
                uint h = (uint)grainSeed;
                h ^= (uint)x * 374761393u;
                h ^= (uint)y * 668265263u;
                h ^= (uint)salt * 2246822519u;
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0x00FFFFFFu) / 16777215f;
            }
        }

        private void MarkDirtyPixel()
        {
            hasDirtyPixels = true;
        }

        private void MarkWholeMaskDirty()
        {
            hasDirtyPixels = true;
        }

        private void ApplyDirtyPixels()
        {
            if (maskTexture == null || maskPixels == null)
            {
                hasDirtyPixels = false;
                return;
            }

            maskTexture.SetPixels32(maskPixels);
            maskTexture.Apply(false, false);
            hasDirtyPixels = false;
        }

        private void RaiseProgressIfNeeded(bool force)
        {
            float progress = Progress;

            if (!force && Mathf.Abs(progress - lastReportedProgress) < progressEventStep)
            {
                return;
            }

            lastReportedProgress = progress;
            onProgressChanged.Invoke(progress);
        }

        private void CheckCompletion()
        {
            if (isComplete || Progress < completeThreshold)
            {
                return;
            }

            isComplete = true;
            activePointerId = NoPointer;
            hasLastScratchUv = false;

            if (disableInteractionWhenComplete)
            {
                interactable = false;
            }

            onCompleted.Invoke();
        }

        protected override void OnValidate()
        {
            base.OnValidate();
            maskTextureSize = Mathf.Max(32, maskTextureSize);
            brushRadius = Mathf.Max(1f, brushRadius);
            brushSpacing = Mathf.Clamp(brushSpacing, 0.05f, 1f);
            brushStrength = Mathf.Clamp01(brushStrength);
            grainBlockSize = Mathf.Max(2, grainBlockSize);
            grainDensity = Mathf.Clamp01(grainDensity);
            grainStrengthJitter = Mathf.Clamp01(grainStrengthJitter);
            cleanCenterRadius = Mathf.Clamp01(cleanCenterRadius);
            grainEdgeBlend = Mathf.Clamp01(grainEdgeBlend);
            edgeDensityMultiplier = Mathf.Clamp01(edgeDensityMultiplier);
            edgeJitterMultiplier = Mathf.Clamp01(edgeJitterMultiplier);
            edgeChipChance = Mathf.Clamp01(edgeChipChance);
            edgeStepJitter = Mathf.Clamp01(edgeStepJitter);
            completeThreshold = Mathf.Clamp01(completeThreshold);
            progressEventStep = Mathf.Clamp(progressEventStep, 0f, 0.1f);

            if (Application.isPlaying && isActiveAndEnabled)
            {
                CacheBrushTexture();
                RefreshMaterialProperties();
            }
        }
    }
}
