using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AvaTrack.Core.Avatars;
using AvaTrack.UI.Studio;
using UnityEngine;
using UIElements = UnityEngine.UIElements;
using UnityEngine.UIElements;

namespace AvaTrack.UI.StartMenu
{
    /// <summary>
    /// The start menu (docs/02 §2.0): shown on every launch over the studio. Title on top, the mannequin
    /// stage in the middle, and Select folder / Select avatar / Use last avatar at the bottom. A chosen library
    /// folder lists its avatars as a card strip. Loading an avatar hands over to the studio; the Avatar card's
    /// "Back to menu" returns here, and "Back to studio" cancels.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public sealed class StartMenuController : MonoBehaviour
    {
        [SerializeField] private StudioSession _session;
        [SerializeField] private StudioUIController _studio;
        [SerializeField] private StartMenuStage _stage;
        [SerializeField] private bool _showOnStart = true;

        private VisualElement _root;
        private VisualElement _menu;
        private readonly List<Texture2D> _thumbnails = new List<Texture2D>();
        private int _scanGeneration;

        public bool IsOpen => _root != null && _root.ClassListContains("is-menu");
        public bool CanReturn => _menu != null && _menu.ClassListContains("can-return");
        public IReadOnlyList<AvatarLibraryEntry> LibraryEntries { get; private set; } = new List<AvatarLibraryEntry>();
        public Task LastScan { get; private set; } = Task.CompletedTask;
        public StartMenuStage Stage => _stage;
        private bool HasLibrary => _menu != null && _menu.Q("menu-library") is VisualElement lib && lib.ClassListContains("has-folder");

        public void Configure(StudioSession session, StudioUIController studio, StartMenuStage stage)
        {
            _session = session;
            _studio = studio;
            _stage = stage;
        }

        private void OnEnable()
        {
            Bind(GetComponent<UIDocument>().rootVisualElement);
        }

        private void Start()
        {
            _stage?.Build();
            if (_showOnStart && !(_session != null && _session.HasAvatar)) Show(false);
            else _stage?.SetVisible(false);
        }

        private void OnDisable()
        {
            if (_session != null) _session.AvatarLoaded -= OnAvatarLoaded;
        }

        private void OnDestroy()
        {
            ClearThumbnails();
        }

        /// <summary>Wires the menu. Public so tests can bind a cloned tree.</summary>
        public void Bind(VisualElement documentRoot)
        {
            _root = documentRoot.Q("studio-root") ?? documentRoot;
            _menu = _root.Q("start-menu");

            OnClick("menu-folder-btn", PickFolder);
            OnClick("menu-avatar-btn", PickAvatar);
            OnClick("menu-last-btn", UseLastAvatar);
            OnClick("menu-back-btn", Hide);
            OnClick("back-to-menu-btn", () => Show(true));

            if (_session != null)
            {
                _session.AvatarLoaded -= OnAvatarLoaded;
                _session.AvatarLoaded += OnAvatarLoaded;
            }

            RefreshLastAvatar();
            RefreshFolderButton();
        }

        // ---- Show / hide -----------------------------------------------------------------------

        /// <param name="canReturn">True when opened from the studio, so "Back to studio" is offered.</param>
        public void Show(bool canReturn)
        {
            if (_root == null) return;

            _studio?.CloseCards();
            _studio?.SetZen(false);
            _root.AddToClassList("is-menu");
            _menu?.EnableInClassList("can-return", canReturn && _session != null && _session.HasAvatar);
            if (_studio != null) _studio.IsMenuOpen = true;

            _session?.SetAvatarVisible(false);
            if (_stage != null)
            {
                _stage.Build();
                _stage.SetVisible(true);
                _stage.SetTheme(_studio != null && _studio.IsLightTheme);
                _stage.FrameCamera(_session?.ViewportCamera, HasLibrary);
            }

            RefreshLastAvatar();
            RefreshFolderButton();
            if (LibraryEntries.Count == 0 && !string.IsNullOrEmpty(_session?.LibraryFolder))
            {
                LastScan = ScanAsync(_session.LibraryFolder);
            }

            _studio?.Refresh();
        }

        public void Hide()
        {
            if (_root == null) return;

            _root.RemoveFromClassList("is-menu");
            if (_studio != null) _studio.IsMenuOpen = false;
            _stage?.SetVisible(false);

            _session?.SetAvatarVisible(true);
            if (_session != null && _session.HasAvatar) _session.CameraController?.Apply();

            _studio?.MarkActivity();
            _studio?.Refresh();
        }

        private void OnAvatarLoaded()
        {
            if (IsOpen) Hide();
        }

        // ---- Buttons ---------------------------------------------------------------------------

        public void PickFolder()
        {
            string folder = NativeFileDialog.PickFolder("Choose your avatar folder");
            if (!string.IsNullOrEmpty(folder)) SetLibraryFolder(folder);
        }

        public void PickAvatar()
        {
            string path = NativeFileDialog.OpenFile("Open avatar");
            if (!string.IsNullOrEmpty(path)) Load(path);
        }

        public void UseLastAvatar()
        {
            if (_session == null) return;
            string path = _session.ResolveLastAvatar(out string missing);
            if (path == null)
            {
                _studio?.ShowToast(missing != null ? $"Couldn't find {missing}" : "No avatar used yet", true);
                RefreshLastAvatar();
                return;
            }

            if (missing != null)
            {
                _studio?.ShowToast($"{missing} was moved or deleted. Opening {Path.GetFileName(path)}", false);
            }
            Load(path);
        }

        public void SetLibraryFolder(string folder)
        {
            if (_session == null) return;
            _session.LibraryFolder = folder;
            RefreshFolderButton();
            LastScan = ScanAsync(folder);
        }

        private void Load(string path)
        {
            if (_session == null || _session.IsLoading) return;
            _ = _session.LoadAvatarAsync(path); // AvatarLoaded hides the menu; a failure toasts and stays here.
        }

        // ---- Library ---------------------------------------------------------------------------

        private async Task ScanAsync(string folder)
        {
            int generation = ++_scanGeneration;
            SetText("menu-library-title", Path.GetFileName(folder.TrimEnd('\\', '/')));
            SetText("menu-library-count", "Scanning…");
            _menu?.Q("menu-library")?.AddToClassList("has-folder");

            List<AvatarLibraryEntry> entries = await Task.Run(() => AvatarLibrary.Scan(folder));
            if (generation != _scanGeneration || this == null) return; // a newer scan won

            ApplyEntries(entries);
        }

        /// <summary>Shows scanned entries as the card strip (public for tests; scanning itself runs off-thread).</summary>
        public void ApplyEntries(List<AvatarLibraryEntry> entries)
        {
            LibraryEntries = entries;
            _menu?.Q("menu-library")?.AddToClassList("has-folder");
            if (IsOpen) _stage?.FrameCamera(_session?.ViewportCamera, true);
            var list = _menu?.Q<ScrollView>("menu-library-list");
            if (list == null) return;

            list.Clear();
            ClearThumbnails();
            SetText("menu-library-count", entries.Count == 1 ? "1 avatar" : $"{entries.Count} avatars");

            if (entries.Count == 0)
            {
                var empty = new Label("No .vrm or .avatrack files in this folder");
                empty.AddToClassList("library-empty");
                list.Add(empty);
                return;
            }

            foreach (AvatarLibraryEntry entry in entries)
            {
                string path = entry.Path;
                var card = new Button(() => Load(path)) { tooltip = $"{entry.DisplayName}\n{entry.Kind} · {Path.GetFileName(path)}" };
                card.AddToClassList("library-card");

                var thumb = new VisualElement();
                thumb.AddToClassList("library-thumb");
                thumb.pickingMode = PickingMode.Ignore;
                Texture2D tex = Decode(entry.Thumbnail);
                if (tex != null)
                {
                    thumb.style.backgroundImage = new StyleBackground(tex);
                }
                else
                {
                    var initials = new Label(entry.Initials) { pickingMode = PickingMode.Ignore };
                    initials.AddToClassList("library-initials");
                    thumb.Add(initials);
                }

                var name = new Label(entry.DisplayName) { pickingMode = PickingMode.Ignore };
                name.AddToClassList("library-name");

                card.Add(thumb);
                card.Add(name);
                list.Add(card);
            }
        }

        private Texture2D Decode(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return null;
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false) { name = "Avatar thumbnail" };
            if (!tex.LoadImage(bytes, true))
            {
                Destroy(tex);
                return null;
            }
            _thumbnails.Add(tex);
            return tex;
        }

