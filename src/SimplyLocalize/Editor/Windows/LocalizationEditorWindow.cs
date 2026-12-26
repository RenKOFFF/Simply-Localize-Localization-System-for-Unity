using System;
using System.Collections.Generic;
using System.Linq;
using SimplyLocalize.Editor.Data;
using SimplyLocalize.Editor.Windows.Tabs;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace SimplyLocalize.Editor.Windows
{
    /// <summary>Main authoring surface. Editor selection is independent from the running game's language.</summary>
    public partial class LocalizationEditorWindow : EditorWindow
    {
        [SerializeField] private LocalizationProjectConfig _config;
        [SerializeField] private string channelId, setId, appearanceLanguage, selectedText, selectedAsset;
        [SerializeField] private int _activeTabIndex, translationMode;
        [SerializeField] private string textQuery, assetQuery, textTable, assetTable;
        [SerializeField] private bool selectionInitialized, showingSources;
        private const int CoverageTab = 4, SettingsTab = 7, DiagnosticsRoute = 8;
        [SerializeField] private bool showResourceDiagnostics;
        [SerializeField] private EntryDiagnosticsView.Selection lookup = new();
        private bool inspectCoverageEntry;
        [SerializeField] private ProjectViewDraft entryDraft;
        [SerializeField] private List<ProjectViewDraft> parkedText = new();
        private VisualElement _tabContent, _tabBar, scopeBar;
        private HelpBox windowMessage;
        private ProjectTranslationsView textView;
        private ProjectAssetsView assetView;
        private LocalizationCodeSearchView codeSearch;
        private CodeScanSession codeSession;
        private Toolbar scopeModes;
        private bool showingCodeSearch;
        private ProjectAppearanceView appearanceView;
        private ProjectAutoLocalizeView autoView;
        private ProjectToolsView toolsView;
        private IDisposable disposableView;
        private bool reloading, building;
        private readonly List<(string name, Type type)> customTabs = new();
        private static readonly string[] Builtins = { "Translations", "Assets", "Languages", "Appearance", "Coverage", "Auto Localize", "Tools", "Settings", "Diagnostics" };
        // Instance dialog boundary: tests can exercise navigation without modal automation.
        internal Func<string, int> ConfirmNavigation = message => EditorUtility.DisplayDialogComplex("Unsaved localization changes", message, "Save", "Cancel", "Discard");
        public LocalizationProjectConfig ProjectConfig => _config;
        public EditorProjectContext Context => _config == null ? null : new EditorProjectContext(_config, channelId, setId);
        public int ActiveTabIndex => _activeTabIndex;
        public bool HasPendingChanges => parkedText.Count > 0 || entryDraft?.IsPending == true || textView?.HasPendingChanges == true || assetView?.HasPendingChanges == true
            || appearanceView?.HasPendingChanges == true || autoView?.HasPendingChanges == true || toolsView?.HasPendingChanges == true || AuxiliaryPending;

        [MenuItem("Window/Simply Localize/Localization Editor", priority = 100)]
        public static void Open() => GetWindow<LocalizationEditorWindow>().Show();
        public static void OpenConfig(LocalizationProjectConfig config) { var window = GetWindow<LocalizationEditorWindow>(); window.TrySelectConfig(config); window.Show(); }
        internal static void ShowCodeUsages(LocalizationProjectConfig config, string entryId)
        {
            var window = Resources.FindObjectsOfTypeAll<LocalizationEditorWindow>().FirstOrDefault(w => w.ProjectConfig == config)
                ?? GetWindow<LocalizationEditorWindow>();
            if (window.TrySelectConfig(config)) window.OpenCodeSearch(entryId);
        }
        private void OpenCodeSearch(string entryId = null)
        {
            if (_config == null || codeSession == null || showingCodeSearch && entryId == null) return;
            string key = entryId == null ? null : _config.Sets.SelectMany(set => set.Entries).FirstOrDefault(entry => entry.Id == entryId)?.Key;
            // A lookup from a key temporarily borrows the Coverage UI. Keep the live editor and its draft intact.
            if (!showingCodeSearch) SetCodeSearchVisible(true);
            codeSearch.Show(key, reviewIssues: entryId == null);
        }
        private void SetCodeSearchVisible(bool visible)
        {
            if (showingCodeSearch && !visible && _activeTabIndex == CoverageTab) codeSession?.EnsureCurrent();
            showingCodeSearch = visible;
            int active = visible ? CoverageTab : _activeTabIndex == 1 ? 0 : _activeTabIndex;
            for (int i = 0; i < _tabBar.childCount; i++)
                _tabBar[i].style.borderBottomColor = Equals(_tabBar[i].userData, active) ? new Color(0.2f, 0.5f, 0.9f) : Color.clear;
            scopeModes?.RemoveFromHierarchy();
            scopeModes = _config == null ? null : active == CoverageTab ? CoverageModes(visible)
                : active == DiagnosticsRoute ? DiagnosticModes() : null;
            // Scope applies only to Coverage overview and Diagnostics entry lookup. Keep each toolbar above it.
            if (scopeModes != null) rootVisualElement.Insert(rootVisualElement.IndexOf(scopeBar), scopeModes);
            if (visible)
            {
                codeSearch ??= new LocalizationCodeSearchView(codeSession);
                rootVisualElement.Add(codeSearch);
            }
            else codeSearch?.RemoveFromHierarchy();
            scopeBar.style.display = _tabContent.style.display = visible ? DisplayStyle.None : DisplayStyle.Flex;
        }
        private Toolbar CoverageModes(bool searching)
        {
            var modes = new Toolbar { name = "coverageModes", style = { flexShrink = 0 } };
            modes.Add(ModeButton("Overview", "coverageOverview", !searching, () => ShowTab(CoverageTab)));
            var usages = ModeButton("C# Usages", "coverageUsages", searching, () => OpenCodeSearch());
            usages.tooltip = "Check C# calls across the project for the active build target.";
            modes.Add(usages);
            if (!searching)
            {
                var session = codeSession;
                void UpdateLabel() => usages.text = session.UsageLabel;
                modes.RegisterCallback<AttachToPanelEvent>(_ => { session.Changed += UpdateLabel; UpdateLabel(); });
                modes.RegisterCallback<DetachFromPanelEvent>(_ => session.Changed -= UpdateLabel);
            }
            else if (_activeTabIndex != CoverageTab)
            {
                modes.Add(new VisualElement { style = { flexGrow = 1 } });
                modes.Add(new ToolbarButton(() => SetCodeSearchVisible(false))
                    { name = "closeCodeReferences", text = _activeTabIndex switch
                        { 0 => "← Back to text", 1 => "← Back to assets", _ => "← Back to editor" } });
            }
            return modes;
        }
        private void AssignConfig(LocalizationProjectConfig config) => TrySelectConfig(config);
        public bool TrySelectConfig(LocalizationProjectConfig config)
        {
            if (_config == config && selectionInitialized) return true;
            if (!CanNavigate()) return false;
            if (config != null) config.ValidateOrThrow();
            CaptureAuxiliaryState(); ClearAuxiliaryDrafts();
            if (config == null) { _activeTabIndex = 0; showingSources = false; }
            codeSession?.Cancel();
            codeSession = null;
            codeSearch = null;
            showingCodeSearch = false;
            _config = config; selectionInitialized = true; channelId = config?.MainChannelId; setId = config?.MainChannel.DefaultSetId;
            selectedText = selectedAsset = appearanceLanguage = textQuery = assetQuery = textTable = assetTable = null;
            EditorProjectSelection.Select(config, channelId, setId); BuildUI(); return true;
        }
        public bool TrySelectContext(string channel, string set = null)
        {
            if (_config == null) return false;
            var context = new EditorProjectContext(_config, channel, set);
            if (channelId == context.ChannelId && setId == context.SetId) return true;
            bool browsingSets = _activeTabIndex == CoverageTab && channelId == context.ChannelId && parkedText.Count > 0 && entryDraft?.IsPending != true;
            if (!browsingSets && !CanNavigate()) return false;
            ClearAuxiliaryDrafts();
            channelId = context.ChannelId; setId = context.SetId; selectedText = selectedAsset = textQuery = assetQuery = textTable = assetTable = null;
            EditorProjectSelection.Select(_config, channelId, setId); BuildUI(); return true;
        }
        // Sources is a scoped Settings page. Keep existing tab numbers, including extension tabs.
        public bool ShowTab(int index) => Navigate(index, false);
        public bool ShowSources() => _config != null && !string.IsNullOrEmpty(setId) && Navigate(SettingsTab, true);
        private void OpenSetSources(string targetSet)
        {
            var channel = _config.Channels.FirstOrDefault(c => c.Id == channelId && c.SetIds.Contains(targetSet))
                ?? _config.Channels.FirstOrDefault(c => c.SetIds.Contains(targetSet));
            if (channel != null && TrySelectContext(channel.Id, targetSet)) ShowSources();
        }
        private bool Navigate(int index, bool sources)
        {
            if (index < 0 || index >= Builtins.Length + customTabs.Count) throw new ArgumentOutOfRangeException(nameof(index));
            if (_activeTabIndex == index && showingSources == sources && _tabContent?.childCount > 0)
            {
                if (showingCodeSearch) SetCodeSearchVisible(false);
                return true;
            }
            if (index == CoverageTab && textView != null)
            {
                parkedText = textView.CaptureParked();
                var active = textView.CaptureDraft();
                if (active != null) parkedText.Add(active);
            }
            else
            {
                bool returningWithText = parkedText.Count > 0 && entryDraft?.IsPending != true &&
                    (_activeTabIndex == CoverageTab || _activeTabIndex == DiagnosticsRoute || assetView != null && !assetView.HasPendingChanges) &&
                    (index == 0 || index == 1 || index == CoverageTab || index == DiagnosticsRoute);
                if (!returningWithText && !CanNavigate()) return false;
            }
            showingCodeSearch = false;
            CaptureSelection(); CaptureAuxiliaryState(); _activeTabIndex = index; showingSources = sources; BuildUI(); return true;
        }
        private void SetActiveTab(int index) => ShowTab(index);
        private void OnEnable()
        {
            reloading = false; titleContent = new GUIContent("Simply Localize"); minSize = new Vector2(700, 400);
            saveChangesMessage = "Simply Localize has unsaved changes. Save them, discard them, or cancel closing this window. Recovered import/scan results must be reviewed before applying.";
            if (!selectionInitialized)
            {
                _config = EditorProjectSelection.Config; selectionInitialized = true;
                if (_config != null) { var context = EditorProjectSelection.Current; channelId = context.ChannelId; setId = context.SetId; }
            }
            AssemblyReloadEvents.beforeAssemblyReload += BeforeReload;
            LocalizationProjectUndo.Changed += InvalidateCodeSearch;
            EditorApplication.projectChanged += InvalidateCodeSearch;
            BuildUI();
        }
        private void BeforeReload() { CaptureWindowState(); reloading = true; DisposeView(); }
        private void OnDisable()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= BeforeReload;
            LocalizationProjectUndo.Changed -= InvalidateCodeSearch;
            EditorApplication.projectChanged -= InvalidateCodeSearch;
            if (!reloading) CaptureWindowState();
            codeSession?.Cancel();
            DisposeView();
        }
        private void OnDestroy() { DisposeView(); entryDraft?.Dispose(); entryDraft = null; }
        private void OnFocus() { if (!building) UpdateUnsaved(); } // Refocus must not discard input or rebuild a popup's owner.
        private void CaptureSelection()
        {
            if (textView != null) { selectedText = textView.SelectedEntryId; textQuery = textView.SearchQuery; textTable = textView.TablePath; }
            if (assetView != null) { selectedAsset = assetView.SelectedEntryId; assetQuery = assetView.SearchQuery; assetTable = assetView.TablePath; }
            if (appearanceView != null) appearanceLanguage = appearanceView.SelectedLanguage;
        }
        private void CaptureWindowState()
        {
            CaptureSelection(); CaptureAuxiliaryState();
            if (textView != null) parkedText = textView.CaptureParked();
            var snapshot = textView?.CaptureDraft() ?? assetView?.CaptureDraft() ?? appearanceView?.CaptureDraft();
            if (snapshot != null) { entryDraft?.Dispose(); entryDraft = snapshot; }
        }
        private void DisposeView()
        {
            disposableView?.Dispose(); disposableView = null;
            textView = null; assetView = null; appearanceView = null; autoView = null; toolsView = null;
        }
        private bool CanNavigate()
        {
            UpdateUnsaved(); if (!HasPendingChanges) return true;
            int answer = ConfirmNavigation(saveChangesMessage);
            if (answer == 1) return false;
            if (answer == 0) return SavePendingChanges();
            DiscardChanges(); return true;
        }
        public bool SavePendingChanges()
        {
            bool result = textView != null ? textView.SaveChanges() : assetView != null ? assetView.SaveChanges() : appearanceView != null ? appearanceView.SaveChanges()
                : toolsView != null ? toolsView.ApplyPreview() : autoView != null ? autoView.ApplyPreview() : entryDraft?.IsPending != true;
            if (result && textView == null && parkedText.Count > 0)
            {
                try
                {
                    ProjectTranslationsView.CommitDrafts(_config, channelId, parkedText);
                    parkedText.Clear(); Changed();
                    var coverage = _tabContent?.Q<ProjectCoverageView>();
                    coverage?.SetPendingDraftCount(0); coverage?.Reload();
                }
                catch (Exception error) { ShowError(error.Message); result = false; }
            }
            if (result) { entryDraft?.Dispose(); entryDraft = null; }
            UpdateUnsaved(); return result && !HasPendingChanges;
        }
        public override void SaveChanges() { if (SavePendingChanges()) base.SaveChanges(); }
        public override void DiscardChanges()
        {
            bool recoveryVisible = rootVisualElement.Q("draftRecovery") != null || rootVisualElement.Q("auxiliaryRecovery") != null;
            entryDraft?.Dispose(); entryDraft = null; parkedText.Clear(); ClearAuxiliaryDrafts();
            _tabContent?.Q<ProjectCoverageView>()?.SetPendingDraftCount(0);
            if (textView != null) textView.Reload(true);
            if (assetView != null) assetView.Reload(true);
            if (appearanceView != null) appearanceView.Reload(true);
            toolsView?.ClearPreview(); autoView?.ClearScan(); UpdateUnsaved(); base.DiscardChanges();
            if (recoveryVisible && !building) BuildUI();
        }
        private void UpdateUnsaved() { hasUnsavedChanges = HasPendingChanges; }
        private void InvalidateCodeSearch() => codeSession?.Invalidate();
        private void Changed()
        {
            InvalidateCodeSearch();
            EditorProjectSelection.Invalidate(); CaptureSelection(); UpdateUnsaved();
            if (!building) { NormalizeContext(); BuildScope(); }
        }
        public void FullRefresh()
        {
            if (!CanNavigate()) return;
            CaptureSelection(); CaptureAuxiliaryState(); EditorProjectSelection.Invalidate(); BuildUI();
        }
        public void RefreshCurrentTab() => FullRefresh();
        private void EditAppearance(string language)
        {
            if (!CanNavigate()) return;
            CaptureSelection(); appearanceLanguage = language; _activeTabIndex = 3; showingSources = false; BuildUI();
        }
        private void NormalizeContext()
        {
            if (_config == null) return;
            // Keep a recovered draft tied to its original route. Falling back here would
            // prevent Retry from working when the original channel/set is restored.
            if (parkedText.Count > 0 || entryDraft?.IsPending == true || AuxiliaryPending) return;
            var channel = _config.Channels.FirstOrDefault(c => c.Id == channelId) ?? _config.MainChannel;
            if (channel == null) { channelId = setId = null; return; }
            channelId = channel.Id;
            if (!channel.SetIds.Contains(setId)) setId = channel.DefaultSetId;
        }
        private Button AddTabButton(string title, string name, Action open)
        {
            var button = new Button(open) { name = name, text = title };
            button.style.backgroundColor = Color.clear;
            button.style.borderBottomWidth = 2;
            button.style.borderTopWidth = button.style.borderLeftWidth = button.style.borderRightWidth = 0;
            button.style.paddingTop = button.style.paddingBottom = 7;
            _tabBar.Add(button);
            return button;
        }

        private void BuildUI()
        {
            building = true;
            try
            {
                DisposeView(); rootVisualElement.Clear(); windowMessage = null; _tabContent = null; rootVisualElement.style.flexGrow = 1;
                NormalizeContext(); DiscoverCustomTabs();
                _tabBar = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap, paddingLeft = 8, flexShrink = 0 } }; rootVisualElement.Add(_tabBar);
                _activeTabIndex = Mathf.Clamp(_activeTabIndex, 0, Builtins.Length + customTabs.Count - 1);
                if (_activeTabIndex <= 1) translationMode = _activeTabIndex;
                var names = Builtins.Concat(customTabs.Select(t => t.name)).ToArray();
                for (int i = 0; i < names.Length; i++)
                {
                    if (i == 1) continue; // Route 1 stays available for asset deep links.
                    int index = i;
                    if (_config == null && i != 0 && i != 8) continue;
                    string label = _config == null && i == 0 ? "Setup" : names[i];
                    AddTabButton(label, "tab" + names[i].Replace(" ", ""), () => ShowTab(index == 0 ? translationMode : index)).userData = index;
                }
                _tabBar.RegisterCallback<GeometryChangedEvent>(e =>
                {
                    if (e.oldRect.width == e.newRect.width) return;
                    int padding = e.newRect.width < 800 ? 8 : e.newRect.width < 920 ? 11 : 14;
                    foreach (var tab in _tabBar.Children()) tab.style.paddingLeft = tab.style.paddingRight = padding;
                });
                scopeBar = new VisualElement { name = "projectScope", style = { flexDirection = FlexDirection.Row, paddingLeft = 12, paddingRight = 12, flexWrap = Wrap.Wrap, flexShrink = 0 } };
                rootVisualElement.Add(scopeBar);
                BuildScope();
                windowMessage = new HelpBox("", HelpBoxMessageType.Error) { name = "windowMessage" }; windowMessage.style.display = DisplayStyle.None; rootVisualElement.Add(windowMessage);
                _tabContent = new VisualElement { name = "tabContent", style = { flexGrow = 1, minHeight = 0 } }; rootVisualElement.Add(_tabContent);
                codeSession ??= new CodeScanSession(_config);
                BuildActiveView(); RestoreAuxiliaryState(); UpdateUnsaved();
                SetCodeSearchVisible(showingCodeSearch && _config != null);
            }
            catch (Exception error)
            {
                ShowError(error.Message);
                if (parkedText.Count > 0 || entryDraft?.IsPending == true || AuxiliaryPending)
                {
                    if (_tabContent == null) { _tabContent = new VisualElement { name = "tabContent" }; rootVisualElement.Add(_tabContent); }
                    DisposeView(); _tabContent.Clear(); ShowRecovery(error.Message);
                }
            }
            finally { building = false; UpdateUnsaved(); }
        }
        private void BuildScope()
        {
            if (scopeBar == null) return;
            scopeBar.Clear();
            bool sourcesPage = _activeTabIndex == SettingsTab && showingSources;
            if (_config == null || _activeTabIndex == 3 || _activeTabIndex == DiagnosticsRoute && showResourceDiagnostics
                || _activeTabIndex == SettingsTab && !sourcesPage) return;
            var channelOptions = _config.Channels.Select(c => c.Id).ToList();
            if (!string.IsNullOrEmpty(channelId) && !channelOptions.Contains(channelId)) channelOptions.Add(channelId);
            string FormatChannel(string id) => _config.Channels.FirstOrDefault(c => c.Id == id)?.Name ?? "Unavailable channel";
            var channel = new DropdownField("Channel", channelOptions, channelId, FormatChannel, FormatChannel) { name = "channelSelector" };
            channel.style.flexGrow = 1; channel.style.minWidth = 240;
            channel.labelElement.style.minWidth = channel.labelElement.style.width = 54;
            channel.style.marginTop = channel.style.marginBottom = 6;
            scopeBar.style.alignItems = Align.Center;
            channel.RegisterValueChangedCallback(e => { try { if (!TrySelectContext(e.newValue)) channel.SetValueWithoutNotify(channelId); } catch (Exception error) { channel.SetValueWithoutNotify(channelId); ShowError(error.Message); } }); scopeBar.Add(channel);
            if (_activeTabIndex == 2) { channel.style.maxWidth = 420; return; }
            var definition = _config.Channels.FirstOrDefault(c => c.Id == channelId); if (definition == null) return;
            var setOptions = definition.SetIds.ToList();
            // Display a lost draft route without silently selecting a valid replacement.
            if (!setOptions.Contains(setId ?? "")) setOptions.Add(setId ?? "");
            string FormatSet(string id) => string.IsNullOrEmpty(id) ? "(none)"
                : definition.SetIds.Contains(id) ? _config.Sets.FirstOrDefault(s => s.Id == id)?.Name ?? "Unavailable set" : "Unavailable set";
            var set = new DropdownField("Content set", setOptions, setId ?? "", FormatSet, FormatSet) { name = "setSelector" };
            set.style.flexGrow = 1; set.style.minWidth = 240; set.SetEnabled(definition.SetIds.Count > 0);
            set.labelElement.style.minWidth = set.labelElement.style.width = 74;
            set.style.marginLeft = 12;
            set.RegisterValueChangedCallback(e => { try { if (!TrySelectContext(channelId, e.newValue)) set.SetValueWithoutNotify(setId); } catch (Exception error) { set.SetValueWithoutNotify(setId); ShowError(error.Message); } }); scopeBar.Add(set);
            var sources = new Button(() => { if (sourcesPage) ShowTab(SettingsTab); else ShowSources(); })
            {
                name = sourcesPage ? "backToSettings" : "openSources",
                text = sourcesPage ? "Project settings" : "Sources",
                tooltip = sourcesPage ? "Manage all channels and content sets." : "View files, loading and connections for this set."
            };
            sources.SetEnabled(sourcesPage || !string.IsNullOrEmpty(setId));
            scopeBar.Add(sources);
        }
        private void BuildActiveView()
        {
            if (_activeTabIndex == DiagnosticsRoute)
            {
                if (_config == null || showResourceDiagnostics) new DiagnosticsTab().Build(_tabContent);
                else
                {
                    bool inspect = inspectCoverageEntry;
                    inspectCoverageEntry = false;
                    _tabContent.Add(new EntryDiagnosticsView(_config, channelId, setId, lookup ??= new(),
                        OpenCoverageIssue, () => ShowSources(), inspect));
                }
                return;
            }
            if (_config == null)
            {
                if (parkedText.Count > 0 || entryDraft?.IsPending == true || AuxiliaryPending) ShowRecovery("The project config is unavailable.");
                else _tabContent.Add(new ProjectSetupView(this, config => { _activeTabIndex = 2; TrySelectConfig(config); }, TrySelectConfig));
                return;
            }
            _config.ValidateOrThrow();
            bool needsSet = _activeTabIndex == 0 || _activeTabIndex == 1 || _activeTabIndex == CoverageTab || _activeTabIndex == 5 || _activeTabIndex == 6;
            if (needsSet && string.IsNullOrEmpty(setId))
            {
                if (parkedText.Count > 0 || entryDraft?.IsPending == true || AuxiliaryPending) ShowRecovery("The original content set is unavailable.");
                else _tabContent.Add(new HelpBox("Connect a content set to this channel in Settings.", HelpBoxMessageType.Info));
                return;
            }
            if (needsSet) _ = new EditorProjectContext(_config, channelId, setId);
            VisualElement view = null;
            switch (_activeTabIndex)
            {
                case 0: textView = new ProjectTranslationsView(_config, channelId, setId, Changed, LocalizationEditorReaders.Text); textView.DraftChanged += UpdateUnsaved; view = textView;
                    textView.SelectedSetChanged += id =>
                    {
                        setId = id; selectedText = textView.SelectedEntryId; selectedAsset = assetQuery = assetTable = null;
                        EditorProjectSelection.Select(_config, channelId, setId); BuildScope();
                    };
                    var restoreSet = setId; var restoreEntry = selectedText;
                    textView.RestoreParked(parkedText);
                    textView.TablePath = textTable; textView.SearchQuery = textQuery;
                    if (entryDraft?.IsPending != true && restoreEntry != null) textView.OpenResult(restoreSet, restoreEntry, null); break;
                case 1: assetView = new ProjectAssetsView(_config, channelId, setId, Changed, LocalizationEditorReaders.Assets); assetView.DraftChanged += UpdateUnsaved; view = assetView;
                    assetView.TablePath = assetTable; assetView.SearchQuery = assetQuery;
                    if (entryDraft?.IsPending != true && selectedAsset != null) assetView.SelectEntry(selectedAsset); break;
                case 2: view = new ProjectLanguagesView(_config, this, channelId, Changed, EditAppearance); break;
                case 3: appearanceView = new ProjectAppearanceView(_config, appearanceLanguage, Changed, LocalizationEditorReaders.ReadAppearance); appearanceView.DraftChanged += UpdateUnsaved; view = appearanceView; break;
                case CoverageTab:
                    var coverage = new ProjectCoverageView(codeSession, _config, channelId, setId, LocalizationEditorReaders.Text, LocalizationEditorReaders.Assets);
                    coverage.OpenIssue += OpenCoverageIssue;
                    coverage.InspectIssue += InspectCoverageIssue;
                    coverage.SetPendingDraftCount(parkedText.Count);
                    coverage.SaveDrafts += () => SavePendingChanges(); view = coverage; break;
                case 5: autoView = new ProjectAutoLocalizeView(_config, channelId, setId, Changed); view = autoView; break;
                case 6: toolsView = new ProjectToolsView(_config, channelId, setId, Changed); view = toolsView; break;
                case SettingsTab:
                    view = showingSources
                        ? ProjectSettingsView.ForSources(_config, channelId, setId, Changed, EditAppearance)
                        : new ProjectSettingsView(_config, Changed, id => { if (TrySelectContext(id)) ShowTab(2); }, TrySelectConfig, OpenSetSources);
                    break;
                default:
                    var tab = (IEditorTab)Activator.CreateInstance(customTabs[_activeTabIndex - Builtins.Length].type);
                    disposableView = tab as IDisposable;
                    if (tab is IContextualLocalizationTab contextual) contextual.SetContext(Context);
                    tab.Build(_tabContent); return;
            }
            if (_activeTabIndex <= 1)
            {
                var toolbar = view.Q<Toolbar>();
                toolbar.Insert(0, EntryModeButton("Text", 0));
                toolbar.Insert(1, EntryModeButton("Assets", 1));
            }
            disposableView = view as IDisposable; _tabContent.Add(view);
            if (entryDraft?.IsPending == true)
            {
                try
                {
                    if (textView != null) textView.RestoreDraft(entryDraft); else if (assetView != null) assetView.RestoreDraft(entryDraft); else if (appearanceView != null) appearanceView.RestoreDraft(entryDraft); else return;
                    entryDraft.Dispose(); entryDraft = null;
                }
                catch (Exception error)
                {
                    DisposeView(); _tabContent.Clear(); ShowRecovery(error.Message);
                    return;
                }
            }
            if (textView != null) parkedText.Clear();
        }
        private ToolbarButton EntryModeButton(string label, int route) =>
            ModeButton(label, label.ToLowerInvariant() + "Mode", route == _activeTabIndex, () => ShowTab(route));
        private static ToolbarButton ModeButton(string label, string name, bool selected, Action open)
        {
            var button = new ToolbarButton(open) { text = label, name = name };
            LocalizationEditorStyle.Subtab(button, selected);
            return button;
        }

        private Toolbar DiagnosticModes()
        {
            void Switch(bool resources)
            {
                if (resources == showResourceDiagnostics) return;
                showResourceDiagnostics = resources;
                BuildUI();
            }
            var modes = new Toolbar { name = "diagnosticModes", style = { flexShrink = 0 } };
            modes.Add(ModeButton("Entry lookup", "diagnosticEntry", !showResourceDiagnostics, () => Switch(false)));
            modes.Add(ModeButton("Resources", "diagnosticResources", showResourceDiagnostics, () => Switch(true)));
            return modes;
        }

        private void InspectCoverageIssue(Utilities.CoverageWarning issue)
        {
            var set = _config.Sets.FirstOrDefault(s => s.Id == setId);
            var entry = set?.Entries.FirstOrDefault(e => e.Id == issue.EntryId);
            if (entry == null || !_config.Channels.Any(c => c.Id == channelId && c.SetIds.Contains(setId)
                && c.Languages.Contains(issue.LanguageCode)))
            { ShowError("This entry or language has changed. Check saved data again."); return; }
            var previous = lookup;
            bool resources = showResourceDiagnostics;
            lookup = new EntryDiagnosticsView.Selection { Key = entry.Key, Language = issue.LanguageCode };
            showResourceDiagnostics = false;
            inspectCoverageEntry = true;
            if (ShowTab(DiagnosticsRoute)) return;
            lookup = previous;
            showResourceDiagnostics = resources;
            inspectCoverageEntry = false;
        }

        private void OpenCoverageIssue(Utilities.CoverageWarning issue)
        {
            var set = _config.Sets.FirstOrDefault(item => item.Id == setId);
            var channel = _config.Channels.FirstOrDefault(item => item.Id == channelId);
            if (set == null || channel == null || !channel.SetIds.Contains(set.Id) || !channel.Languages.Contains(issue.LanguageCode)
                || !set.Entries.Any(e => e.Id == issue.EntryId && e.Kind == issue.Kind))
            { ShowError("This entry or language has changed. Check saved data again."); return; }
            if (issue.Kind == LocalizationEntryKind.Text)
            {
                if (ShowTab(0) && textView != null) { textView.TablePath = null; textView.SearchQuery = ""; textView.OpenResult(setId, issue.EntryId, issue.LanguageCode); }
            }
            else if (ShowTab(1) && assetView != null)
            {
                assetView.TablePath = null; assetView.SearchQuery = ""; assetView.SelectEntry(issue.EntryId);
                var field = assetView.Q<ObjectField>("asset_" + issue.LanguageCode);
                if (field != null) { field.Focus(); assetView.Q<ScrollView>("assetDetails")?.ScrollTo(field); }
            }
        }

        private void DiscoverCustomTabs()
        {
            customTabs.Clear();
            foreach (var type in TypeCache.GetTypesWithAttribute<LocalizationEditorTabAttribute>().Where(t => !t.IsAbstract && typeof(IEditorTab).IsAssignableFrom(t))
                .OrderBy(t => ((LocalizationEditorTabAttribute)Attribute.GetCustomAttribute(t, typeof(LocalizationEditorTabAttribute))).Order).ThenBy(t => t.FullName, StringComparer.Ordinal))
            {
                var attribute = (LocalizationEditorTabAttribute)Attribute.GetCustomAttribute(type, typeof(LocalizationEditorTabAttribute));
                customTabs.Add((attribute.TabName, type));
            }
        }
        private void ShowError(string text)
        {
            if (windowMessage == null) { windowMessage = new HelpBox("", HelpBoxMessageType.Error) { name = "windowMessage" }; rootVisualElement.Add(windowMessage); }
            windowMessage.text = text; windowMessage.style.display = string.IsNullOrEmpty(text) ? DisplayStyle.None : DisplayStyle.Flex;
        }
    }
}
