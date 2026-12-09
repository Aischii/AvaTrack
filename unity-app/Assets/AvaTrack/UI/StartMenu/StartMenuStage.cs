using UnityEngine;

namespace AvaTrack.UI.StartMenu
{
    /// <summary>
    /// The start menu's 3D scene: a neutral mannequin on a round stage with a contact shadow. It idles, and
    /// every 12–20 s walks one circle around the stage and settles back facing the camera. Lives on its own
    /// layer, which the capture rig culls, so it never reaches OBS or PNG output.
    /// </summary>
    public sealed class StartMenuStage : MonoBehaviour
    {
        public const int StageLayer = AvaTrack.Outputs.CaptureRig.MenuStageLayer;
        public const float StageRadius = 0.9f;
        public const float WalkRadius = 0.45f;
        public const float WalkSpeed = 1.05f;       // m/s, matched to Walk_Loop's stride
        public const float TurnDegreesPerSecond = 300f;
        public const float MinIdleSeconds = 12f;
        public const float MaxIdleSeconds = 20f;

        private static readonly int WalkingParam = Animator.StringToHash("Walking");

        [SerializeField] private GameObject _mannequinPrefab;
        [SerializeField] private RuntimeAnimatorController _controller;
        [SerializeField] private Material _mannequinMaterial;
        [SerializeField] private Vector3 _stageCentre = new Vector3(40f, 0f, 0f);

        private Transform _figure;
        private Animator _animator;
        private Renderer _disc;
        private Material _discMaterial;
        private Material _shadowMaterial;
        private float _idleUntil;
        private float _theta;
        private bool _walking;
        private bool _built;

        public bool IsWalking => _walking;
        public Transform Figure => _figure;
        public Animator FigureAnimator => _animator;
        public Vector3 StageCentre => _stageCentre;

        /// <summary>Seconds of idle left before the next walk (exposed for tests).</summary>
        public float IdleRemaining => _walking ? 0f : Mathf.Max(0f, _idleUntil - Time.time);

        public void Configure(GameObject mannequinPrefab, RuntimeAnimatorController controller, Material material)
        {
            _mannequinPrefab = mannequinPrefab;
            _controller = controller;
            _mannequinMaterial = material;
        }

        public void Build()
        {
            if (_built) return;
            _built = true;

            transform.position = _stageCentre;

            // Stage disc.
            GameObject disc = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            disc.name = "Stage Disc";
            DestroyCollider(disc);
            disc.transform.SetParent(transform, false);
            disc.transform.localScale = new Vector3(StageRadius * 2f, 0.01f, StageRadius * 2f);
            disc.transform.localPosition = new Vector3(0f, -0.01f, 0f);
            _disc = disc.GetComponent<Renderer>();
            _discMaterial = new Material(Shader.Find("Standard")) { name = "Stage Disc" };
            _discMaterial.SetFloat("_Glossiness", 0.15f);
            _disc.sharedMaterial = _discMaterial;

            // Soft blob shadow under the figure (on top of the real shadow, for a grounded look).
            GameObject blob = GameObject.CreatePrimitive(PrimitiveType.Quad);
            blob.name = "Contact Shadow";
            DestroyCollider(blob);
            blob.transform.SetParent(transform, false);
            blob.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            blob.transform.localPosition = new Vector3(0f, 0.002f, 0f);
            blob.transform.localScale = Vector3.one * 0.9f;
            _shadowMaterial = new Material(Shader.Find("Unlit/Transparent")) { name = "Contact Shadow", mainTexture = RadialShadow(64) };
            blob.GetComponent<Renderer>().sharedMaterial = _shadowMaterial;
            blob.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            // Figure.
            if (_mannequinPrefab != null)
            {
                GameObject figure = Instantiate(_mannequinPrefab, transform);
                figure.name = "Mannequin";
                figure.transform.localPosition = Vector3.zero;
                figure.transform.localRotation = Quaternion.LookRotation(Vector3.forward); // faces the camera (+Z), like the studio avatar
                _figure = figure.transform;
                _animator = figure.GetComponent<Animator>() ?? figure.AddComponent<Animator>();
                _animator.runtimeAnimatorController = _controller;
                _animator.applyRootMotion = false;
                _animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

                if (_mannequinMaterial != null)
                {
                    foreach (Renderer r in figure.GetComponentsInChildren<Renderer>())
                    {
                        r.sharedMaterials = new Material[r.sharedMaterials.Length].Populate(_mannequinMaterial);
                    }
                }
            }

            SetLayerRecursive(gameObject, StageLayer);
            ScheduleIdle();
        }