        private void ClearThumbnails()
        {
            foreach (Texture2D tex in _thumbnails)
            {
                if (tex != null) Destroy(tex);
            }
            _thumbnails.Clear();
        }

        // ---- View --------------------------------------------------------------------------------

        private void RefreshLastAvatar()
        {
            var button = _menu?.Q<UIElements.Button>("menu-last-btn");
            if (button == null || _session == null) return;

            string path = _session.ResolveLastAvatar(out string missing);
            button.SetEnabled(path != null);
            SetText("menu-last-hint",
                path != null ? Path.GetFileName(path)
                : missing != null ? "Last avatar not found"
                : "No avatar used yet");
        }

        private void RefreshFolderButton()
        {
            bool hasFolder = _session != null && !string.IsNullOrEmpty(_session.LibraryFolder) && Directory.Exists(_session.LibraryFolder);
            SetText("menu-folder-btn", hasFolder ? "Change folder" : "Select folder");
            if (!hasFolder) _menu?.Q("menu-library")?.RemoveFromClassList("has-folder");
        }

        private void OnClick(string name, System.Action action)
        {
            var button = _root.Q<UIElements.Button>(name);
            if (button != null) button.clicked += action;
        }

        private void SetText(string name, string text)
        {
            if (_root?.Q(name) is TextElement te && te.text != text) te.text = text;
        }
    }
}