        /// <summary>Points <paramref name="camera"/> at the full figure, leaving room for the title and buttons.</summary>
        /// <param name="compact">The library strip is showing: pull back so the figure sits above it.</param>
        public void FrameCamera(Camera camera, bool compact = false)
        {
            if (camera == null) return;
            const float fov = 26f;
            float frameHeight = compact ? 4.0f : 2.9f;
            float distance = frameHeight * 0.5f / Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad);
            Vector3 target = _stageCentre + new Vector3(0f, compact ? 0.48f : 0.95f, 0f);
            camera.fieldOfView = fov;
            camera.transform.SetPositionAndRotation(
                target + new Vector3(0f, 0.45f, distance),
                Quaternion.LookRotation(new Vector3(0f, -0.45f, -distance).normalized, Vector3.up));
        }

        public void SetTheme(bool light)
        {
            if (_discMaterial != null)
            {
                _discMaterial.color = light ? new Color(0.86f, 0.88f, 0.92f) : new Color(0.17f, 0.2f, 0.26f);
            }
            if (_shadowMaterial != null)
            {
                _shadowMaterial.color = new Color(0f, 0f, 0f, light ? 0.28f : 0.55f);
            }
        }

        public void SetVisible(bool visible)
        {
            gameObject.SetActive(visible);
            if (visible) ScheduleIdle();
        }

        /// <summary>Starts the walk now (tests, and a click on the figure later).</summary>
        public void StartWalk()
        {
            if (_figure == null) return;
            _walking = true;
            _theta = 0f;
            _animator?.SetBool(WalkingParam, true);
        }

        /// <summary>Advances the idle/walk loop by <paramref name="dt"/> seconds. Called from Update; public for tests.</summary>
        public void Step(float dt)
        {
            if (_figure == null) return;

            if (!_walking && Time.time >= _idleUntil)
            {
                StartWalk();
            }

            Quaternion desired;
            if (_walking)
            {
                // Circle through the stage centre, behind it: p(θ) = (R sin θ, 0, −R(1 − cos θ)).
                _theta += WalkSpeed / WalkRadius * dt;
                if (_theta >= Mathf.PI * 2f)
                {
                    _theta = Mathf.PI * 2f;
                    _walking = false;
                    _animator?.SetBool(WalkingParam, false);
                    ScheduleIdle();
                }

                _figure.localPosition = CirclePoint(_theta);
                Vector3 heading = new Vector3(Mathf.Cos(_theta), 0f, -Mathf.Sin(_theta));
                desired = Quaternion.LookRotation(heading);
            }
            else
            {
                _figure.localPosition = Vector3.MoveTowards(_figure.localPosition, Vector3.zero, dt);
                desired = Quaternion.LookRotation(Vector3.forward);
            }

            _figure.localRotation = Quaternion.RotateTowards(_figure.localRotation, desired, TurnDegreesPerSecond * dt);
        }

        public static Vector3 CirclePoint(float theta) =>
            new Vector3(WalkRadius * Mathf.Sin(theta), 0f, -(WalkRadius - WalkRadius * Mathf.Cos(theta)));

        private void Update()
        {
            Step(Time.deltaTime);
        }

        private void ScheduleIdle()
        {
            _idleUntil = Time.time + Random.Range(MinIdleSeconds, MaxIdleSeconds);
        }

        private static Texture2D RadialShadow(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "Contact Shadow" };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f) / size * 2f - 1f;
                    float dy = (y + 0.5f) / size * 2f - 1f;
                    float a = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy));
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)(a * a * 255f));
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            return tex;
        }

        private static void DestroyCollider(GameObject go)
        {
            Collider c = go.GetComponent<Collider>();
            if (c == null) return;
            if (Application.isPlaying) Destroy(c);
            else DestroyImmediate(c);
        }

        private static void SetLayerRecursive(GameObject go, int layer)
        {
            foreach (Transform t in go.GetComponentsInChildren<Transform>(true))
            {
                t.gameObject.layer = layer;
            }
        }
    }

    internal static class ArrayExtensions
    {
        public static T[] Populate<T>(this T[] array, T value)
        {
            for (int i = 0; i < array.Length; i++) array[i] = value;
            return array;
        }
    }
}
