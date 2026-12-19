using System;
using System.Globalization;
using System.Linq;
using BepInEx.Configuration;
using ValheimPerformanceMonitor.Api;
using ValheimPerformanceMonitor.Core;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using TMPro;

namespace ValheimPerformanceMonitor
{
    // The native menu (F10). Kept apart from Plugin.cs; it reads and drives the plugin's state.
    public sealed partial class Plugin
    {
        private sealed class NativeMenuView
        {
            private readonly Plugin owner;
            private Button template;
            private TMP_Text textTemplate;
            private Image backdrop;
            private GameObject panel;
            private Transform currentParent;
            private GameObject benchmarkPage, historyPage, toolsPage, settingsPage;
            private Button[] tabButtons = new Button[TabCount];
            private const int TabCount = 4, ToolsTab = 2, SettingsTab = 3;
            private TMP_Text scenarioChoiceText, profileChoiceText;
            private GameObject scenarioDropdown, profileDropdown, collectionDropdown;
            // Covers the whole menu behind an open dropdown list, so a click anywhere else closes it.
            private GameObject dropdownBlocker;
            private Button scenarioChoiceButton, profileChoiceButton;
            private GameObject addNameForm;
            private TMP_Text addNameTitle, addNameError;
            private TMP_InputField addNameInput;
            private bool addingScenario;
            private TMP_Text collectionChoiceText, collectionNoteText;
            private readonly System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, GameObject>> collectionChecks = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, GameObject>>();
            // Settings: every config entry in a scrolling list, grouped by section, like the configuration manager.
            private RectTransform settingsContent;
            private ScrollRect settingsScroll;
            private CanvasGroup settingsGroup;
            private TMP_Text settingsHelpText;
            private readonly System.Collections.Generic.List<Action> settingsRefreshers = new System.Collections.Generic.List<Action>();
            private ConfigEntry<KeyboardShortcut> capturingKey;
            private TMP_Text capturingKeyText;
            private bool wasTyping;
            private string settingsPreset;
            private Collectors settingsCollectors;
            private float settingsRate;
            // History: a list of saved runs. Clicking a run opens it in a column on the right; ticking runs
            // shows up to three side by side, measured against the first (the baseline).
            private const int HistoryRowsPerPage = 8;
            private const int HistoryColumnCount = 3;
            private GameObject historyListView;
            private Image historyListInset;
            private readonly Button[] historyRows = new Button[HistoryRowsPerPage];
            private readonly Button[] historyBoxes = new Button[HistoryRowsPerPage];
            private readonly GameObject[] historyBoxMarks = new GameObject[HistoryRowsPerPage];
            private readonly HistoryColumn[] historyColumns = new HistoryColumn[HistoryColumnCount];
            private Button historyPrev, historyNext, historyClear;
            private string historyOpen, historyNotice, historyShownKey;
            private bool historyShowTicks;
            private int historyLayout = -1;
            private readonly TMP_Text[] historyRowDetails = new TMP_Text[HistoryRowsPerPage];
            private TMP_Text historyHintText, historyPageText;
            private System.Collections.Generic.List<SavedRun> historyRuns = new System.Collections.Generic.List<SavedRun>();
            private readonly System.Collections.Generic.List<string> historySelection = new System.Collections.Generic.List<string>();
            private int historyPageIndex;
            // Tools: a scrolling list like Settings (recording tools, then the others); OPEN opens the tool's page.
            private sealed class ToolRowView
            {
                internal VpmTool Tool;
                internal TMP_Text State;
                internal Button Record, Open;
                internal GameObject RecordMark;
            }
            private GameObject toolListView, toolPageView;
            private RectTransform toolsContent;
            private ScrollRect toolsScroll;
            private readonly System.Collections.Generic.List<ToolRowView> toolRowViews = new System.Collections.Generic.List<ToolRowView>();
            private readonly System.Collections.Generic.List<Button> toolRowButtons = new System.Collections.Generic.List<Button>();
            private string toolRowsKey;
            private int toolRowsInsertAt;
            private readonly Button[] toolActions = new Button[4];
            private Button toolBack, toolSwitch;
            private GameObject toolSwitchMark;
            private TMP_Text toolHintText, toolHelpText, toolNoteText, toolTitleText, toolBodyText;
            private RawImage toolChart;
            private VpmTool openTool;
            private string historyLoadedFor;
            private int activeTab;
            private readonly System.Collections.Generic.List<Button> keyboardButtons = new System.Collections.Generic.List<Button>();
            private Button focusedButton;
            private int lastActivationFrame = -1;
            private TMP_Text stateText, durationText, feedbackText, resultScenarioText, resultFlagsText;
            private const int ResultTileCount = 6;
            private readonly TMP_Text[] resultTiles = new TMP_Text[ResultTileCount];
            private BenchmarkResult resultLineFor;
            private string resultLine = "", resultFlags = "";
            // Help for the Scenario and Profile selectors while the pointer is over one; replaces the note line under the button.
            private string benchmarkHelp;
            private Button actionButton;
            private TMP_Text actionLabel;
            private readonly System.Collections.Generic.List<Button> dataButtons = new System.Collections.Generic.List<Button>();
            private string[] scenarios, profiles;
            private double nextRefresh;
            private NativeDropdownStyle dropdownStyle;
            private NativeControlStyle controlStyle;
            private readonly System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, GameObject>> scenarioChecks = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, GameObject>>();
            private readonly System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, GameObject>> profileChecks = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, GameObject>>();
            private static string loggedDropdownStyle;
            // Resources.FindObjectsOfTypeAll walks every loaded asset; with a large modpack one walk costs hundreds of ms, so results outlive the menu.
            private static NativeDropdownStyle cachedDropdownStyle;
            private static NativeControlStyle cachedControlStyle;
            private static string cachedStyleScene;

            // Styling sources taken from one of Valheim's own TMP_Dropdowns (e.g. the Settings dialog).
            private sealed class NativeDropdownStyle
            {
                internal TMP_Dropdown Dropdown;
                internal Image List;
                internal Toggle Item;
                internal Image ItemBackground;
                internal Image Checkmark;
                internal TMP_Text ItemText;
                internal Image Arrow;
                internal float RowHeight;
            }

            internal NativeMenuView(Plugin plugin) { owner = plugin; }

            // Shows a menu kept from an earlier open: fresh choices and values, the Benchmark tab, nothing half-done.
            internal bool Reopen(string[] scenarioChoices, string[] profileChoices)
            {
                if (panel == null || backdrop == null) return false;
                if (!scenarios.SequenceEqual(scenarioChoices)) { scenarios = scenarioChoices; BuildNameDropdown(true); }
                if (!profiles.SequenceEqual(profileChoices)) { profiles = profileChoices; BuildNameDropdown(false); }
                backdrop.color = new Color(0, 0, 0, 0.68f);
                GraphicRaycaster raycaster = backdrop.GetComponent<GraphicRaycaster>();
                if (raycaster != null) raycaster.enabled = true;
                panel.SetActive(true);
                historyLoadedFor = null;
                wasTyping = false;
                ShowSettingHelp(null);
                SelectTab(0);
                return true;
            }

            internal bool Open(string[] scenarioChoices, string[] profileChoices)
            {
                scenarios = scenarioChoices;
                profiles = profileChoices;
                template = FindTemplateButton();
                textTemplate = template == null ? null : template.GetComponentInChildren<TMP_Text>(true);
                if (template == null || textTemplate == null || owner.inputBlocker == null) return false;
                CanvasScaler scaler = owner.inputBlocker.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920, 1080);
                scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
                scaler.matchWidthOrHeight = 0.5f;
                Canvas canvas = owner.inputBlocker.GetComponent<Canvas>();
                canvas.pixelPerfect = false;

                backdrop = owner.inputBlocker.GetComponent<Image>();
                backdrop.color = new Color(0, 0, 0, 0.68f);
                panel = new GameObject("VPM Native Menu Panel", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                panel.transform.SetParent(owner.inputBlocker.transform, false);
                RectTransform panelRect = panel.GetComponent<RectTransform>();
                panelRect.anchorMin = panelRect.anchorMax = new Vector2(0.5f, 0.5f);
                panelRect.anchoredPosition = Vector2.zero;
                panelRect.sizeDelta = new Vector2(950, 712);
                Image panelImage = panel.GetComponent<Image>();
                Sprite woodSprite = FindNativeSprite("woodpanel_trophys", "woodpanel_highres", "woodpanel_large");
                Image sourceImage = FindNativeDialogPanelImage();
                panelImage.material = FindNativeMaterial("litpanel") ?? (sourceImage == null ? null : sourceImage.material);
                panelImage.sprite = woodSprite != null ? woodSprite : (sourceImage == null ? null : sourceImage.sprite);
                panelImage.type = Image.Type.Sliced;
                panelImage.pixelsPerUnitMultiplier = SceneManager.GetActiveScene().name == "start" ? 2f : 1f;
                panelImage.color = panelImage.sprite != null ? Color.white : new Color(0.19f, 0.13f, 0.075f, 0.99f);
                panelImage.raycastTarget = false;
                currentParent = panel.transform;

                AddText("VALHEIM PERFORMANCE MONITOR", new Vector2(0, 286), new Vector2(760, 40), 26, TextAlignmentOptions.Center, true);
                AddButton("×", new Vector2(410, 286), new Vector2(40, 40), () => owner.CloseMainMenu());
                tabButtons[0] = AddButton("BENCHMARK", new Vector2(-285, 238), new Vector2(182, 42), () => SelectTab(0));
                tabButtons[1] = AddButton("HISTORY", new Vector2(-95, 238), new Vector2(182, 42), () => SelectTab(1));
                tabButtons[ToolsTab] = AddButton("TOOLS", new Vector2(95, 238), new Vector2(182, 42), () => SelectTab(ToolsTab));
                tabButtons[SettingsTab] = AddButton("SETTINGS", new Vector2(285, 238), new Vector2(182, 42), () => SelectTab(SettingsTab));
                // The tabs sit on an orange rule, as in the crafting window; each page's parts sit in dark insets below it.
                AddFill(new Vector2(0, 216), new Vector2(860, 2), new Color(1f, 0.66f, 0.26f, 0.85f));

                benchmarkPage = CreatePage("VPM Benchmark Page");
                currentParent = benchmarkPage.transform;
                // Each box has its section bar above it, as in Settings; the first bar also shows the run state.
                AddInset(new Vector2(0, 65), new Vector2(SettingBoxWidth, 222));
                AddInset(new Vector2(0, -166), new Vector2(SettingBoxWidth, 148));
                stateText = AddSectionBar("READY TO BENCHMARK", 195, SettingBoxWidth);
                AddSectionBar("LAST RESULT", -69, SettingBoxWidth);
                string sceneName = SceneManager.GetActiveScene().name;
                if (cachedStyleScene != sceneName || cachedDropdownStyle == null || cachedDropdownStyle.Dropdown == null)
                    cachedDropdownStyle = FindNativeDropdownStyle();
                if (cachedStyleScene != sceneName || cachedControlStyle == null || (cachedControlStyle.ToggleBox == null && cachedControlStyle.SliderHandle == null))
                    cachedControlStyle = FindNativeControlStyle();
                cachedStyleScene = sceneName;
                dropdownStyle = cachedDropdownStyle;
                controlStyle = cachedControlStyle;
                scenarioChecks.Clear();
                profileChecks.Clear();
                collectionChecks.Clear();
                // Four selectors at y=88 with height 42 (bottom edge 67); lists open just below them.
                AddText("SCENARIO", new Vector2(-306, 126), new Vector2(190, 26), 16, TextAlignmentOptions.Left, true);
                dropdownBlocker = CreateDropdownBlocker();
                Button scenarioChoice = AddButton("", new Vector2(-306, 88), new Vector2(190, 42), () => ToggleDropdown(scenarioDropdown));
                scenarioChoiceButton = scenarioChoice;
                AddBenchmarkHelp(scenarioChoice, "<b>Scenario</b>  What you are testing: a place or situation, such as Base or Meadows. It is only a label saved with the run.");
                scenarioChoiceText = scenarioChoice.GetComponentInChildren<TMP_Text>(true);
                AddSelectorArrow(scenarioChoice, scenarioChoiceText);
                BuildNameDropdown(true);

                AddText("PROFILE", new Vector2(-102, 126), new Vector2(190, 26), 16, TextAlignmentOptions.Left, true);
                Button profileChoice = AddButton("", new Vector2(-102, 88), new Vector2(190, 42), () => ToggleDropdown(profileDropdown));
                profileChoiceButton = profileChoice;
                AddBenchmarkHelp(profileChoice, "<b>Profile</b>  Your mod setup, such as Vanilla or Big modlist. It is only a label; VPM does not check which mods are loaded.");
                profileChoiceText = profileChoice.GetComponentInChildren<TMP_Text>(true);
                AddSelectorArrow(profileChoice, profileChoiceText);
                BuildNameDropdown(false);

                AddText("COLLECTION", new Vector2(102, 126), new Vector2(190, 26), 16, TextAlignmentOptions.Left, true);
                Button collectionChoice = AddButton("", new Vector2(102, 88), new Vector2(190, 42), () => ToggleDropdown(collectionDropdown));
                collectionChoiceText = collectionChoice.GetComponentInChildren<TMP_Text>(true);
                AddSelectorArrow(collectionChoice, collectionChoiceText);
                dataButtons.Add(collectionChoice);
                collectionDropdown = CreateDropdown(CollectionPresets.Names.Concat(new[] { CollectionPresets.Custom }).ToArray(), new Vector2(102, 65), 190, collectionChecks,
                    (choice) => { owner.collectionPreset.Value = choice; CloseDropdowns(); SetKeyboardFocus(collectionChoice); Refresh(true); });
                collectionDropdown.SetActive(false);

                AddText("DURATION", new Vector2(306, 126), new Vector2(190, 26), 16, TextAlignmentOptions.Left, true);
                durationText = AddText("60 seconds", new Vector2(306, 88), new Vector2(190, 42), 20, TextAlignmentOptions.Center, true);
                GameObject action = CreateButtonObject("START BENCHMARK", new Vector2(0, 20), new Vector2(370, 56));
                actionButton = action.GetComponent<Button>();
                actionLabel = action.GetComponentInChildren<TMP_Text>(true);
                actionButton.onClick.AddListener(ExecuteAction);
                keyboardButtons.Add(actionButton);
                feedbackText = AddText("", new Vector2(0, -27), new Vector2(790, 36), 15, TextAlignmentOptions.Center, false);
                collectionNoteText = AddText("", new Vector2(0, -27), new Vector2(790, 36), 15, TextAlignmentOptions.Center, false);
                foreach (TMP_Text note in new[] { feedbackText, collectionNoteText })
                {
                    note.enableAutoSizing = true;
                    note.fontSizeMin = 11;
                    note.fontSizeMax = 15;
                }
                // Last result: the run's description, six figures in tiles, and its flags.
                resultScenarioText = AddText("", new Vector2(0, -107), new Vector2(790, 24), 16, TextAlignmentOptions.Center, false);
                resultScenarioText.textWrappingMode = TextWrappingModes.NoWrap;
                resultScenarioText.overflowMode = TextOverflowModes.Ellipsis;
                resultScenarioText.enableAutoSizing = true;
                resultScenarioText.fontSizeMin = 11;
                resultScenarioText.fontSizeMax = 16;
                const float tileWidth = 128, tileGap = 4;
                for (int i = 0; i < ResultTileCount; i++)
                {
                    Vector2 tile = new Vector2((i - (ResultTileCount - 1) / 2f) * (tileWidth + tileGap), -149);
                    AddFill(tile, new Vector2(tileWidth, 56), new Color(0f, 0f, 0f, 0.3f));
                    resultTiles[i] = AddText("", tile, new Vector2(tileWidth - 4, 54), 20, TextAlignmentOptions.Center, true);
                    resultTiles[i].textWrappingMode = TextWrappingModes.NoWrap;
                }
                resultFlagsText = AddText("", new Vector2(0, -207), new Vector2(790, 44), 14, TextAlignmentOptions.Center, false);
                resultFlagsText.enableAutoSizing = true;
                resultFlagsText.fontSizeMin = 11;
                resultFlagsText.fontSizeMax = 14;

                historyPage = CreatePage("VPM History Page");
                currentParent = historyPage.transform;
                BuildHistory();

                toolsPage = CreatePage("VPM Tools Page");
                currentParent = toolsPage.transform;
                BuildTools();

                settingsPage = CreatePage("VPM Settings Page");
                currentParent = settingsPage.transform;
                BuildSettings();
                currentParent = panel.transform;
                SelectTab(0);
                return true;
            }

            // Shows help on the note line under the START button while the pointer is over the control.
            private void AddBenchmarkHelp(Button control, string help)
            {
                SettingHover hover = control.gameObject.AddComponent<SettingHover>();
                hover.Enter = () => { benchmarkHelp = help; RefreshNotes(); };
                hover.Exit = () => { if (benchmarkHelp == help) { benchmarkHelp = null; RefreshNotes(); } };
            }

            // The line under the button holds, in order: hover help, the latest feedback, the collection's note.
            private void RefreshNotes()
            {
                if (feedbackText == null || collectionNoteText == null) return;
                string name; Collectors active; float rate;
                owner.ResolveCollection(out name, out active, out rate);
                bool feedback = !string.IsNullOrEmpty(owner.menuFeedback);
                SetText(feedbackText, benchmarkHelp == null ? owner.menuFeedback : "");
                SetText(collectionNoteText, benchmarkHelp ?? (feedback ? "" : CollectionNote(name)));
            }

            private GameObject CreatePage(string name)
            {
                GameObject page = new GameObject(name, typeof(RectTransform));
                page.transform.SetParent(panel.transform, false);
                RectTransform rect = page.GetComponent<RectTransform>();
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = new Vector2(0, -22);
                rect.sizeDelta = new Vector2(850, 548);
                return page;
            }

            private void SelectTab(int tab)
            {
                activeTab = Mathf.Clamp(tab, 0, TabCount - 1);
                if (benchmarkPage != null) benchmarkPage.SetActive(activeTab == 0);
                if (historyPage != null) historyPage.SetActive(activeTab == 1);
                if (toolsPage != null) toolsPage.SetActive(activeTab == ToolsTab);
                if (settingsPage != null) settingsPage.SetActive(activeTab == SettingsTab);
                if (activeTab == ToolsTab) ShowToolList();
                StopKeyCapture();
                CloseDropdowns();
                benchmarkHelp = null;
                if (addNameForm != null && addNameForm.activeSelf) { addNameInput.DeactivateInputField(); addNameForm.SetActive(false); }
                if (activeTab == 1 && historyListView != null)
                {
                    LoadHistory();
                    historyNotice = null;
                }
                for (int i = 0; i < tabButtons.Length; i++)
                    if (tabButtons[i] != null) SetSelectedTint(tabButtons[i], i == activeTab);
                if (tabButtons[activeTab] != null) SetKeyboardFocus(tabButtons[activeTab]);
                if (stateText != null) Refresh(true);
            }

            // top: x and top-edge y of the list in benchmarkPage space. Rows stay Buttons in keyboardButtons;
            // with a native TMP_Dropdown found they take its template styling, otherwise the wood-panel fallback.
            private GameObject CreateDropdown(string[] choices, Vector2 top, float width, System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, GameObject>> checks, Action<string> selected, Action addNew = null)
            {
                NativeDropdownStyle style = dropdownStyle;
                const float padding = 6f;
                float rowHeight = style == null ? 32f : style.RowHeight;
                float rowWidth = style == null ? width - 14f : width - 2f * padding;
                int rows = choices.Length + (addNew == null ? 0 : 1);
                float height = style == null ? rows * 36f + 12f : rows * rowHeight + 2f * padding;
                GameObject list = new GameObject("VPM Dropdown List", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                list.transform.SetParent(benchmarkPage.transform, false);
                RectTransform rect = list.GetComponent<RectTransform>();
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = new Vector2(top.x, top.y - height / 2f);
                rect.sizeDelta = new Vector2(width, height);
                Image bg = list.GetComponent<Image>();
                if (style != null && style.List != null)
                {
                    CopyImageStyle(bg, style.List);
                }
                else
                {
                    bg.sprite = FindNativeSprite("woodpanel_trophys", "woodpanel_settings", "woodpanel_large");
                    bg.type = Image.Type.Sliced;
                    bg.pixelsPerUnitMultiplier = ScenePixelScale();
                    bg.material = FindNativeMaterial("litpanel");
                    bg.color = Color.white;
                }
                bg.raycastTarget = true;
                for (int i = 0; i < choices.Length; i++)
                {
                    string choice = choices[i];
                    float y = style == null
                        ? (choices.Length * 36f / 2f) - 24f - i * 36f
                        : height / 2f - padding - rowHeight / 2f - i * rowHeight;
                    Button option = AddButton(choice == "Default" ? "DEFAULT" : choice.ToUpperInvariant(), new Vector2(0, y), new Vector2(rowWidth, rowHeight), () => selected(choice));
                    option.transform.SetParent(list.transform, false);
                    RectTransform optionRect = option.GetComponent<RectTransform>();
                    optionRect.anchorMin = optionRect.anchorMax = new Vector2(0.5f, 0.5f);
                    optionRect.anchoredPosition = new Vector2(0, y);
                    optionRect.sizeDelta = new Vector2(rowWidth, rowHeight);
                    if (style != null) StyleDropdownRow(option, style);
                    CreateRowCheck(option, style);
                    // Every row is recorded, so focus and the current-item mark work with or without a native style.
                    checks.Add(new System.Collections.Generic.KeyValuePair<string, GameObject>(choice, option.gameObject));
                }
                if (addNew != null)
                {
                    int i = choices.Length;
                    float y = style == null ? (rows * 36f / 2f) - 24f - i * 36f : height / 2f - padding - rowHeight / 2f - i * rowHeight;
                    Button add = AddButton("+ ADD NEW", new Vector2(0, y), new Vector2(rowWidth, rowHeight), () => addNew());
                    add.transform.SetParent(list.transform, false);
                    RectTransform addRect = add.GetComponent<RectTransform>();
                    addRect.anchorMin = addRect.anchorMax = new Vector2(0.5f, 0.5f);
                    addRect.anchoredPosition = new Vector2(0, y);
                    addRect.sizeDelta = new Vector2(rowWidth, rowHeight);
                    if (style != null) StyleDropdownRow(add, style);
                    TMP_Text addText = add.GetComponentInChildren<TMP_Text>(true);
                    if (addText != null) addText.color = new Color(1f, 0.79f, 0.47f);
                }
                return list;
            }

            // Scenario and profile lists: Default, the names added so far, then a row that adds another.
            private void BuildNameDropdown(bool isScenario)
            {
                GameObject old = isScenario ? scenarioDropdown : profileDropdown;
                if (old != null) UnityEngine.Object.Destroy(old);
                var checks = isScenario ? scenarioChecks : profileChecks;
                checks.Clear();
                Button choiceButton = isScenario ? scenarioChoiceButton : profileChoiceButton;
                GameObject list = CreateDropdown(isScenario ? scenarios : profiles, new Vector2(isScenario ? -306 : -102, 65), 190, checks, (choice) =>
                {
                    if (isScenario) owner.menuScenario = choice; else owner.menuProfile = choice;
                    owner.SaveMenuSelection();
                    CloseDropdowns();
                    SetKeyboardFocus(choiceButton);
                    Refresh(true);
                }, () => OpenAddName(isScenario));
                list.SetActive(false);
                if (isScenario) scenarioDropdown = list; else profileDropdown = list;
            }

            private GameObject CreateDropdownBlocker()
            {
                GameObject blocker = new GameObject("VPM Dropdown Blocker", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button));
                blocker.transform.SetParent(benchmarkPage.transform, false);
                RectTransform rect = blocker.GetComponent<RectTransform>();
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = Vector2.zero;
                rect.sizeDelta = new Vector2(8000, 8000);
                Image image = blocker.GetComponent<Image>();
                image.color = new Color(0, 0, 0, 0);
                image.raycastTarget = true;
                Button button = blocker.GetComponent<Button>();
                button.transition = Selectable.Transition.None;
                Navigation none = new Navigation { mode = Navigation.Mode.None };
                button.navigation = none;
                button.onClick.AddListener(CloseDropdowns);
                blocker.SetActive(false);
                return blocker;
            }

            // A small form over the benchmark page for typing a new scenario or profile name.
            private void OpenAddName(bool isScenario)
            {
                CloseDropdowns();
                addingScenario = isScenario;
                if (addNameForm == null) BuildAddNameForm();
                SetText(addNameTitle, isScenario ? "NEW SCENARIO" : "NEW PROFILE");
                SetText(addNameError, "");
                addNameInput.text = "";
                addNameForm.SetActive(true);
                addNameForm.transform.SetAsLastSibling();
                EventSystem.current?.SetSelectedGameObject(addNameInput.gameObject);
                addNameInput.ActivateInputField();
            }

            private void CloseAddName()
            {
                if (addNameForm == null || !addNameForm.activeSelf) return;
                if (addNameInput != null) addNameInput.DeactivateInputField();
                addNameForm.SetActive(false);
                SetKeyboardFocus(addingScenario ? scenarioChoiceButton : profileChoiceButton);
            }

            private void SubmitAddName()
            {
                if (addNameForm == null || !addNameForm.activeSelf) return;
                string error = owner.AddMenuChoice(addingScenario, addNameInput.text);
                if (error != null)
                {
                    SetText(addNameError, error);
                    addNameInput.ActivateInputField();
                    return;
                }
                if (addingScenario) scenarios = owner.MenuScenarioChoices; else profiles = owner.MenuProfileChoices;
                BuildNameDropdown(addingScenario);
                CloseAddName();
                Refresh(true);
            }

            private void BuildAddNameForm()
            {
                Transform priorParent = currentParent;
                // A dim backdrop over the whole page keeps the controls behind the form out of the way;
                // clicking it cancels, like clicking away from a dropdown.
                addNameForm = new GameObject("VPM Add Name", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button));
                addNameForm.transform.SetParent(benchmarkPage.transform, false);
                RectTransform backdropRect = addNameForm.GetComponent<RectTransform>();
                backdropRect.anchorMin = Vector2.zero;
                backdropRect.anchorMax = Vector2.one;
                backdropRect.offsetMin = backdropRect.offsetMax = Vector2.zero;
                Image backdrop = addNameForm.GetComponent<Image>();
                backdrop.color = new Color(0f, 0f, 0f, 0.6f);
                backdrop.raycastTarget = true;
                Button backdropButton = addNameForm.GetComponent<Button>();
                backdropButton.transition = Selectable.Transition.None;
                backdropButton.navigation = new Navigation { mode = Navigation.Mode.None };
                backdropButton.onClick.AddListener(CloseAddName);
                GameObject box = new GameObject("VPM Add Name Box", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                box.transform.SetParent(addNameForm.transform, false);
                RectTransform rect = box.GetComponent<RectTransform>();
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = new Vector2(0, 40);
                rect.sizeDelta = new Vector2(460, 230);
                Image bg = box.GetComponent<Image>();
                bg.sprite = FindNativeSprite("woodpanel_trophys", "woodpanel_settings", "woodpanel_large");
                bg.type = Image.Type.Sliced;
                bg.pixelsPerUnitMultiplier = ScenePixelScale();
                bg.material = FindNativeMaterial("litpanel");
                bg.color = bg.sprite != null ? Color.white : new Color(0.19f, 0.13f, 0.075f, 0.99f);
                bg.raycastTarget = true;
                currentParent = box.transform;
                addNameTitle = AddText("", new Vector2(0, 74), new Vector2(400, 32), 20, TextAlignmentOptions.Center, true);
                addNameInput = CreateInputField(new Vector2(0, 22), new Vector2(380, 44));
                addNameError = AddText("", new Vector2(0, -20), new Vector2(400, 24), 15, TextAlignmentOptions.Center, false);
                addNameError.color = new Color(1f, 0.55f, 0.45f);
                AddButton("ADD", new Vector2(-96, -66), new Vector2(170, 42), SubmitAddName);
                AddButton("CANCEL", new Vector2(96, -66), new Vector2(170, 42), CloseAddName);
                currentParent = priorParent;
                addNameForm.SetActive(false);
            }

            private TMP_InputField CreateInputField(Vector2 position, Vector2 size, string hint = "Name", float fontSize = 20, int limit = Plugin.ChoiceNameLimit, bool allowCommas = false)
            {
                GameObject root = new GameObject("VPM Name Input", typeof(RectTransform));
                root.SetActive(false);
                root.transform.SetParent(currentParent, false);
                RectTransform rect = root.GetComponent<RectTransform>();
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = position;
                rect.sizeDelta = size;
                Image bg = root.AddComponent<Image>();
                bg.color = new Color(0f, 0f, 0f, 0.55f);
                GameObject area = new GameObject("Text Area", typeof(RectTransform), typeof(RectMask2D));
                area.transform.SetParent(root.transform, false);
                RectTransform areaRect = area.GetComponent<RectTransform>();
                areaRect.anchorMin = Vector2.zero;
                areaRect.anchorMax = Vector2.one;
                areaRect.offsetMin = new Vector2(12, 4);
                areaRect.offsetMax = new Vector2(-12, -4);
                Transform priorParent = currentParent;
                currentParent = area.transform;
                TMP_Text placeholder = AddText(hint, Vector2.zero, Vector2.zero, fontSize, TextAlignmentOptions.MidlineLeft, false);
                placeholder.color = new Color(1f, 1f, 1f, 0.35f);
                TMP_Text text = AddText("", Vector2.zero, Vector2.zero, fontSize, TextAlignmentOptions.MidlineLeft, false);
                text.textWrappingMode = TextWrappingModes.NoWrap;
                currentParent = priorParent;
                foreach (TMP_Text t in new[] { placeholder, text })
                {
                    RectTransform r = t.rectTransform;
                    r.anchorMin = Vector2.zero;
                    r.anchorMax = Vector2.one;
                    r.offsetMin = r.offsetMax = Vector2.zero;
                }
                TMP_InputField input = root.AddComponent<TMP_InputField>();
                input.textViewport = areaRect;
                input.textComponent = text;
                input.placeholder = placeholder;
                input.fontAsset = text.font;
                input.pointSize = fontSize;
                input.characterLimit = limit;
                input.lineType = TMP_InputField.LineType.SingleLine;
                input.caretColor = Color.white;
                input.customCaretColor = true;
                input.selectionColor = new Color(1f, 0.64f, 0.22f, 0.45f);
                input.targetGraphic = bg;
                input.navigation = new Navigation { mode = Navigation.Mode.None };
                if (!allowCommas) input.onValidateInput = (string current, int index, char added) => added == ',' ? '\0' : added;
                root.SetActive(true);
                return input;
            }

            // Valheim's dropdown marks the current item with its Toggle graphic: a sprite-less Image that fills
            // the row in orange. Copy that graphic as-is; without a native style, draw a dimmer full-row fill
            // so the row's white text stays readable.
            private static void CreateRowCheck(Button row, NativeDropdownStyle style)
            {
                Image source = style == null ? null : style.Checkmark;
                GameObject check = new GameObject("Item Checkmark", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                check.transform.SetParent(row.transform, false);
                check.transform.SetSiblingIndex(0);
                Image checkImage = check.GetComponent<Image>();
                if (source != null) CopyImageStyle(checkImage, source);
                else checkImage.color = new Color(1f, 0.64f, 0.22f, 0.38f);
                checkImage.raycastTarget = false;
                RectTransform checkRect = checkImage.rectTransform;
                if (source != null && IsItemLayoutChild(source.rectTransform, style)) CopyRectLayout(checkRect, source.rectTransform);
                else if (source != null && source.sprite != null)
                {
                    checkRect.anchorMin = checkRect.anchorMax = new Vector2(0f, 0.5f);
                    checkRect.pivot = new Vector2(0.5f, 0.5f);
                    checkRect.anchoredPosition = new Vector2(15f, 0f);
                    checkRect.sizeDelta = new Vector2(18f, 18f);
                }
                else
                {
                    checkRect.anchorMin = Vector2.zero;
                    checkRect.anchorMax = Vector2.one;
                    checkRect.offsetMin = checkRect.offsetMax = Vector2.zero;
                }
                check.SetActive(false);
            }

            private void StyleDropdownRow(Button row, NativeDropdownStyle style)
            {
                row.gameObject.name = "VPM Dropdown Item";
                Image image = row.targetGraphic as Image;
                if (image != null)
                {
                    if (style.ItemBackground != null) CopyImageStyle(image, style.ItemBackground);
                    else { image.sprite = null; image.color = new Color(1f, 1f, 1f, 0f); }
                    image.raycastTarget = true;
                }
                row.colors = style.Item.colors;
                row.transition = style.Item.transition == Selectable.Transition.Animation ? Selectable.Transition.ColorTint : style.Item.transition;
                if (row.transition == Selectable.Transition.SpriteSwap) row.spriteState = style.Item.spriteState;

                TMP_Text label = row.GetComponentInChildren<TMP_Text>(true);
                TMP_Text source = style.ItemText;
                if (label != null && source != null)
                {
                    if (source.font != null)
                    {
                        label.font = source.font;
                        label.fontSharedMaterial = source.fontSharedMaterial;
                    }
                    label.enableAutoSizing = false;
                    label.fontSize = Mathf.Clamp(source.enableAutoSizing ? source.fontSizeMax : source.fontSize, 12f, 24f);
                    label.color = source.color;
                    label.fontStyle = source.fontStyle;
                    label.alignment = source.alignment;
                    label.textWrappingMode = TextWrappingModes.NoWrap;
                    // Valheim's item font has no ellipsis glyph, so Ellipsis logs a warning per row.
                    label.overflowMode = TextOverflowModes.Truncate;
                    if (IsItemLayoutChild(source.rectTransform, style)) CopyRectLayout(label.rectTransform, source.rectTransform);
                    else
                    {
                        label.rectTransform.anchorMin = Vector2.zero;
                        label.rectTransform.anchorMax = Vector2.one;
                        label.rectTransform.offsetMin = new Vector2(30f, 1f);
                        label.rectTransform.offsetMax = new Vector2(-8f, -1f);
                    }
                }
            }

            private void AddSelectorArrow(Button selector, TMP_Text label)
            {
                Image source = dropdownStyle == null ? null : dropdownStyle.Arrow;
                Sprite sprite = source != null ? source.sprite : FindNativeSprite("DropdownArrow");
                if (selector == null || sprite == null) return;
                GameObject arrow = new GameObject("Arrow", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                arrow.transform.SetParent(selector.transform, false);
                Image image = arrow.GetComponent<Image>();
                if (source != null) CopyImageStyle(image, source);
                else { image.sprite = sprite; image.color = Color.white; }
                image.type = Image.Type.Simple;
                image.preserveAspect = true;
                image.raycastTarget = false;
                float size = 18f;
                if (source != null && source.rectTransform.anchorMin == source.rectTransform.anchorMax)
                    size = Mathf.Clamp(Mathf.Max(source.rectTransform.sizeDelta.x, source.rectTransform.sizeDelta.y), 12f, 24f);
                RectTransform rect = image.rectTransform;
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1f, 0.5f);
                rect.sizeDelta = new Vector2(size, size);
                rect.anchoredPosition = new Vector2(-12f, 0f);
                if (source != null) rect.localRotation = source.rectTransform.localRotation;
                if (label != null)
                {
                    // Symmetric insets keep the centred caption clear of the arrow.
                    label.rectTransform.offsetMin = new Vector2(size + 16f, 2f);
                    label.rectTransform.offsetMax = new Vector2(-(size + 16f), -2f);
                }
            }

            private NativeDropdownStyle FindNativeDropdownStyle()
            {
                try
                {
                    TMP_Dropdown best = null;
                    Toggle bestItem = null;
                    int bestScore = -1;
                    foreach (TMP_Dropdown candidate in Resources.FindObjectsOfTypeAll<TMP_Dropdown>())
                    {
                        if (candidate == null || candidate.template == null) continue;
                        Toggle item = candidate.template.GetComponentInChildren<Toggle>(true);
                        if (item == null) continue;
                        int score = 0;
                        if (candidate.itemText != null) score += 1;
                        if (candidate.gameObject.scene.IsValid()) score += 1;
                        if (candidate.transform.root.name.IndexOf("setting", StringComparison.OrdinalIgnoreCase) >= 0) score += 2;
                        if (score > bestScore) { best = candidate; bestItem = item; bestScore = score; }
                    }
                    if (best == null)
                    {
                        LogDropdownStyleOnce("none", "VPM menu dropdowns: no native TMP_Dropdown with a template found (" +
                            Resources.FindObjectsOfTypeAll<Dropdown>().Length.ToString(CultureInfo.InvariantCulture) + " legacy Dropdowns); using the wood-panel fallback.");
                        return null;
                    }

                    NativeDropdownStyle style = new NativeDropdownStyle { Dropdown = best, Item = bestItem, ItemText = best.itemText };
                    style.List = best.template.GetComponent<Image>();
                    if (style.List == null)
                    {
                        ScrollRect scroll = best.template.GetComponent<ScrollRect>();
                        if (scroll != null && scroll.viewport != null) style.List = scroll.viewport.GetComponent<Image>();
                    }
                    style.ItemBackground = bestItem.targetGraphic as Image;
                    style.Checkmark = bestItem.graphic as Image;
                    foreach (Image image in best.GetComponentsInChildren<Image>(true))
                    {
                        if (image == null || image.sprite == null || image.gameObject == best.gameObject || image.transform.IsChildOf(best.template)) continue;
                        if (image.name.IndexOf("arrow", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        style.Arrow = image;
                        break;
                    }
                    RectTransform itemRect = bestItem.GetComponent<RectTransform>();
                    float itemHeight = itemRect == null ? 0f : Mathf.Approximately(itemRect.anchorMin.y, itemRect.anchorMax.y) ? itemRect.sizeDelta.y : itemRect.rect.height;
                    style.RowHeight = itemHeight > 1f && !float.IsNaN(itemHeight) ? Mathf.Clamp(itemHeight, 26f, 44f) : 32f;

                    LogDropdownStyleOnce(TransformPath(best.transform),
                        "VPM menu dropdowns: styled from native TMP_Dropdown '" + TransformPath(best.transform) + "' (" +
                        (best.gameObject.scene.IsValid() ? "scene " + best.gameObject.scene.name : "prefab asset") + "); list sprite=" + SpriteName(style.List) +
                        ", item background sprite=" + SpriteName(style.ItemBackground) + ", checkmark sprite=" + SpriteName(style.Checkmark) +
                        ", arrow=" + (style.Arrow == null ? "none" : style.Arrow.name + "/" + SpriteName(style.Arrow)) +
                        ", item font=" + (style.ItemText == null || style.ItemText.font == null ? "none" : style.ItemText.font.name) +
                        " size " + (style.ItemText == null ? "-" : style.ItemText.fontSize.ToString("F0", CultureInfo.InvariantCulture)) +
                        ", item height " + itemHeight.ToString("F0", CultureInfo.InvariantCulture) + " to row " + style.RowHeight.ToString("F0", CultureInfo.InvariantCulture) + ".");
                    return style;
                }
                catch (Exception ex)
                {
                    owner.Logger.LogWarning("VPM menu dropdowns: native dropdown lookup failed, using fallback: " + ex.Message);
                    return null;
                }
            }

            private void LogDropdownStyleOnce(string key, string message)
            {
                if (loggedDropdownStyle == key) return;
                loggedDropdownStyle = key;
                owner.Logger.LogInfo(message);
                // Also to the Unity log: the plugin logger's lines have not been reaching LogOutput.log.
                UnityEngine.Debug.Log("[VPM] " + message);
            }

            private static bool IsItemLayoutChild(RectTransform rect, NativeDropdownStyle style)
            {
                Transform parent = rect == null ? null : rect.parent;
                return parent != null && (parent == style.Item.transform || (style.ItemBackground != null && parent == style.ItemBackground.transform));
            }

            private static void CopyImageStyle(Image target, Image source)
            {
                target.sprite = source.sprite;
                target.type = source.type;
                target.color = source.color;
                target.material = source.material;
                target.fillCenter = source.fillCenter;
                target.preserveAspect = source.preserveAspect;
                target.pixelsPerUnitMultiplier = source.pixelsPerUnitMultiplier * ScenePixelScale();
            }

            private static void CopyRectLayout(RectTransform target, RectTransform source)
            {
                target.anchorMin = source.anchorMin;
                target.anchorMax = source.anchorMax;
                target.pivot = source.pivot;
                target.anchoredPosition = source.anchoredPosition;
                target.sizeDelta = source.sizeDelta;
                target.localRotation = source.localRotation;
                target.localScale = source.localScale;
            }

            private static float ScenePixelScale() { return SceneManager.GetActiveScene().name == "start" ? 2f : 1f; }

            private static string SpriteName(Image image) { return image == null || image.sprite == null ? "none" : image.sprite.name; }

            private static string TransformPath(Transform transform)
            {
                string path = transform.name;
                for (Transform parent = transform.parent; parent != null; parent = parent.parent) path = parent.name + "/" + path;
                return path;
            }

            // Normal label colors of dropdown rows, so the current row can switch to dark text and back.
            private readonly System.Collections.Generic.Dictionary<TMP_Text, Color> rowLabelColors = new System.Collections.Generic.Dictionary<TMP_Text, Color>();
            private static readonly Color CurrentRowText = new Color(0.16f, 0.1f, 0.05f);

            // The current row is filled with the orange mark, so its label turns dark to stay readable.
            private void UpdateChecks(System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, GameObject>> rows, string current)
            {
                foreach (var row in rows)
                {
                    if (row.Value == null) continue;
                    Transform check = row.Value.transform.Find("Item Checkmark");
                    bool on = row.Key == current;
                    if (check != null && check.gameObject.activeSelf != on) check.gameObject.SetActive(on);
                    TMP_Text label = row.Value.GetComponentInChildren<TMP_Text>(true);
                    if (label == null) continue;
                    Color normal;
                    if (!rowLabelColors.TryGetValue(label, out normal)) { normal = label.color; rowLabelColors[label] = normal; }
                    label.color = on ? CurrentRowText : normal;
                }
            }

            private void ToggleDropdown(GameObject dropdown)
            {
                if (dropdown == null) return;
                bool show = !dropdown.activeSelf;
                CloseDropdowns();
                dropdown.SetActive(show);
                if (!show) return;
                if (dropdownBlocker != null)
                {
                    dropdownBlocker.SetActive(true);
                    dropdownBlocker.transform.SetAsLastSibling();
                }
                dropdown.transform.SetAsLastSibling();
                // Keyboard focus starts on the row that is currently selected, not the first row.
                string current = dropdown == scenarioDropdown ? owner.menuScenario : dropdown == profileDropdown ? owner.menuProfile : owner.collectionPreset.Value;
                foreach (var row in dropdown == scenarioDropdown ? scenarioChecks : dropdown == profileDropdown ? profileChecks : collectionChecks)
                    if (row.Key == current && row.Value != null)
                    {
                        Button button = row.Value.GetComponent<Button>();
                        if (button != null) SetKeyboardFocus(button);
                        break;
                    }
            }

            private bool AnyDropdownOpen()
            {
                return (scenarioDropdown != null && scenarioDropdown.activeSelf) || (profileDropdown != null && profileDropdown.activeSelf)
                    || (collectionDropdown != null && collectionDropdown.activeSelf);
            }

            private void CloseDropdowns()
            {
                if (dropdownBlocker != null) dropdownBlocker.SetActive(false);
                if (scenarioDropdown != null) scenarioDropdown.SetActive(false);
                if (profileDropdown != null) profileDropdown.SetActive(false);
                if (collectionDropdown != null) collectionDropdown.SetActive(false);
            }

            private static string CollectionNote(string preset)
            {
                switch (preset)
                {
                    case "Quick": return "Quick: frame times, CPU and memory, hitches, log errors. About 1% overhead.";
                    case "Standard": return "Standard: adds frame breakdown, hitch causes, memory trend, render, network and world counts.";
                    case "Full": return "Full: adds the mod patch list and a position timeline, sampled twice a second.";
                    case "Diagnose": return "<color=#F0B34A>Diagnose: ranks the time each mod's own code takes per frame (cost only, not time it saves). Probes add load; compare FPS only with Diagnose runs.</color>";
                    default: return "Custom: uses the switches under Collection in Settings.";
                }
            }

            // Writes the switches and sample rate, then selects the preset they match (or Custom).
            private void SetCollection(Collectors collectors, float rate)
            {
                bool save = owner.Config.SaveOnConfigSet;
                owner.Config.SaveOnConfigSet = false;
                try
                {
                    foreach (var toggle in owner.collectorToggles) toggle.Value.Value = (collectors & toggle.Key) != 0;
                    owner.sampleRate.Value = rate;
                    string match = CollectionPresets.Match(collectors, rate);
                    // Tool switches that differ from the matched preset's tools keep the selection Custom.
                    if (match != CollectionPresets.Custom && VpmApi.Tools.Any(t => owner.toolSwitches.ContainsKey(t.Id) && owner.toolSwitches[t.Id].Value != owner.ToolSelected(t, match)))
                        match = CollectionPresets.Custom;
                    owner.collectionPreset.Value = match;
                }
                finally
                {
                    owner.Config.SaveOnConfigSet = save;
                    owner.Config.Save();
                }
                Refresh(true);
            }

            // Settings in the style of the BepInEx configuration manager: every entry, grouped by section,
            // in a scrolling list with an editor for its type and a reset to the default.
            private static readonly string[] SettingSections = { "Benchmark", "Collection", "Tools", "Overlay", "Controls", "Storage" };
            private const float SettingRowHeight = 42f, SettingHeaderHeight = 40f, SettingBoxWidth = 820f;
            private readonly System.Collections.Generic.Dictionary<ConfigEntryBase, SettingScale> settingScales = new System.Collections.Generic.Dictionary<ConfigEntryBase, SettingScale>();

            private void BuildSettings()
            {
                // The boxes are as wide as the rows plus the scrollbar, with the same margin each side.
                AddInset(new Vector2(0, 44), new Vector2(SettingBoxWidth, 364));
                AddInset(new Vector2(0, -167), new Vector2(SettingBoxWidth, 50));
                settingsScroll = CreateScrollList(new Vector2(0, 44), new Vector2(SettingBoxWidth - 16, 352), out settingsContent);
                settingsGroup = settingsContent.gameObject.AddComponent<CanvasGroup>();
                settingsHelpText = AddText("", new Vector2(0, -166), new Vector2(SettingBoxWidth - 30, 48), 15, TextAlignmentOptions.Center, false);
                settingsHelpText.color = new Color(0.9f, 0.85f, 0.75f);
                const float third = (SettingBoxWidth - 28) / 3;
                dataButtons.Add(AddButton("OPEN RESULTS FOLDER", new Vector2(-third - 14, -218), new Vector2(third, 44), owner.OpenResultsFolder));
                dataButtons.Add(AddButton("RESET ALL SETTINGS", new Vector2(0, -218), new Vector2(third, 44), owner.OpenResetSettings));
                dataButtons.Add(AddButton("CLEAR SAVED RUNS", new Vector2(third + 14, -218), new Vector2(third, 44), owner.OpenCleanupMenu));

                var entries = owner.Config.Keys.Select(k => owner.Config[k])
                    .ToList();
                var sections = entries.Select(e => e.Definition.Section).Distinct()
                    .OrderBy(name => { int i = Array.IndexOf(SettingSections, name); return i < 0 ? SettingSections.Length : i; })
                    .ThenBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
                float height = sections.Count * SettingHeaderHeight + entries.Count * SettingRowHeight + 8;
                settingsContent.sizeDelta = new Vector2(settingsContent.sizeDelta.x, height);
                Transform prior = currentParent;
                currentParent = settingsContent;
                float top = 0;
                foreach (string section in sections)
                {
                    AddSectionBar(section, height / 2 - top - SettingHeaderHeight / 2);
                    top += SettingHeaderHeight;
                    int row = 0;
                    foreach (ConfigEntryBase entry in entries.Where(e => e.Definition.Section == section))
                    {
                        BuildSettingRow(entry, height / 2 - top - SettingRowHeight / 2, row++ % 2 == 0);
                        top += SettingRowHeight;
                    }
                }
                currentParent = prior;
                ShowSettingHelp(null);
            }

            // A banded bar per section, as in the configuration manager, with an orange rule under it.
            // centerY is the bar slot's centre in the current parent; width matches the rows.
            private TMP_Text AddSectionBar(string title, float centerY, float width = 780)
            {
                AddFill(new Vector2(0, centerY + 1), new Vector2(width, SettingHeaderHeight - 8), new Color(0.27f, 0.18f, 0.1f, 0.95f));
                AddFill(new Vector2(0, centerY - SettingHeaderHeight / 2 + 4), new Vector2(width, 2), new Color(1f, 0.66f, 0.26f, 0.7f));
                TMP_Text header = AddText(title.ToUpperInvariant(), new Vector2(0, centerY + 1), new Vector2(width - 20, SettingHeaderHeight - 8), 19, TextAlignmentOptions.Center, true);
                header.color = new Color(1f, 0.8f, 0.45f);
                return header;
            }

            private ScrollRect CreateScrollList(Vector2 position, Vector2 size, out RectTransform content)
            {
                GameObject root = new GameObject("VPM Settings List", typeof(RectTransform), typeof(Image), typeof(NotchScrollRect));
                root.transform.SetParent(currentParent, false);
                RectTransform rect = root.GetComponent<RectTransform>();
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = position;
                rect.sizeDelta = size;
                // Invisible, but catches the wheel and drags between rows.
                root.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0f);

                GameObject viewport = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D));
                viewport.transform.SetParent(root.transform, false);
                RectTransform viewRect = viewport.GetComponent<RectTransform>();
                viewRect.anchorMin = Vector2.zero;
                viewRect.anchorMax = Vector2.one;
                viewRect.offsetMin = Vector2.zero;
                viewRect.offsetMax = new Vector2(-22, 0);

                GameObject contentObject = new GameObject("Content", typeof(RectTransform));
                contentObject.transform.SetParent(viewport.transform, false);
                content = contentObject.GetComponent<RectTransform>();
                content.anchorMin = content.anchorMax = new Vector2(0.5f, 1f);
                content.pivot = new Vector2(0.5f, 1f);
                content.anchoredPosition = Vector2.zero;
                content.sizeDelta = new Vector2(size.x - 22, size.y);

                GameObject bar = new GameObject("Scrollbar", typeof(RectTransform), typeof(Image), typeof(Scrollbar));
                bar.transform.SetParent(root.transform, false);
                RectTransform barRect = bar.GetComponent<RectTransform>();
                barRect.anchorMin = new Vector2(1f, 0f);
                barRect.anchorMax = Vector2.one;
                barRect.pivot = new Vector2(1f, 0.5f);
                barRect.offsetMin = new Vector2(-10, 4);
                barRect.offsetMax = new Vector2(0, -4);
                bar.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.35f);
                GameObject area = new GameObject("Sliding Area", typeof(RectTransform));
                area.transform.SetParent(bar.transform, false);
                RectTransform areaRect = area.GetComponent<RectTransform>();
                areaRect.anchorMin = Vector2.zero;
                areaRect.anchorMax = Vector2.one;
                areaRect.offsetMin = areaRect.offsetMax = Vector2.zero;
                GameObject handle = new GameObject("Handle", typeof(RectTransform), typeof(Image));
                handle.transform.SetParent(area.transform, false);
                RectTransform handleRect = handle.GetComponent<RectTransform>();
                handleRect.offsetMin = handleRect.offsetMax = Vector2.zero;
                Image handleImage = handle.GetComponent<Image>();
                handleImage.color = new Color(0.86f, 0.62f, 0.3f, 0.85f);
                Scrollbar scrollbar = bar.GetComponent<Scrollbar>();
                scrollbar.handleRect = handleRect;
                scrollbar.targetGraphic = handleImage;
                scrollbar.direction = Scrollbar.Direction.BottomToTop;
                scrollbar.navigation = new Navigation { mode = Navigation.Mode.None };

                ScrollRect scroll = root.GetComponent<ScrollRect>();
                scroll.viewport = viewRect;
                scroll.content = content;
                scroll.horizontal = false;
                scroll.vertical = true;
                scroll.movementType = ScrollRect.MovementType.Clamped;
                scroll.inertia = false;
                scroll.scrollSensitivity = 70f;
                scroll.verticalScrollbar = scrollbar;
                scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;
                return scroll;
            }

            private void BuildSettingRow(ConfigEntryBase entry, float y, bool shaded)
            {
                GameObject row = new GameObject("VPM Setting " + entry.Definition.Key, typeof(RectTransform), typeof(Image));
                row.transform.SetParent(currentParent, false);
                RectTransform rect = row.GetComponent<RectTransform>();
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = new Vector2(0, y);
                rect.sizeDelta = new Vector2(780, SettingRowHeight - 4);
                row.GetComponent<Image>().color = new Color(0f, 0f, 0f, shaded ? 0.4f : 0.22f);
                row.AddComponent<SettingHover>().Enter = () => ShowSettingHelp(entry);
                Transform prior = currentParent;
                currentParent = row.transform;
                TMP_Text name = AddText(SettingName(entry), new Vector2(-232, 0), new Vector2(296, SettingRowHeight - 4), 17, TextAlignmentOptions.MidlineLeft, false);
                name.textWrappingMode = TextWrappingModes.NoWrap;
                name.overflowMode = TextOverflowModes.Ellipsis;
                // Editor column from x -70 to 290; reset from 302 to 380.
                const float editorX = 110, editorWidth = 360, height = 32;
                const float leftX = editorX - editorWidth / 2;
                Type type = entry.SettingType;
                AcceptableValueBase acceptable = entry.Description == null ? null : entry.Description.AcceptableValues;
                if (type == typeof(bool))
                {
                    AddCheckbox(new Vector2(editorX, 0), new Vector2(editorWidth, height), entry);
                }
                else if (type == typeof(KeyboardShortcut))
                {
                    Button bind = null;
                    bind = AddButton("", new Vector2(leftX + 130, 0), new Vector2(260, height), () => StartKeyCapture((ConfigEntry<KeyboardShortcut>)entry, bind));
                    TMP_Text label = bind.GetComponentInChildren<TMP_Text>(true);
                    settingsRefreshers.Add(() => { if (capturingKey != entry) SetText(label, KeyName((KeyboardShortcut)entry.BoxedValue)); });
                    AddButton("CLEAR", new Vector2(leftX + 314, 0), new Vector2(92, height), () => { StopKeyCapture(); ApplySetting(entry, KeyboardShortcut.Empty); });
                }
                else if (acceptable != null && acceptable.GetType().IsGenericType && acceptable.GetType().GetGenericTypeDefinition() == typeof(AcceptableValueList<>))
                {
                    object[] values = ((System.Collections.IEnumerable)acceptable.GetType().GetProperty("AcceptableValues").GetValue(acceptable, null)).Cast<object>().ToArray();
                    AddButton("<", new Vector2(leftX + 20, 0), new Vector2(40, height), () => ApplySetting(entry, Step(values, entry.BoxedValue, -1)));
                    TMP_Text label = AddText("", new Vector2(editorX, 0), new Vector2(editorWidth - 90, height), 17, TextAlignmentOptions.Center, false);
                    AddButton(">", new Vector2(leftX + editorWidth - 20, 0), new Vector2(40, height), () => ApplySetting(entry, Step(values, entry.BoxedValue, 1)));
                    settingsRefreshers.Add(() => SetText(label, Convert.ToString(entry.BoxedValue, CultureInfo.InvariantCulture)));
                }
                else
                {
                    bool ranged = acceptable != null && acceptable.GetType().IsGenericType && acceptable.GetType().GetGenericTypeDefinition() == typeof(AcceptableValueRange<>)
                        && (type == typeof(int) || type == typeof(float) || type == typeof(double));
                    float fieldWidth = ranged ? 92 : editorWidth;
                    float fieldX = ranged ? leftX + editorWidth - fieldWidth / 2 : editorX;
                    TMP_InputField field = CreateInputField(new Vector2(fieldX, 0), new Vector2(fieldWidth, height), "", 17, 0, true);
                    if (ranged) field.textComponent.alignment = TextAlignmentOptions.Center;
                    SettingScale scale = null;
                    SliderRelease slide = null;
                    field.onEndEdit.AddListener(text => { if (scale != null) ApplyScaledText(entry, scale, text); else ApplySettingText(entry, text); });
                    settingsRefreshers.Add(() => { if (field.isFocused || (slide != null && slide.Held)) return; field.SetTextWithoutNotify(SettingText(entry, scale)); });
                    if (ranged)
                    {
                        double min = Convert.ToDouble(acceptable.GetType().GetProperty("MinValue").GetValue(acceptable, null), CultureInfo.InvariantCulture);
                        double max = Convert.ToDouble(acceptable.GetType().GetProperty("MaxValue").GetValue(acceptable, null), CultureInfo.InvariantCulture);
                        scale = ScaleFor(entry, min, max);
                        settingScales[entry] = scale;
                        // Minus, slider and plus step through the setting's list of values; the box takes any value in range.
                        float fieldLeft = fieldX - fieldWidth / 2;
                        AddButton("-", new Vector2(leftX + 17, 0), new Vector2(34, height), () => NudgeSetting(entry, scale, -1));
                        AddButton("+", new Vector2(fieldLeft - 23, 0), new Vector2(34, height), () => NudgeSetting(entry, scale, 1));
                        float sliderLeft = leftX + 40, sliderRight = fieldLeft - 46;
                        slide = AddSlider(new Vector2((sliderLeft + sliderRight) / 2, 0), new Vector2(sliderRight - sliderLeft, height), entry, field, scale);
                    }
                }
                Button reset = AddButton("RESET", new Vector2(341, 0), new Vector2(78, height - 2), () => ApplySetting(entry, entry.DefaultValue));
                TMP_Text resetLabel = reset.GetComponentInChildren<TMP_Text>(true);
                if (resetLabel != null) resetLabel.fontSize = 14;
                currentParent = prior;
            }

            private static string KeyName(KeyboardShortcut shortcut)
            {
                return shortcut.MainKey == KeyCode.None ? "NOT SET" : shortcut.ToString().ToUpperInvariant();
            }

            // A checkbox and its Enabled or Disabled label; the whole width toggles it.
            private void AddCheckbox(Vector2 position, Vector2 size, ConfigEntryBase entry)
            {
                Button button = AddButton("", position, size, () => ApplySetting(entry, !(bool)SettingValue(entry)));
                GameObject markObject;
                TMP_Text label = StyleCheckButton(button, out markObject);
                settingsRefreshers.Add(() =>
                {
                    bool on = (bool)SettingValue(entry);
                    if (markObject.activeSelf != on) markObject.SetActive(on);
                    SetText(label, on ? "Enabled" : "Disabled");
                });
            }

            // Turns a button into a checkbox with a left-aligned label: no button art, the box takes the focus rim.
            private TMP_Text StyleCheckButton(Button button, out GameObject markObject)
            {
                Image hit = button.GetComponent<Image>();
                hit.sprite = null;
                hit.color = new Color(0f, 0f, 0f, 0f);
                button.targetGraphic = CreateCheckVisual(button.transform, 15, 26, out markObject);
                TMP_Text label = button.GetComponentInChildren<TMP_Text>(true);
                DisableTemplateBehaviours(label.gameObject);
                label.alignment = TextAlignmentOptions.MidlineLeft;
                label.fontSize = 17;
                label.textWrappingMode = TextWrappingModes.NoWrap;
                label.rectTransform.offsetMin = new Vector2(40, 2);
                return label;
            }

            // A checkbox square at x from the parent's left edge, in Valheim's settings style when found; returns the box.
            private Image CreateCheckVisual(Transform parent, float x, float size, out GameObject markObject)
            {
                GameObject boxObject = new GameObject("Checkbox", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                boxObject.transform.SetParent(parent, false);
                RectTransform boxRect = boxObject.GetComponent<RectTransform>();
                boxRect.anchorMin = boxRect.anchorMax = new Vector2(0f, 0.5f);
                boxRect.anchoredPosition = new Vector2(x, 0);
                boxRect.sizeDelta = new Vector2(size, size);
                Image box = boxObject.GetComponent<Image>();
                if (controlStyle != null && controlStyle.ToggleBox != null) CopyImageStyle(box, controlStyle.ToggleBox);
                else
                {
                    box.color = new Color(0.06f, 0.04f, 0.03f, 0.95f);
                    Outline rim = boxObject.AddComponent<Outline>();
                    rim.effectColor = new Color(0.55f, 0.42f, 0.28f, 0.9f);
                    rim.effectDistance = new Vector2(1, -1);
                }
                box.raycastTarget = false;
                markObject = new GameObject("Checkmark", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                markObject.transform.SetParent(boxObject.transform, false);
                RectTransform markRect = markObject.GetComponent<RectTransform>();
                markRect.anchorMin = Vector2.zero;
                markRect.anchorMax = Vector2.one;
                Image mark = markObject.GetComponent<Image>();
                mark.raycastTarget = false;
                if (controlStyle != null && controlStyle.ToggleMark != null)
                {
                    CopyImageStyle(mark, controlStyle.ToggleMark);
                    markRect.offsetMin = markRect.offsetMax = Vector2.zero;
                }
                else
                {
                    float inset = Mathf.Round(size * 0.2f);
                    mark.color = new Color(1f, 0.66f, 0.26f);
                    markRect.offsetMin = new Vector2(inset, inset);
                    markRect.offsetMax = new Vector2(-inset, -inset);
                }
                return box;
            }

            // A slider beside the value box, one notch per listed value. Dragging previews the value in the box; letting go saves it.
            private SliderRelease AddSlider(Vector2 position, Vector2 size, ConfigEntryBase entry, TMP_InputField field, SettingScale scale)
            {
                GameObject root = new GameObject("VPM Slider", typeof(RectTransform));
                root.SetActive(false);
                root.transform.SetParent(currentParent, false);
                RectTransform rect = root.GetComponent<RectTransform>();
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = position;
                rect.sizeDelta = size;
                NativeControlStyle style = controlStyle;
                Image back = CreateChildImage(root.transform, "Background", style == null ? null : style.SliderBack, new Color(0.06f, 0.04f, 0.03f, 0.95f));
                StretchVertically(back.rectTransform, 0f, 10f);
                RectTransform fillArea = CreateChildRect(root.transform, "Fill Area");
                StretchVertically(fillArea, 0f, 10f);
                Image fill = CreateChildImage(fillArea, "Fill", style == null ? null : style.SliderFill, new Color(1f, 0.66f, 0.26f, 0.9f));
                fill.rectTransform.offsetMin = fill.rectTransform.offsetMax = Vector2.zero;
                RectTransform handleArea = CreateChildRect(root.transform, "Handle Slide Area");
                handleArea.anchorMin = Vector2.zero;
                handleArea.anchorMax = Vector2.one;
                handleArea.offsetMin = new Vector2(8, 0);
                handleArea.offsetMax = new Vector2(-8, 0);
                Image handle = CreateChildImage(handleArea, "Handle", style == null ? null : style.SliderHandle, new Color(0.84f, 0.68f, 0.46f, 1f));
                handle.raycastTarget = true;
                handle.rectTransform.sizeDelta = new Vector2(16, 0);
                handle.rectTransform.offsetMin = new Vector2(handle.rectTransform.offsetMin.x, 4);
                handle.rectTransform.offsetMax = new Vector2(handle.rectTransform.offsetMax.x, -4);
                back.raycastTarget = true;
                Slider slider = root.AddComponent<Slider>();
                slider.fillRect = fill.rectTransform;
                slider.handleRect = handle.rectTransform;
                slider.targetGraphic = handle;
                slider.direction = Slider.Direction.LeftToRight;
                slider.minValue = 0;
                slider.maxValue = Math.Max(1, scale.Values.Length - 1);
                slider.wholeNumbers = true;
                slider.navigation = new Navigation { mode = Navigation.Mode.None };
                SliderRelease release = root.AddComponent<SliderRelease>();
                int shown = 0;
                Func<int> notch = () => Mathf.Clamp(Mathf.RoundToInt(slider.value), 0, scale.Values.Length - 1);
                slider.onValueChanged.AddListener(_ => { if (release.Held) field.SetTextWithoutNotify(scale.Format(scale.Values[notch()])); });
                // A press and release without moving keeps a typed value that sits between notches.
                release.Released = () => { if (notch() != shown) ApplyScaled(entry, scale, scale.Values[notch()]); else RefreshSettings(); };
                settingsRefreshers.Add(() =>
                {
                    if (release.Held) return;
                    shown = scale.Nearest(Convert.ToDouble(SettingValue(entry), CultureInfo.InvariantCulture));
                    slider.SetValueWithoutNotify(shown);
                });
                root.SetActive(true);
                return release;
            }

            private static RectTransform CreateChildRect(Transform parent, string name)
            {
                GameObject go = new GameObject(name, typeof(RectTransform));
                go.transform.SetParent(parent, false);
                RectTransform rect = go.GetComponent<RectTransform>();
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.one;
                rect.offsetMin = rect.offsetMax = Vector2.zero;
                return rect;
            }

            private static Image CreateChildImage(Transform parent, string name, Image source, Color fallback)
            {
                GameObject go = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                go.transform.SetParent(parent, false);
                RectTransform rect = go.GetComponent<RectTransform>();
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.one;
                rect.offsetMin = rect.offsetMax = Vector2.zero;
                Image image = go.GetComponent<Image>();
                if (source != null) CopyImageStyle(image, source);
                else image.color = fallback;
                image.raycastTarget = false;
                return image;
            }

            private static void StretchVertically(RectTransform rect, float x, float inset)
            {
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.one;
                rect.offsetMin = new Vector2(x, inset);
                rect.offsetMax = new Vector2(-x, -inset);
            }

            // A flat block of colour, such as a rule or a header band.
            private Image AddFill(Vector2 position, Vector2 size, Color color)
            {
                GameObject go = new GameObject("VPM Fill", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                go.transform.SetParent(currentParent == null ? panel.transform : currentParent, false);
                RectTransform rect = go.GetComponent<RectTransform>();
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = position;
                rect.sizeDelta = size;
                Image image = go.GetComponent<Image>();
                image.color = color;
                image.raycastTarget = false;
                return image;
            }

            // A dark recessed panel, as in the crafting window, behind everything else on its page.
            private Image AddInset(Vector2 position, Vector2 size)
            {
                Image image = AddFill(position, size, new Color(0.07f, 0.046f, 0.029f, 0.54f));
                image.gameObject.name = "VPM Inset";
                image.transform.SetAsFirstSibling();
                Outline rim = image.gameObject.AddComponent<Outline>();
                rim.effectColor = new Color(0f, 0f, 0f, 0.55f);
                rim.effectDistance = new Vector2(2, -2);
                return image;
            }

            private sealed class NativeControlStyle
            {
                internal Image ToggleBox, ToggleMark, SliderBack, SliderFill, SliderHandle;
            }

            // Valheim's own settings checkbox and slider sprites, when loaded; the fallbacks are flat colours.
            private NativeControlStyle FindNativeControlStyle()
            {
                try
                {
                    NativeControlStyle style = new NativeControlStyle();
                    int bestToggle = -1, bestSlider = -1;
                    foreach (Toggle toggle in Resources.FindObjectsOfTypeAll<Toggle>())
                    {
                        if (toggle == null || InsideDropdown(toggle.transform)) continue;
                        Image box = toggle.targetGraphic as Image, mark = toggle.graphic as Image;
                        if (box == null || mark == null || box == mark || box.sprite == null || mark.sprite == null) continue;
                        int score = toggle.transform.root.name.IndexOf("setting", StringComparison.OrdinalIgnoreCase) >= 0 ? 2 : 0;
                        if (score > bestToggle) { bestToggle = score; style.ToggleBox = box; style.ToggleMark = mark; }
                    }
                    foreach (Slider slider in Resources.FindObjectsOfTypeAll<Slider>())
                    {
                        if (slider == null || slider.fillRect == null || slider.handleRect == null) continue;
                        Image fill = slider.fillRect.GetComponent<Image>(), handle = slider.handleRect.GetComponent<Image>();
                        if (fill == null || handle == null || handle.sprite == null || fill.sprite == null) continue;
                        // A handle borrowed from a checkbox (checkbox_marker) draws as a thin orange sliver that reads as a warning mark.
                        if (LooksLikeIcon(handle.sprite.name) || handle.sprite.name.IndexOf("checkbox", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        Image back = slider.GetComponentsInChildren<Image>(true).FirstOrDefault(i => i != fill && i != handle && i.sprite != null && !LooksLikeIcon(i.name) && !LooksLikeIcon(i.sprite.name));
                        if (back == null) continue;
                        int score = slider.transform.root.name.IndexOf("setting", StringComparison.OrdinalIgnoreCase) >= 0 ? 2 : 0;
                        if (score > bestSlider) { bestSlider = score; style.SliderBack = back; style.SliderFill = fill; style.SliderHandle = handle; }
                    }
                    string chosen = "VPM settings controls: checkbox " + (style.ToggleBox == null ? "fallback" : SpriteName(style.ToggleBox) + "/" + SpriteName(style.ToggleMark))
                        + ", slider back/fill/handle " + (style.SliderHandle == null ? "fallback" : SpriteName(style.SliderBack) + "/" + SpriteName(style.SliderFill) + "/" + SpriteName(style.SliderHandle)) + ".";
                    owner.Logger.LogInfo(chosen);
                    // Also to the Unity log: the plugin logger's lines have not been reaching LogOutput.log.
                    UnityEngine.Debug.Log("[VPM] " + chosen);
                    return style;
                }
                catch (Exception ex)
                {
                    owner.Logger.LogWarning("VPM settings controls: native lookup failed, using fallback: " + ex.Message);
                    return null;
                }
            }

            // A slider's children can include a marker image, which must not be taken for its background bar.
            private static bool LooksLikeIcon(string name)
            {
                return new[] { "warning", "icon", "exclamation", "alert", "!" }.Any(word => name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            private static bool InsideDropdown(Transform t)
            {
                for (; t != null; t = t.parent) if (t.GetComponent<TMP_Dropdown>() != null || t.GetComponent<Dropdown>() != null) return true;
                return false;
            }

            // Collection switches and the sample rate show what the selected preset records, as the run will use.
            private object SettingValue(ConfigEntryBase entry)
            {
                if (entry == owner.sampleRate) return settingsRate;
                foreach (var toggle in owner.collectorToggles) if (toggle.Value == entry) return (settingsCollectors & toggle.Key) != 0;
                foreach (var tool in owner.toolSwitches)
                {
                    if (tool.Value != entry) continue;
                    VpmTool registered = VpmApi.Tools.FirstOrDefault(t => string.Equals(t.Id, tool.Key, StringComparison.OrdinalIgnoreCase));
                    return registered == null ? entry.BoxedValue : owner.ToolSelected(registered, settingsPreset);
                }
                return entry.BoxedValue;
            }

            private string SettingName(ConfigEntryBase entry)
            {
                foreach (var toggle in owner.collectorToggles) if (toggle.Value == entry) return CollectionPresets.Label(toggle.Key);
                VpmTool tool = entry.Definition.Section == "Tools" ? VpmApi.Tools.FirstOrDefault(t => string.Equals(t.Id, entry.Definition.Key, StringComparison.OrdinalIgnoreCase)) : null;
                if (tool != null) return tool.Label;
                string key = entry.Definition.Key;
                if (entry.Definition.Section == "Benchmark")
                {
                    // Key names stay as they are so saved configs keep working; these read better in the list.
                    if (key == "Name") return "Scenario";
                    if (key == "Scenarios") return "Available Scenarios";
                    if (key == "Profiles") return "Available Profiles";
                }
                // Units show in the values instead.
                if (entry == owner.hitchThreshold) return "Hitch Threshold";
                if (entry == owner.sampleRate) return "Sample Rate";
                if (entry == owner.seconds) return "Duration";
                if (entry == owner.warmup) return "Warm-up";
                var name = new System.Text.StringBuilder();
                for (int i = 0; i < key.Length; i++)
                {
                    if (i > 0 && char.IsUpper(key[i]) && (char.IsLower(key[i - 1]) || (i + 1 < key.Length && char.IsLower(key[i + 1])))) name.Append(' ');
                    name.Append(key[i]);
                }
                return name.ToString();
            }

            private void ShowSettingHelp(ConfigEntryBase entry)
            {
                if (settingsHelpText == null) return;
                if (capturingKey != null) { SetText(settingsHelpText, "Press the new key, with Shift, Ctrl or Alt if wanted. Escape cancels."); return; }
                if (entry == null) { SetText(settingsHelpText, "Point at a setting to see what it does. Changes save at once."); return; }
                string description = entry.Description == null ? "" : entry.Description.Description;
                SettingScale scale;
                string shownDefault = settingScales.TryGetValue(entry, out scale) ? scale.Format(Convert.ToDouble(entry.DefaultValue, CultureInfo.InvariantCulture))
                    : IsNameList(entry) ? "Default" : FormatSetting(entry.DefaultValue);
                SetText(settingsHelpText, "<b>" + SettingName(entry) + "</b>  " + description + "  Default: " + shownDefault + ".");
            }

            private static string FormatSetting(object value)
            {
                if (value is float) return ((float)value).ToString("0.###", CultureInfo.InvariantCulture);
                if (value is double) return ((double)value).ToString("0.###", CultureInfo.InvariantCulture);
                if (value is bool) return (bool)value ? "Enabled" : "Disabled";
                if (value is string) return (string)value == "" ? "blank" : (string)value;
                return value == null ? "" : TomlTypeConverter.ConvertToString(value, value.GetType());
            }

            private static object Step(object[] values, object current, int direction)
            {
                int index = Array.FindIndex(values, v => Equals(v, current));
                return values[((index < 0 ? 0 : index + direction) % values.Length + values.Length) % values.Length];
            }

            // The listed values a ranged setting steps through, and how its value reads and is typed.
            private sealed class SettingScale
            {
                internal double Min, Max;
                internal double[] Values;
                internal Func<double, string> Format;
                internal Func<string, double?> Parse;
                internal Func<double, double> Rank = v => v;

                internal static bool Same(double a, double b) { return Math.Abs(a - b) <= 0.005 * Math.Max(1, Math.Abs(b)); }

                internal int Nearest(double value)
                {
                    int exact = Array.FindIndex(Values, v => Same(v, value));
                    if (exact >= 0) return exact;
                    double rank = Rank(value);
                    int best = 0;
                    for (int i = 1; i < Values.Length; i++) if (Math.Abs(Rank(Values[i]) - rank) < Math.Abs(Rank(Values[best]) - rank)) best = i;
                    return best;
                }
            }

            private static double? ReadNumber(string text)
            {
                var match = System.Text.RegularExpressions.Regex.Match(text ?? "", @"-?\d+(\.\d+)?");
                double value;
                return match.Success && double.TryParse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : (double?)null;
            }

            private static string Number(double value, string format) { return value.ToString(format, CultureInfo.InvariantCulture); }

            private SettingScale ScaleFor(ConfigEntryBase entry, double min, double max)
            {
                Type type = entry.SettingType;
                SettingScale scale = new SettingScale { Min = min, Max = max, Parse = ReadNumber };
                scale.Format = v => FormatSetting(Convert.ChangeType(v, type, CultureInfo.InvariantCulture));
                if (entry == owner.hitchThreshold)
                {
                    // Shown and typed as the framerate the threshold stands for; saved in milliseconds.
                    scale.Values = new double[] { 5, 10, 15, 20, 24, 30, 40, 45, 50, 60, 75, 90, 120 }.Select(fps => 1000 / fps).ToArray();
                    scale.Format = ms => Number(1000 / ms, "0.#") + " FPS";
                    scale.Parse = text => { double? fps = ReadNumber(text); return fps > 0 ? 1000 / fps : null; };
                    scale.Rank = ms => -ms;
                }
                else if (entry == owner.keepRuns)
                {
                    // 0 keeps every run, so it sits past the largest count.
                    scale.Values = new double[] { 5, 10, 20, 30, 50, 75, 100, 150, 200, 300, 500, 750, 1000, 0 };
                    scale.Format = v => v <= 0 ? "All" : Number(v, "0");
                    scale.Parse = text => text.Trim().Equals("all", StringComparison.OrdinalIgnoreCase) ? 0 : ReadNumber(text);
                    scale.Rank = v => v <= 0 ? double.MaxValue : v;
                }
                else if (entry == owner.seconds || entry == owner.warmup)
                {
                    scale.Values = entry == owner.seconds
                        ? new double[] { 10, 15, 20, 30, 45, 60, 90, 120, 180, 240, 300, 450, 600, 900, 1200, 1800 }
                        : new double[] { 1, 2, 3, 5, 8, 10, 15, 20, 30, 45, 60 };
                    scale.Format = s => s < 120 ? Number(s, "0.#") + " s" : Number(s / 60, "0.#") + " min";
                    scale.Parse = text => { double? n = ReadNumber(text); return n.HasValue && text.IndexOf('m') >= 0 ? n * 60 : n; };
                }
                else if (entry == owner.lockedHour)
                {
                    scale.Values = Enumerable.Range(0, 25).Select(h => (double)h).ToArray();
                    scale.Format = h => { int minutes = (int)Math.Round(h * 60); return Number(minutes / 60, "00") + ":" + Number(minutes % 60, "00"); };
                    scale.Parse = text =>
                    {
                        string[] parts = text.Split(':');
                        double? hours = ReadNumber(parts[0]);
                        double? minutes = parts.Length > 1 ? ReadNumber(parts[1]) : 0;
                        return hours.HasValue && minutes.HasValue ? hours + minutes / 60 : null;
                    };
                }
                else if (entry == owner.lockedWindIntensity)
                    scale.Values = new[] { 0.05 }.Concat(Enumerable.Range(1, 10).Select(i => i / 10.0)).ToArray();
                else if (entry == owner.sampleRate)
                {
                    scale.Values = new double[] { 0.5, 1, 2, 3, 4, 5, 10 };
                    scale.Format = hz => Number(hz, "0.#") + " Hz";
                }
                if (scale.Values == null)
                {
                    double step = type == typeof(int) ? 1 : max - min <= 2 ? 0.05 : max - min <= 30 ? 0.5 : max - min <= 300 ? 1 : 5;
                    while ((max - min) / step > 200) step *= 2;
                    var values = new System.Collections.Generic.List<double>();
                    for (double v = min; v < max - step / 2; v += step) values.Add(Math.Round(v / step) * step);
                    values.Add(max);
                    scale.Values = values.ToArray();
                }
                scale.Values = scale.Values.Where(v => v >= min - 1e-9 && v <= max + 1e-9).ToArray();
                return scale;
            }

            // One listed value up or down from the current one; a typed value between notches goes to the next listed one.
            private void NudgeSetting(ConfigEntryBase entry, SettingScale scale, int direction)
            {
                double current = Convert.ToDouble(SettingValue(entry), CultureInfo.InvariantCulture);
                int index = Array.FindIndex(scale.Values, v => SettingScale.Same(v, current));
                double rank = scale.Rank(current);
                if (index >= 0) index += direction;
                else index = direction > 0 ? Array.FindIndex(scale.Values, v => scale.Rank(v) > rank) : Array.FindLastIndex(scale.Values, v => scale.Rank(v) < rank);
                if (index < 0 || index >= scale.Values.Length) return;
                ApplyScaled(entry, scale, scale.Values[index]);
            }

            private void ApplyScaled(ConfigEntryBase entry, SettingScale scale, double value)
            {
                value = Math.Max(scale.Min, Math.Min(scale.Max, value));
                object boxed = entry.SettingType == typeof(int) ? (object)(int)Math.Round(value) : Convert.ChangeType(value, entry.SettingType, CultureInfo.InvariantCulture);
                if (!Equals(boxed, SettingValue(entry))) ApplySetting(entry, boxed);
                else RefreshSettings();
            }

            private void ApplyScaledText(ConfigEntryBase entry, SettingScale scale, string text)
            {
                double? value = scale.Parse(text ?? "");
                if (!value.HasValue)
                {
                    SetText(settingsHelpText, "<color=#F07A5A>\"" + text + "\" is not a valid value for " + SettingName(entry) + ". Kept the old value.</color>");
                    RefreshSettings();
                    return;
                }
                ApplyScaled(entry, scale, value.Value);
            }

            private bool IsNameList(ConfigEntryBase entry) { return entry == owner.addedScenarios || entry == owner.addedProfiles; }

            // The text a setting's box shows: its scale's wording, or the name lists with Default first.
            private string SettingText(ConfigEntryBase entry, SettingScale scale)
            {
                object value = SettingValue(entry);
                if (scale != null) return scale.Format(Convert.ToDouble(value, CultureInfo.InvariantCulture));
                if (IsNameList(entry)) return string.Join(", ", new[] { "Default" }.Concat(SplitNames((string)value)).ToArray());
                return value is string ? (string)value : FormatSetting(value);
            }

            private static System.Collections.Generic.IEnumerable<string> SplitNames(string names)
            {
                return (names ?? "").Split(',').Select(n => n.Trim()).Where(n => n.Length > 0 && !string.Equals(n, "Default", StringComparison.OrdinalIgnoreCase));
            }

            private void ApplySettingText(ConfigEntryBase entry, string text)
            {
                // Default is always offered, so it is not saved in the name lists.
                if (IsNameList(entry)) text = string.Join(",", SplitNames(text).ToArray());
                object value;
                try
                {
                    value = entry.SettingType == typeof(string) ? text.Trim() : TomlTypeConverter.ConvertToValue(text.Trim(), entry.SettingType);
                }
                catch (Exception)
                {
                    SetText(settingsHelpText, "<color=#F07A5A>\"" + text + "\" is not a valid value for " + SettingName(entry) + ". Kept the old value.</color>");
                    RefreshSettings();
                    return;
                }
                if (!Equals(value, SettingValue(entry))) ApplySetting(entry, value);
                else RefreshSettings();
            }

            private void ApplySetting(ConfigEntryBase entry, object value)
            {
                try
                {
                    if (!ApplyCollectionSetting(entry, value)) entry.BoxedValue = value;
                    // Scenario and profile names chosen here also feed the Benchmark tab's lists.
                    if (entry == owner.scenario || entry == owner.profile || entry == owner.addedScenarios || entry == owner.addedProfiles)
                    {
                        owner.ReloadMenuChoices();
                        scenarios = owner.MenuScenarioChoices;
                        profiles = owner.MenuProfileChoices;
                        BuildNameDropdown(true);
                        BuildNameDropdown(false);
                    }
                    ShowSettingHelp(entry);
                }
                catch (Exception ex)
                {
                    SetText(settingsHelpText, "<color=#F07A5A>Not saved: " + ex.Message + "</color>");
                }
                Refresh(true);
            }

            // A collection switch or the sample rate leaves the preset for Custom, starting from what it records.
            private bool ApplyCollectionSetting(ConfigEntryBase entry, object value)
            {
                Collectors changed = 0;
                foreach (var toggle in owner.collectorToggles) if (toggle.Value == entry) changed = toggle.Key;
                string toolId = owner.toolSwitches.Where(t => t.Value == entry).Select(t => t.Key).FirstOrDefault();
                if (changed == 0 && toolId == null && entry != owner.sampleRate) return false;
                string name; Collectors collectors; float rate;
                owner.ResolveCollection(out name, out collectors, out rate);
                StartCustomFrom(name);
                if (changed != 0) collectors = (bool)value ? collectors | changed : collectors & ~changed;
                else if (toolId != null) owner.SetToolSwitch(toolId, (bool)value);
                else rate = Convert.ToSingle(value, CultureInfo.InvariantCulture);
                SetCollection(collectors, rate);
                return true;
            }

            private void RefreshSettings()
            {
                if (settingsContent == null || !settingsContent.gameObject.activeInHierarchy) return;
                owner.ResolveCollection(out settingsPreset, out settingsCollectors, out settingsRate);
                foreach (Action refresh in settingsRefreshers) refresh();
            }

            private void StartKeyCapture(ConfigEntry<KeyboardShortcut> entry, Button button)
            {
                StopKeyCapture();
                capturingKey = entry;
                capturingKeyText = button.GetComponentInChildren<TMP_Text>(true);
                SetText(capturingKeyText, "PRESS A KEY");
                ShowSettingHelp(entry);
            }

            private void StopKeyCapture()
            {
                if (capturingKey == null) return;
                capturingKey = null;
                capturingKeyText = null;
                ShowSettingHelp(null);
                RefreshSettings();
            }

            private static readonly KeyCode[] ModifierKeys = { KeyCode.LeftShift, KeyCode.RightShift, KeyCode.LeftControl, KeyCode.RightControl, KeyCode.LeftAlt, KeyCode.RightAlt };
            private static KeyCode[] captureKeys;

            // The key pressed this frame (not a modifier or mouse button), or None.
            private static KeyCode PressedKey()
            {
                if (captureKeys == null)
                    captureKeys = ((KeyCode[])Enum.GetValues(typeof(KeyCode)))
                        .Where(k => k != KeyCode.None && (k < KeyCode.Mouse0 || k > KeyCode.Mouse6) && k < KeyCode.JoystickButton0 && Array.IndexOf(ModifierKeys, k) < 0)
                        .Distinct().ToArray();
                foreach (KeyCode key in captureKeys) if (Input.GetKeyDown(key)) return key;
                return KeyCode.None;
            }

            // True while a key is being bound or a text field has focus; menu hotkeys stay quiet then.
            internal bool OwnsKeyboard { get { return capturingKey != null || TypingInField(); } }

            // True while a text field inside this menu has focus.
            internal bool TypingInVpmField
            {
                get
                {
                    if (panel == null || !TypingInField()) return false;
                    return EventSystem.current.currentSelectedGameObject.transform.IsChildOf(panel.transform);
                }
            }

            private static bool TypingInField()
            {
                EventSystem events = EventSystem.current;
                GameObject selected = events == null ? null : events.currentSelectedGameObject;
                TMP_InputField field = selected == null ? null : selected.GetComponent<TMP_InputField>();
                return field != null && field.isFocused;
            }

            // Keeps the keyboard-focused row inside the visible part of its scrolling list (Settings or Tools).
            private void ScrollIntoView(ScrollRect scroll, RectTransform item)
            {
                RectTransform content = scroll.content, viewport = scroll.viewport;
                float depth = -content.InverseTransformPoint(item.position).y;
                float view = viewport.rect.height, offset = content.anchoredPosition.y;
                float half = SettingRowHeight / 2;
                if (depth - half < offset) offset = depth - half;
                else if (depth + half > offset + view) offset = depth + half - view;
                offset = Mathf.Clamp(offset, 0, Mathf.Max(0, content.rect.height - view));
                content.anchoredPosition = new Vector2(content.anchoredPosition.x, offset);
            }

            private GameObject CreateGroup(Transform parent)
            {
                GameObject group = new GameObject("VPM Group", typeof(RectTransform));
                group.transform.SetParent(parent, false);
                RectTransform rect = group.GetComponent<RectTransform>();
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = Vector2.zero;
                rect.sizeDelta = new Vector2(850, 548);
                return group;
            }

            private void BuildHistory()
            {
                historyListView = CreateGroup(historyPage.transform);
                currentParent = historyListView.transform;
                historyListInset = AddInset(new Vector2(0, -18), new Vector2(836, 488));
                historyHintText = AddText("", new Vector2(0, 204), new Vector2(790, 26), 16, TextAlignmentOptions.Center, false);
                historyHintText.enableAutoSizing = true;
                historyHintText.fontSizeMin = 11;
                historyHintText.fontSizeMax = 16;
                for (int i = 0; i < HistoryRowsPerPage; i++)
                {
                    int row = i;
                    Button button = AddButton("", Vector2.zero, new Vector2(790, 40), () => OpenHistoryRow(row));
                    historyRowDetails[i] = StyleListEntry(button);
                    CreateRowCheck(button, null);
                    historyRows[i] = button;
                    dataButtons.Add(button);
                    historyBoxes[i] = AddRowBox(button, () => TickHistoryRow(row), out historyBoxMarks[i]);
                }
                historyPrev = AddButton("PREVIOUS", Vector2.zero, new Vector2(190, 40), () => TurnHistoryPage(-1));
                historyPageText = AddText("", Vector2.zero, new Vector2(300, 30), 16, TextAlignmentOptions.Center, false);
                historyNext = AddButton("NEXT", Vector2.zero, new Vector2(190, 40), () => TurnHistoryPage(1));
                historyClear = AddButton("CLEAR SELECTED", new Vector2(-293, -240), new Vector2(230, 34), ClearHistorySelection);
                for (int c = 0; c < HistoryColumnCount; c++) historyColumns[c] = BuildHistoryColumn(c);
                currentParent = historyPage.transform;
            }

            private sealed class HistoryColumn
            {
                internal RectTransform Root;
                internal TMP_Text Title, Subtitle, Big, BigLabel, Body, Flags, Verdict, BaselineTag;
                internal Button Close, Baseline, Folder;
                internal string Directory;
            }

            // One run column: its own dark panel with the run's name, numbers and actions.
            private HistoryColumn BuildHistoryColumn(int index)
            {
                HistoryColumn column = new HistoryColumn();
                Image inset = AddInset(Vector2.zero, new Vector2(578, 488));
                inset.transform.SetAsLastSibling();
                column.Root = inset.rectTransform;
                Transform prior = currentParent;
                currentParent = column.Root;
                column.Title = AddText("", Vector2.zero, Vector2.zero, 18, TextAlignmentOptions.Center, true);
                column.Title.color = new Color(1f, 0.66f, 0.26f);
                column.Title.textWrappingMode = TextWrappingModes.NoWrap;
                column.Title.overflowMode = TextOverflowModes.Ellipsis;
                column.Subtitle = AddText("", Vector2.zero, Vector2.zero, 14, TextAlignmentOptions.Center, false);
                column.Subtitle.color = new Color(0.72f, 0.68f, 0.61f);
                column.Subtitle.textWrappingMode = TextWrappingModes.NoWrap;
                column.Subtitle.overflowMode = TextOverflowModes.Ellipsis;
                column.Big = AddText("", Vector2.zero, Vector2.zero, 32, TextAlignmentOptions.Center, true);
                column.Big.color = new Color(1f, 0.8f, 0.43f);
                column.BigLabel = AddText("", Vector2.zero, Vector2.zero, 14, TextAlignmentOptions.Center, false);
                column.BigLabel.enableAutoSizing = true;
                column.BigLabel.fontSizeMin = 10;
                column.BigLabel.fontSizeMax = 14;
                column.Body = AddText("", Vector2.zero, Vector2.zero, 16, TextAlignmentOptions.TopLeft, false);
                column.Body.textWrappingMode = TextWrappingModes.NoWrap;
                column.Body.enableAutoSizing = true;
                column.Body.fontSizeMin = 10;
                column.Body.fontSizeMax = 16;
                column.Flags = AddText("", Vector2.zero, Vector2.zero, 13, TextAlignmentOptions.Center, false);
                column.Flags.enableAutoSizing = true;
                column.Flags.fontSizeMin = 9;
                column.Flags.fontSizeMax = 13;
                column.Verdict = AddText("", Vector2.zero, Vector2.zero, 14, TextAlignmentOptions.Center, false);
                column.Verdict.enableAutoSizing = true;
                column.Verdict.fontSizeMin = 10;
                column.Verdict.fontSizeMax = 14;
                column.BaselineTag = AddText("BASELINE", Vector2.zero, Vector2.zero, 15, TextAlignmentOptions.Center, true);
                column.BaselineTag.color = new Color(1f, 0.66f, 0.26f);
                column.Close = AddButton("×", Vector2.zero, new Vector2(32, 32), () => CloseHistoryColumn(index));
                column.Baseline = AddButton("MAKE BASELINE", Vector2.zero, new Vector2(200, 34), () => MakeHistoryBaseline(index));
                column.Folder = AddButton("OPEN FOLDER", Vector2.zero, new Vector2(200, 34), () => OpenHistoryColumnFolder(index));
                foreach (Button button in new[] { column.Baseline, column.Folder })
                {
                    TMP_Text label = button.GetComponentInChildren<TMP_Text>(true);
                    if (label != null) { label.enableAutoSizing = true; label.fontSizeMin = 11; label.fontSizeMax = 15; }
                }
                dataButtons.Add(column.Close);
                dataButtons.Add(column.Baseline);
                dataButtons.Add(column.Folder);
                currentParent = prior;
                column.Root.gameObject.SetActive(false);
                return column;
            }

            // A checkbox at the left of a list row that ticks the row without opening it.
            private Button AddRowBox(Button row, Action ticked, out GameObject mark)
            {
                GameObject go = new GameObject("VPM Row Box", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button));
                go.transform.SetParent(row.transform, false);
                RectTransform rect = go.GetComponent<RectTransform>();
                rect.anchorMin = rect.anchorMax = new Vector2(0f, 0.5f);
                rect.anchoredPosition = new Vector2(22, 0);
                rect.sizeDelta = new Vector2(36, 38);
                Image hit = go.GetComponent<Image>();
                hit.color = new Color(0f, 0f, 0f, 0f);
                Button box = go.GetComponent<Button>();
                box.targetGraphic = CreateCheckVisual(go.transform, 18, 22, out mark);
                ColorBlock colors = box.colors;
                colors.disabledColor = new Color(1f, 1f, 1f, 0.3f);
                box.colors = colors;
                box.navigation = new Navigation { mode = Navigation.Mode.None };
                box.onClick.AddListener(() => ticked());
                mark.SetActive(false);
                return box;
            }

            // Leaving a named preset: the tool switches start from that preset's tools.
            private void StartCustomFrom(string name)
            {
                if (name == CollectionPresets.Custom) return;
                bool save = owner.Config.SaveOnConfigSet;
                owner.Config.SaveOnConfigSet = false;
                try { foreach (VpmTool tool in VpmApi.Tools) owner.SetToolSwitch(tool.Id, owner.ToolSelected(tool, name)); }
                finally { owner.Config.SaveOnConfigSet = save; }
            }

            private void BuildTools()
            {
                // The list page has the Settings geometry: a box with the scrolling list, a help box and one row of buttons.
                toolListView = CreateGroup(toolsPage.transform);
                currentParent = toolListView.transform;
                AddInset(new Vector2(0, 44), new Vector2(SettingBoxWidth, 364));
                AddInset(new Vector2(0, -167), new Vector2(SettingBoxWidth, 50));
                toolsScroll = CreateScrollList(new Vector2(0, 44), new Vector2(SettingBoxWidth - 16, 352), out toolsContent);
                toolHelpText = AddText("", new Vector2(0, -166), new Vector2(SettingBoxWidth - 30, 48), 15, TextAlignmentOptions.Center, false);
                toolHelpText.color = new Color(0.9f, 0.85f, 0.75f);
                toolHintText = AddText("", new Vector2(0, -218), new Vector2(SettingBoxWidth - 20, 44), 14, TextAlignmentOptions.Center, false);
                toolRowsInsertAt = keyboardButtons.Count;
                RebuildToolRows();

                toolPageView = CreateGroup(toolsPage.transform);
                currentParent = toolPageView.transform;
                AddInset(new Vector2(0, 44), new Vector2(SettingBoxWidth, 364));
                AddInset(new Vector2(0, -167), new Vector2(SettingBoxWidth, 50));
                toolTitleText = AddText("", new Vector2(0, 200), new Vector2(SettingBoxWidth - 30, 28), 19, TextAlignmentOptions.Center, true);
                toolBodyText = AddText("", new Vector2(0, 28), new Vector2(780, 296), 16, TextAlignmentOptions.TopLeft, false);
                toolBodyText.richText = false; // tool text quotes mod and method names, which can hold < and >
                toolBodyText.enableAutoSizing = true;
                toolBodyText.fontSizeMin = 12;
                toolBodyText.fontSizeMax = 16;
                GameObject chart = new GameObject("VPM Tool Chart", typeof(RectTransform), typeof(RawImage));
                chart.transform.SetParent(currentParent, false);
                RectTransform chartRect = chart.GetComponent<RectTransform>();
                chartRect.anchorMin = chartRect.anchorMax = new Vector2(0.5f, 0.5f);
                chartRect.anchoredPosition = new Vector2(0, -60);
                chartRect.sizeDelta = new Vector2(760, 112);
                toolChart = chart.GetComponent<RawImage>();
                toolChart.raycastTarget = false;
                chart.SetActive(false);
                // The record checkbox sits in the lower box, where the list page shows its help.
                toolSwitch = AddButton("Record in benchmarks", new Vector2(0, -167), new Vector2(300, 36), () => ToggleToolRecording(openTool));
                StyleCheckButton(toolSwitch, out toolSwitchMark);
                dataButtons.Add(toolSwitch);
                toolNoteText = AddText("", new Vector2(0, -166), new Vector2(SettingBoxWidth - 30, 44), 15, TextAlignmentOptions.Center, false);
                toolNoteText.color = new Color(0.9f, 0.85f, 0.75f);
                for (int i = 0; i < toolActions.Length; i++)
                {
                    int index = i;
                    toolActions[i] = AddButton("", new Vector2(-181 + i * 170, -218), new Vector2(162, 42), () => RunToolAction(index));
                    TMP_Text actionLabelText = toolActions[i].GetComponentInChildren<TMP_Text>(true);
                    actionLabelText.enableAutoSizing = true;
                    actionLabelText.fontSizeMin = 11;
                    actionLabelText.fontSizeMax = 16;
                }
                toolBack = AddButton("BACK", new Vector2(-340, -218), new Vector2(140, 42), CloseToolPage);
                toolPageView.SetActive(false);
                currentParent = toolsPage.transform;
            }

            // Recording tools first, then the others, each under a section bar. Rebuilt when the set of tools changes.
            private void RebuildToolRows()
            {
                toolRowsKey = ToolsKey();
                foreach (Button old in toolRowButtons)
                {
                    keyboardButtons.Remove(old);
                    dataButtons.Remove(old);
                    if (old == focusedButton) focusedButton = null;
                }
                toolRowButtons.Clear();
                toolRowViews.Clear();
                for (int i = toolsContent.childCount - 1; i >= 0; i--)
                {
                    GameObject child = toolsContent.GetChild(i).gameObject;
                    child.SetActive(false);
                    UnityEngine.Object.Destroy(child);
                }
                var groups = new[]
                {
                    new { Title = "Recording tools", Tools = VpmApi.Tools.Where(t => t.HasCollector).ToList() },
                    new { Title = "Other tools", Tools = VpmApi.Tools.Where(t => !t.HasCollector).ToList() }
                };
                float height = 8;
                foreach (var group in groups) if (group.Tools.Count > 0) height += SettingHeaderHeight + group.Tools.Count * SettingRowHeight;
                toolsContent.sizeDelta = new Vector2(toolsContent.sizeDelta.x, height);
                toolsContent.anchoredPosition = Vector2.zero;
                int firstNew = keyboardButtons.Count;
                Transform prior = currentParent;
                currentParent = toolsContent;
                float top = 0;
                foreach (var group in groups)
                {
                    if (group.Tools.Count == 0) continue;
                    AddSectionBar(group.Title, height / 2 - top - SettingHeaderHeight / 2);
                    top += SettingHeaderHeight;
                    int row = 0;
                    foreach (VpmTool tool in group.Tools)
                    {
                        BuildToolRow(tool, height / 2 - top - SettingRowHeight / 2, row++ % 2 == 0);
                        top += SettingRowHeight;
                    }
                }
                currentParent = prior;
                // The new buttons were appended; move them to where the old ones were so keyboard order stays tab by tab.
                var added = keyboardButtons.GetRange(firstNew, keyboardButtons.Count - firstNew);
                keyboardButtons.RemoveRange(firstNew, added.Count);
                keyboardButtons.InsertRange(Math.Min(toolRowsInsertAt, keyboardButtons.Count), added);
                ShowToolHelp(null);
            }

            private static string ToolsKey()
            {
                return string.Join("|", VpmApi.Tools.Select(t => t.Id + (t.HasCollector ? "+" : "-")).ToArray());
            }

            private void BuildToolRow(VpmTool tool, float y, bool shaded)
            {
                GameObject row = new GameObject("VPM Tool " + tool.Id, typeof(RectTransform), typeof(Image));
                row.transform.SetParent(currentParent, false);
                RectTransform rect = row.GetComponent<RectTransform>();
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = new Vector2(0, y);
                rect.sizeDelta = new Vector2(780, SettingRowHeight - 4);
                row.GetComponent<Image>().color = new Color(0f, 0f, 0f, shaded ? 0.4f : 0.22f);
                row.AddComponent<SettingHover>().Enter = () => ShowToolHelp(tool);
                ToolRowView view = new ToolRowView { Tool = tool };
                const float height = 32;
                Transform prior = currentParent;
                currentParent = row.transform;
                TMP_Text name = AddText(tool.Label, new Vector2(-232, 0), new Vector2(296, SettingRowHeight - 4), 17, TextAlignmentOptions.MidlineLeft, false);
                name.textWrappingMode = TextWrappingModes.NoWrap;
                name.overflowMode = TextOverflowModes.Ellipsis;
                // State column from x -80 to 90, the record checkbox from 105 to 275, OPEN where Settings rows have RESET.
                view.State = AddText("", new Vector2(5, 0), new Vector2(170, SettingRowHeight - 4), 15, TextAlignmentOptions.Center, false);
                view.State.textWrappingMode = TextWrappingModes.NoWrap;
                view.State.overflowMode = TextOverflowModes.Ellipsis;
                view.State.color = new Color(0.85f, 0.8f, 0.7f);
                if (tool.HasCollector)
                {
                    view.Record = AddButton("Record", new Vector2(190, 0), new Vector2(170, height), () => ToggleToolRecording(tool));
                    StyleCheckButton(view.Record, out view.RecordMark);
                    view.RecordMark.SetActive(false);
                    toolRowButtons.Add(view.Record);
                    dataButtons.Add(view.Record);
                }
                view.Open = AddButton("OPEN", new Vector2(341, 0), new Vector2(78, height - 2), () => OpenTool(tool));
                TMP_Text openLabel = view.Open.GetComponentInChildren<TMP_Text>(true);
                if (openLabel != null) openLabel.fontSize = 14;
                toolRowButtons.Add(view.Open);
                toolRowViews.Add(view);
                currentParent = prior;
            }

            private void ShowToolHelp(VpmTool tool)
            {
                if (toolHelpText == null) return;
                if (tool == null) { SetText(toolHelpText, VpmApi.Tools.Count == 0 ? "No tools registered." : "Point at a tool to see what it does. OPEN shows its details and actions."); return; }
                string description;
                try { description = tool.Description ?? ""; }
                catch (Exception) { description = ""; }
                SetText(toolHelpText, "<b>" + tool.Label + "</b>  " + description);
            }

            internal void ShowTool(VpmTool tool)
            {
                SelectTab(ToolsTab);
                OpenTool(tool);
            }

            private void OpenTool(VpmTool tool)
            {
                if (tool == null) return;
                openTool = tool;
                toolListView.SetActive(false);
                toolPageView.SetActive(true);
                Refresh(true);
                SetKeyboardFocus(toolBack);
            }

            private void CloseToolPage()
            {
                VpmTool closed = openTool;
                ShowToolList();
                ToolRowView view = toolRowViews.FirstOrDefault(v => v.Tool == closed);
                if (view != null) SetKeyboardFocus(view.Open);
            }

            private void ShowToolList()
            {
                openTool = null;
                if (toolPageView != null) toolPageView.SetActive(false);
                if (toolListView != null) toolListView.SetActive(true);
                Refresh(true);
            }

            // The checkbox is the tool's Custom setting; ticking it selects Custom, starting from the current preset's tools.
            private void ToggleToolRecording(VpmTool tool)
            {
                if (tool == null) return;
                string name; Collectors collectors; float rate;
                owner.ResolveCollection(out name, out collectors, out rate);
                bool on = owner.ToolSelected(tool, name);
                StartCustomFrom(name);
                owner.SetToolSwitch(tool.Id, !on);
                SetCollection(collectors, rate);
            }

            private void RunToolAction(int index)
            {
                VpmAction action = OpenToolAction(index);
                if (action == null || !ActionEnabled(action)) return;
                try { action.Run(); }
                catch (Exception ex)
                {
                    owner.Logger.LogWarning("VPM tool " + openTool.Id + " action " + action.Label + " failed: " + ex);
                    owner.menuFeedback = action.Label + " failed. See the BepInEx log.";
                }
                Refresh(true);
            }

            private VpmAction OpenToolAction(int index)
            {
                if (openTool == null) return null;
                try
                {
                    System.Collections.Generic.IList<VpmAction> actions = openTool.Actions;
                    return actions != null && index < actions.Count ? actions[index] : null;
                }
                catch (Exception) { return null; }
            }

            private static bool ActionEnabled(VpmAction action)
            {
                try { return action.Enabled == null || action.Enabled(); }
                catch (Exception) { return false; }
            }

            private void RefreshTools(bool locked)
            {
                if (toolListView == null) return;
                string name; Collectors collectors; float rate;
                owner.ResolveCollection(out name, out collectors, out rate);
                if (toolListView.activeSelf)
                {
                    if (toolRowsKey != ToolsKey()) RebuildToolRows();
                    foreach (ToolRowView view in toolRowViews)
                    {
                        // A recording tool's checkbox says on or off; the text only adds what it is doing, or its error.
                        string state = ToolState(view.Tool, name);
                        SetText(view.State, view.Record != null && (state == "ON" || state == "OFF") ? "" : state);
                        view.State.color = state == "ERROR" ? new Color(0.88f, 0.44f, 0.35f) : new Color(0.85f, 0.8f, 0.7f);
                        if (view.Record == null) continue;
                        bool on = owner.ToolSelected(view.Tool, name);
                        if (view.RecordMark.activeSelf != on) view.RecordMark.SetActive(on);
                        view.Record.interactable = !locked;
                    }
                    SetText(toolHintText, VpmApi.Tools.Count == 0 ? "No tools registered."
                        : "Collection " + name + ": ticked tools record in the next benchmark. Ticking one switches the collection to Custom.");
                }
                if (openTool == null || !toolPageView.activeSelf) return;
                SetText(toolTitleText, openTool.Label.ToUpperInvariant() + "  ·  " + ToolState(openTool, name));
                string body;
                try { body = openTool.PageText() ?? ""; }
                catch (Exception ex) { body = "This tool's page failed: " + ex.Message; }
                Texture2D chartTexture = null;
                var charted = openTool as IToolPageChart;
                if (charted != null)
                {
                    try { chartTexture = charted.Chart; }
                    catch (Exception) { chartTexture = null; }
                }
                bool showChart = chartTexture != null;
                if (toolChart.gameObject.activeSelf != showChart) toolChart.gameObject.SetActive(showChart);
                if (showChart && toolChart.texture != chartTexture) toolChart.texture = chartTexture;
                RectTransform bodyRect = toolBodyText.rectTransform;
                Vector2 bodyPosition = showChart ? new Vector2(0, 92) : new Vector2(0, 28);
                Vector2 bodySize = showChart ? new Vector2(780, 170) : new Vector2(780, 296);
                if (bodyRect.anchoredPosition != bodyPosition) { bodyRect.anchoredPosition = bodyPosition; bodyRect.sizeDelta = bodySize; }
                SetText(toolBodyText, body);
                bool switchable = openTool.HasCollector;
                if (toolSwitch.gameObject.activeSelf != switchable) toolSwitch.gameObject.SetActive(switchable);
                if (toolNoteText.gameObject.activeSelf == switchable) toolNoteText.gameObject.SetActive(!switchable);
                SetText(toolNoteText, "This tool has nothing to record in benchmarks.");
                if (switchable)
                {
                    bool on = owner.ToolSelected(openTool, name);
                    if (toolSwitchMark.activeSelf != on) toolSwitchMark.SetActive(on);
                }
                for (int i = 0; i < toolActions.Length; i++)
                {
                    VpmAction action = OpenToolAction(i);
                    Button button = toolActions[i];
                    if (button.gameObject.activeSelf != (action != null)) button.gameObject.SetActive(action != null);
                    if (action == null) continue;
                    SetText(button.GetComponentInChildren<TMP_Text>(true), (action.Label ?? "").ToUpperInvariant());
                    button.interactable = ActionEnabled(action);
                }
            }

            private string ToolState(VpmTool tool, string preset)
            {
                if (owner.tickFailed.Contains(tool)) return "ERROR";
                string activity = SafeActivity(tool);
                if (activity != null) return activity.ToUpperInvariant();
                if (!tool.HasCollector) return "READY";
                return owner.ToolSelected(tool, preset) ? "ON" : "OFF";
            }

            private static string SafeActivity(VpmTool tool)
            {
                try { string a = tool.Activity; return string.IsNullOrEmpty(a) ? null : a; }
                catch { return null; }
            }

            private void LoadHistory()
            {
                historyLoadedFor = owner.latestSavedResultDirectory ?? "";
                try { historyRuns = RunStorage.ListRuns(OutputRoot); }
                catch (Exception ex)
                {
                    historyRuns = new System.Collections.Generic.List<SavedRun>();
                    owner.Logger.LogWarning("Could not list saved runs: " + ex.Message);
                }
                historySelection.RemoveAll(d => !historyRuns.Any(r => r.Directory == d));
                if (FindHistoryRun(historyOpen) == null) historyOpen = null;
                historyShowTicks = historyShowTicks && historySelection.Count > 0;
                historyShownKey = null;
                historyPageIndex = Mathf.Clamp(historyPageIndex, 0, HistoryPageCount() - 1);
            }

            private int HistoryPageCount() { return Math.Max(1, (historyRuns.Count + HistoryRowsPerPage - 1) / HistoryRowsPerPage); }

            private SavedRun HistoryRunAt(int row)
            {
                int index = historyPageIndex * HistoryRowsPerPage + row;
                return index < historyRuns.Count ? historyRuns[index] : null;
            }

            private SavedRun FindHistoryRun(string directory)
            {
                return directory == null ? null : historyRuns.FirstOrDefault(r => r.Directory == directory);
            }

            // Clicking a run's name opens it alone; the ticked runs stay ticked for later. Clicking the open run
            // again closes it and returns to the comparison, or to the list.
            private void OpenHistoryRow(int row)
            {
                SavedRun run = HistoryRunAt(row);
                if (run == null) return;
                bool close = !historyShowTicks && historyOpen == run.Directory;
                historyOpen = close ? null : run.Directory;
                historyShowTicks = close && historySelection.Count > 0;
                historyNotice = null;
                Refresh(true);
            }

            // A run ticks only when it shares the scenario or the profile with every ticked run, so any of them can be the baseline.
            private bool CanTick(SavedRun run)
            {
                return historySelection.All(d => HistoryCompare.Comparable(FindHistoryRun(d), run));
            }

            private void TickHistoryRow(int row)
            {
                SavedRun run = HistoryRunAt(row);
                if (run == null) return;
                historyNotice = null;
                if (!historySelection.Remove(run.Directory))
                {
                    if (!CanTick(run)) return;
                    if (historySelection.Count >= HistoryColumnCount) { historyNotice = "Three runs at most. Untick one first."; Refresh(true); return; }
                    historySelection.Add(run.Directory);
                }
                historyShowTicks = historySelection.Count > 0;
                Refresh(true);
            }

            private void ClearHistorySelection()
            {
                historySelection.Clear();
                historyShowTicks = false;
                historyNotice = null;
                Refresh(true);
            }

            // Closing a ticked run unticks it; closing a run opened by name returns to the comparison, or to the list.
            private void CloseHistoryColumn(int index)
            {
                string directory = historyColumns[index].Directory;
                if (historyShowTicks) historySelection.Remove(directory);
                else historyOpen = null;
                historyShowTicks = historySelection.Count > 0;
                historyNotice = null;
                Refresh(true);
            }

            private void MakeHistoryBaseline(int index)
            {
                string directory = historyColumns[index].Directory;
                if (directory == null || !historySelection.Remove(directory)) return;
                historySelection.Insert(0, directory);
                historyNotice = null;
                Refresh(true);
            }

            private void OpenHistoryColumnFolder(int index)
            {
                string directory = historyColumns[index].Directory;
                if (directory != null) owner.OpenRunFolder(directory);
            }

            // The runs in the columns: the ticked runs while comparing, otherwise the run opened by name.
            private System.Collections.Generic.List<SavedRun> ShownHistoryRuns()
            {
                var shown = new System.Collections.Generic.List<SavedRun>();
                if (historyShowTicks)
                {
                    foreach (string directory in historySelection)
                    {
                        SavedRun run = FindHistoryRun(directory);
                        if (run != null) shown.Add(run);
                    }
                }
                else
                {
                    SavedRun run = FindHistoryRun(historyOpen);
                    if (run != null) shown.Add(run);
                }
                return shown;
            }

            private void TurnHistoryPage(int direction)
            {
                historyPageIndex = Mathf.Clamp(historyPageIndex + direction, 0, HistoryPageCount() - 1);
                Refresh(true);
            }

            // A list entry in the style of Valheim's crafting list: a flat dark row that lightens under the
            // pointer, the name on the left and a dimmer detail on the right. Returns the detail text.
            private TMP_Text StyleListEntry(Button button)
            {
                Image image = button.GetComponent<Image>();
                image.sprite = null;
                image.color = Color.white;
                button.transition = Selectable.Transition.ColorTint;
                ColorBlock colors = button.colors;
                colors.normalColor = new Color(0f, 0f, 0f, 0.45f);
                colors.highlightedColor = new Color(0.32f, 0.22f, 0.1f, 0.7f);
                colors.selectedColor = colors.highlightedColor;
                colors.pressedColor = new Color(0.45f, 0.31f, 0.13f, 0.8f);
                colors.disabledColor = new Color(0f, 0f, 0f, 0.25f);
                colors.colorMultiplier = 1f;
                colors.fadeDuration = 0.08f;
                button.colors = colors;
                TMP_Text label = button.GetComponentInChildren<TMP_Text>(true);
                DisableTemplateBehaviours(label.gameObject);
                label.alignment = TextAlignmentOptions.MidlineLeft;
                label.textWrappingMode = TextWrappingModes.NoWrap;
                label.overflowMode = TextOverflowModes.Ellipsis;
                label.fontSize = 17;
                // Stretch to the row first: the offsets below are insets from its edges.
                label.rectTransform.anchorMin = Vector2.zero;
                label.rectTransform.anchorMax = Vector2.one;
                label.rectTransform.offsetMin = new Vector2(16, 2);
                label.rectTransform.offsetMax = new Vector2(-250, -2);
                TMP_Text detail = UnityEngine.Object.Instantiate(label, button.transform, false);
                detail.gameObject.name = "Detail";
                detail.alignment = TextAlignmentOptions.MidlineRight;
                detail.fontSize = 15;
                detail.color = new Color(0.85f, 0.8f, 0.7f);
                detail.rectTransform.offsetMin = new Vector2(16, 2);
                detail.rectTransform.offsetMax = new Vector2(-16, -2);
                return detail;
            }

            internal void RefreshIfNeeded()
            {
                KeepSelection();
                if (Clock < nextRefresh) return;
                Refresh(false);
            }

            // Valheim's pause-menu UIGroupHandler stays active under this panel. With nothing selected (after alt-tab)
            // it selects its hidden Continue button every frame and logs "Activating default element Continue" each time.
            private void KeepSelection()
            {
                EventSystem events = EventSystem.current;
                if (events == null) return;
                GameObject selected = events.currentSelectedGameObject;
                if (selected != null && selected.activeInHierarchy) return;
                Button keep = focusedButton != null && focusedButton.interactable && focusedButton.gameObject.activeInHierarchy ? focusedButton : tabButtons[activeTab];
                if (keep != null && keep.gameObject.activeInHierarchy) events.SetSelectedGameObject(keep.gameObject);
            }

            internal void SetVisible(bool visible)
            {
                if (panel != null) panel.SetActive(visible);
            }

            internal void RefreshNow() { Refresh(true); }

            private void Refresh(bool immediate)
            {
                nextRefresh = immediate ? 0 : Clock + 0.25;
                string stage = "lock state";
                try
                {
                bool locked = owner.capture.IsRecording || owner.preparing || owner.pendingExport != null;
                stage = "selector labels";
                SetText(scenarioChoiceText, owner.menuScenario == "Default" ? "DEFAULT" : owner.menuScenario.ToUpperInvariant());
                SetText(profileChoiceText, owner.menuProfile == "Default" ? "DEFAULT" : owner.menuProfile.ToUpperInvariant());
                UpdateChecks(scenarioChecks, owner.menuScenario);
                UpdateChecks(profileChecks, owner.menuProfile);
                stage = "data management buttons";
                foreach (Button button in dataButtons) if (button != null) button.interactable = !locked;
                string state = owner.capture.IsRecording
                    ? "RECORDING  ·  " + owner.duration.ToString("F0", CultureInfo.InvariantCulture) + " / " + owner.requestedSeconds.ToString("F0", CultureInfo.InvariantCulture) + " SECONDS"
                    : owner.preparing
                        ? (owner.collection != null && owner.collection.Diagnose != null && !owner.collection.Diagnose.Prepared
                            ? "PREPARING DIAGNOSE  ·  " + owner.collection.Diagnose.PatchedCount.ToString(CultureInfo.InvariantCulture) + " / " + owner.collection.Diagnose.TargetCount.ToString(CultureInfo.InvariantCulture) + " METHODS"
                            : "WARMING UP  ·  " + Math.Max(0, Math.Ceiling(owner.deadline - Clock)).ToString(CultureInfo.InvariantCulture) + " SECONDS")
                        : owner.pendingExport != null ? "EXPORT PENDING"
                        : owner.unpatching != null ? "REMOVING DIAGNOSE PROBES  ·  " + owner.unpatching.ProbesLeft.ToString(CultureInfo.InvariantCulture) + " LEFT"
                        : "READY TO BENCHMARK";
                stage = "collection";
                RefreshCollection();
                stage = "settings";
                if (settingsGroup != null) settingsGroup.interactable = !locked;
                RefreshSettings();
                // Hidden tabs wait: SelectTab refreshes the tab it shows.
                stage = "history";
                if (activeTab == 1) RefreshHistory(locked);
                stage = "tools";
                if (activeTab == ToolsTab) RefreshTools(locked);
                stage = "status and labels";
                SetText(stateText, state);
                SetText(durationText, owner.seconds.Value.ToString("F0", CultureInfo.InvariantCulture) + " seconds");

                string action = owner.capture.IsRecording ? "STOP BENCHMARK" : owner.preparing ? "CANCEL BENCHMARK" : owner.pendingExport != null ? "RETRY EXPORT" : "START BENCHMARK";
                SetText(actionLabel, action);
                if (actionButton != null) actionButton.interactable = true;
                stage = "last result";
                if (owner.latestSavedResult == null || owner.latestSavedResult.Statistics == null)
                {
                    SetText(resultScenarioText, "No saved benchmark yet.");
                    SetText(resultFlagsText, "");
                    string[] labels = ResultTileLabels;
                    for (int i = 0; i < ResultTileCount; i++) SetResultTile(resultTiles[i], labels[i], "-");
                }
                else
                {
                    FrameStatistics stats = owner.latestSavedResult.Statistics;
                    if (!ReferenceEquals(resultLineFor, owner.latestSavedResult))
                    {
                        resultLineFor = owner.latestSavedResult;
                        resultLine = HistoryCompare.ResultLine(resultLineFor);
                        resultFlags = HistoryCompare.FlagLine(resultLineFor);
                    }
                    SetText(resultScenarioText, resultLine);
                    SetText(resultFlagsText, resultFlags);
                    string[] labels = ResultTileLabels;
                    string[] values =
                    {
                        stats.AverageFps.ToString("F1", CultureInfo.InvariantCulture),
                        stats.OnePercentLowFps.ToString("F1", CultureInfo.InvariantCulture),
                        stats.AverageMs.ToString("F2", CultureInfo.InvariantCulture) + " ms",
                        stats.P99Ms.ToString("F2", CultureInfo.InvariantCulture) + " ms",
                        stats.Above50Ms.ToString(CultureInfo.InvariantCulture),
                        stats.DurationSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s"
                    };
                    for (int i = 0; i < ResultTileCount; i++) SetResultTile(resultTiles[i], labels[i], values[i]);
                }
                }
                catch (Exception ex) { owner.Logger.LogError("VPM menu refresh failed at " + stage + ": " + ex); }
            }

            private void RefreshCollection()
            {
                string name; Collectors active; float rate;
                owner.ResolveCollection(out name, out active, out rate);
                string selected = owner.collectionPreset.Value;
                SetText(collectionChoiceText, selected.ToUpperInvariant());
                UpdateChecks(collectionChecks, selected);
                RefreshNotes();
            }

            private void RefreshHistory(bool locked)
            {
                if (historyListView == null) return;
                // A new export while the tab is open joins the list.
                if (activeTab == 1 && historyLoadedFor != (owner.latestSavedResultDirectory ?? "")) LoadHistory();
                System.Collections.Generic.List<SavedRun> shown = ShownHistoryRuns();
                bool split = shown.Count > 0;
                LayoutHistory(split);
                for (int i = 0; i < HistoryRowsPerPage; i++)
                {
                    SavedRun run = HistoryRunAt(i);
                    Button row = historyRows[i];
                    if (row == null) continue;
                    if (row.gameObject.activeSelf != (run != null)) row.gameObject.SetActive(run != null);
                    if (run == null) continue;
                    TMP_Text label = row.transform.Find("Label")?.GetComponent<TMP_Text>();
                    SetText(label, HistoryCompare.EntryName(run));
                    SetText(historyRowDetails[i], HistoryCompare.EntryDetail(run));
                    bool open = shown.Any(r => r.Directory == run.Directory);
                    Transform highlight = row.transform.Find("Item Checkmark");
                    if (highlight != null && highlight.gameObject.activeSelf != open) highlight.gameObject.SetActive(open);
                    bool ticked = historySelection.Contains(run.Directory);
                    if (historyBoxMarks[i].activeSelf != ticked) historyBoxMarks[i].SetActive(ticked);
                    bool tickable = ticked || CanTick(run);
                    historyBoxes[i].interactable = !locked && tickable;
                    if (label != null) label.alpha = tickable ? 1f : 0.45f;
                    if (historyRowDetails[i] != null) historyRowDetails[i].alpha = tickable ? 1f : 0.45f;
                }
                SetText(historyHintText, historyRuns.Count == 0 ? "No saved benchmark yet."
                    : historyNotice != null ? historyNotice
                    : !split ? "Click a run to open it. Tick runs with the same scenario or profile to compare them." + FlagLegend()
                    : !historyShowTicks ? (historySelection.Count > 0 ? "Click the run again to return to the comparison." : "Click the run again to close it.")
                    : historySelection.Count == 0 ? "Tick runs to compare them."
                    : historySelection.Count == 1 ? "Tick another run with the same scenario or profile."
                    : "The first column is the baseline.");
                SetText(historyPageText, split
                    ? (historyPageIndex + 1).ToString(CultureInfo.InvariantCulture) + " / " + HistoryPageCount().ToString(CultureInfo.InvariantCulture)
                    : "Page " + (historyPageIndex + 1).ToString(CultureInfo.InvariantCulture) + " of " + HistoryPageCount().ToString(CultureInfo.InvariantCulture));
                if (historyPrev != null) historyPrev.interactable = !locked && historyPageIndex > 0;
                if (historyNext != null) historyNext.interactable = !locked && historyPageIndex < HistoryPageCount() - 1;
                if (historyClear != null) historyClear.interactable = !locked && historySelection.Count > 0;
                FillHistoryColumns(shown);
            }

            // The flag icon key, shown only when a run on this page has a flag.
            private string FlagLegend()
            {
                for (int i = 0; i < HistoryRowsPerPage; i++)
                {
                    SavedRun run = HistoryRunAt(i);
                    if (run != null && HistoryCompare.WorstSeverity(run.Result) > 0) return "     " + HistoryCompare.FlagLegend;
                }
                return "";
            }

            // Full-width list on its own; with runs open, a narrow list on the left and the run columns on the right.
            private void LayoutHistory(bool split)
            {
                int layout = split ? 1 : 0;
                if (historyLayout == layout) return;
                historyLayout = layout;
                Place(historyListInset, new Vector2(split ? -293 : 0, -18), new Vector2(split ? 250 : 836, 488));
                Place(historyHintText, split ? new Vector2(-293, 210) : new Vector2(0, 204), split ? new Vector2(236, 36) : new Vector2(790, 26));
                historyHintText.fontSizeMax = split ? 14 : 16;
                for (int i = 0; i < HistoryRowsPerPage; i++)
                {
                    Place(historyRows[i], split ? new Vector2(-293, 168 - i * 47) : new Vector2(0, 160 - i * 46), split ? new Vector2(236, 44) : new Vector2(790, 40));
                    TMP_Text label = historyRows[i].transform.Find("Label")?.GetComponent<TMP_Text>();
                    TMP_Text detail = historyRowDetails[i];
                    if (label != null)
                    {
                        label.fontSize = split ? 15 : 17;
                        label.rectTransform.offsetMin = split ? new Vector2(40, 20) : new Vector2(48, 2);
                        label.rectTransform.offsetMax = split ? new Vector2(-8, -2) : new Vector2(-250, -2);
                    }
                    if (detail != null)
                    {
                        detail.fontSize = split ? 13 : 15;
                        detail.alignment = split ? TextAlignmentOptions.MidlineLeft : TextAlignmentOptions.MidlineRight;
                        detail.rectTransform.offsetMin = split ? new Vector2(40, 2) : new Vector2(48, 2);
                        detail.rectTransform.offsetMax = split ? new Vector2(-8, -22) : new Vector2(-16, -2);
                    }
                }
                Place(historyPrev, split ? new Vector2(-386, -204) : new Vector2(-290, -226), split ? new Vector2(48, 34) : new Vector2(190, 40));
                Place(historyNext, split ? new Vector2(-200, -204) : new Vector2(290, -226), split ? new Vector2(48, 34) : new Vector2(190, 40));
                Place(historyPageText, split ? new Vector2(-293, -204) : new Vector2(0, -226), split ? new Vector2(130, 26) : new Vector2(300, 30));
                SetText(historyPrev.GetComponentInChildren<TMP_Text>(true), split ? "<" : "PREVIOUS");
                SetText(historyNext.GetComponentInChildren<TMP_Text>(true), split ? ">" : "NEXT");
                historyClear.gameObject.SetActive(split);
            }

            private static void Place(Component item, Vector2 position, Vector2 size)
            {
                if (item == null) return;
                RectTransform rect = item.GetComponent<RectTransform>();
                rect.anchoredPosition = position;
                rect.sizeDelta = size;
            }

            // Columns fill the space right of the list. Their texts are rebuilt only when the shown runs change,
            // because a verdict reads both runs' frame files.
            private void FillHistoryColumns(System.Collections.Generic.List<SavedRun> shown)
            {
                string key = string.Join("|", shown.Select(r => r.Directory).ToArray());
                if (key == historyShownKey) return;
                historyShownKey = key;
                const float left = -160, width = 578, gap = 8;
                int count = Math.Min(shown.Count, HistoryColumnCount);
                bool single = count == 1;
                float w = count == 0 ? 0 : (width - gap * (count - 1)) / count;
                for (int c = 0; c < HistoryColumnCount; c++)
                {
                    HistoryColumn column = historyColumns[c];
                    bool on = c < count;
                    if (column.Root.gameObject.activeSelf != on) column.Root.gameObject.SetActive(on);
                    column.Directory = on ? shown[c].Directory : null;
                    if (!on) continue;
                    SavedRun run = shown[c], baseline = shown[0];
                    column.Root.anchoredPosition = new Vector2(left + w / 2 + c * (w + gap), -18);
                    column.Root.sizeDelta = new Vector2(w, 488);
                    Place(column.Title, new Vector2(0, 220), new Vector2(w - 76, 28));
                    Place(column.Close, new Vector2(w / 2 - 22, 220), new Vector2(32, 32));
                    Place(column.Subtitle, new Vector2(0, 194), new Vector2(w - 20, 22));
                    SetText(column.Title, HistoryCompare.ColumnTitle(run));
                    SetText(column.Subtitle, HistoryCompare.ColumnSubtitle(run));
                    column.Big.gameObject.SetActive(!single);
                    column.BigLabel.gameObject.SetActive(!single);
                    column.Verdict.gameObject.SetActive(!single);
                    column.Flags.gameObject.SetActive(!single);
                    column.Baseline.gameObject.SetActive(!single && c > 0);
                    column.BaselineTag.gameObject.SetActive(!single && c == 0);
                    string body;
                    if (single)
                    {
                        column.Body.lineSpacing = 0;
                        Place(column.Body, new Vector2(0, -8), new Vector2(w - 32, 372));
                        Place(column.Folder, new Vector2(0, -216), new Vector2(Math.Min(w - 24, 260), 36));
                        try { body = HistoryCompare.DetailBody(run); }
                        catch (Exception ex) { body = "Could not read this run: " + ex.Message; }
                        SetText(column.Body, body);
                        continue;
                    }
                    column.Body.lineSpacing = 4;
                    Place(column.Big, new Vector2(0, 156), new Vector2(w - 20, 40));
                    Place(column.BigLabel, new Vector2(0, 116), new Vector2(w - 12, 34));
                    Place(column.Body, new Vector2(0, -6), new Vector2(w - 24, 196));
                    Place(column.Flags, new Vector2(0, -116), new Vector2(w - 16, 22));
                    Place(column.Verdict, new Vector2(0, -150), new Vector2(w - 20, 42));
                    Place(column.Baseline, new Vector2(0, -192), new Vector2(w - 24, 34));
                    Place(column.BaselineTag, new Vector2(0, -192), new Vector2(w - 24, 34));
                    Place(column.Folder, new Vector2(0, -228), new Vector2(w - 24, 30));
                    SetText(column.Flags, HistoryCompare.FlagLine(run));
                    SetText(column.Big, run.Result.Statistics.AverageFps.ToString("F1", CultureInfo.InvariantCulture));
                    SetText(column.BigLabel, c == 0 ? "Average FPS" : HistoryCompare.FpsChange(run, baseline));
                    try { body = HistoryCompare.ColumnMetrics(run, c == 0 ? null : baseline); }
                    catch (Exception ex) { body = "Could not read this run: " + ex.Message; }
                    SetText(column.Body, body);
                    SetText(column.Verdict, c == 0 ? "The other columns are measured against this run." : HistoryCompare.ColumnVerdict(run, baseline));
                }
            }

            private void ExecuteAction()
            {
                if (owner.capture.IsRecording) owner.Finish("manual", Clock);
                else if (owner.preparing) owner.CancelMenuWarmup();
                else if (owner.pendingExport != null) owner.RetryExport();
                else owner.StartMenuBenchmark();
                owner.SyncMenuPause();
                Refresh(true);
            }

            private Button AddButton(string label, Vector2 position, Vector2 size, UnityEngine.Events.UnityAction action, bool disabled = false, bool interactable = true)
            {
                GameObject go = CreateButtonObject(label, position, size);
                Button button = go.GetComponent<Button>();
                if (action != null)
                {
                    button.onClick.AddListener(() =>
                    {
                        // Enter reaches both HandleKeyInput and Unity's input module (the focused button is the
                        // EventSystem selection), so one key press must activate at most one button per frame.
                        if (Time.frameCount == lastActivationFrame) return;
                        lastActivationFrame = Time.frameCount;
                        SetKeyboardFocus(button);
                        action();
                    });
                    keyboardButtons.Add(button);
                }
                button.interactable = interactable && !disabled;
                return button;
            }

            internal void HandleKeyInput()
            {
                if (keyboardButtons.Count == 0) return;
                if (capturingKey != null)
                {
                    KeyCode pressed = Input.GetKeyDown(KeyCode.Escape) ? KeyCode.Escape : PressedKey();
                    if (pressed == KeyCode.None) return;
                    ConfigEntry<KeyboardShortcut> entry = capturingKey;
                    StopKeyCapture();
                    if (pressed != KeyCode.Escape)
                        ApplySetting(entry, new KeyboardShortcut(pressed, ModifierKeys.Where(Input.GetKey).ToArray()));
                    wasTyping = true;
                    return;
                }
                // While a name is being typed, keys belong to the text field.
                if (addNameForm != null && addNameForm.activeInHierarchy)
                {
                    if (Input.GetKeyDown(KeyCode.Escape)) CloseAddName();
                    else if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) SubmitAddName();
                    return;
                }
                // A focused text field owns the keys; the frame it lets go (Enter or Escape) is its too.
                bool typing = TypingInField();
                if (typing || wasTyping) { wasTyping = typing; return; }
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    if (AnyDropdownOpen()) CloseDropdowns();
                    else owner.CloseMainMenu();
                }
                else if (Input.GetKeyDown(KeyCode.Tab))
                {
                    SelectTab((activeTab + 1) % TabCount);
                }
                else if (Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.DownArrow))
                {
                    MoveKeyboardFocus(1);
                }
                else if (Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.UpArrow))
                {
                    MoveKeyboardFocus(-1);
                }
                else if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter) || Input.GetKeyDown(KeyCode.Space))
                {
                    if (focusedButton != null && focusedButton.interactable && focusedButton.gameObject.activeInHierarchy)
                        focusedButton.onClick.Invoke();
                }
            }

            private void MoveKeyboardFocus(int direction)
            {
                int start = keyboardButtons.IndexOf(focusedButton);
                for (int offset = 1; offset <= keyboardButtons.Count; offset++)
                {
                    int index = (start + direction * offset) % keyboardButtons.Count;
                    if (index < 0) index += keyboardButtons.Count;
                    Button candidate = keyboardButtons[index];
                    if (candidate != null && candidate.interactable && candidate.gameObject.activeInHierarchy)
                    {
                        SetKeyboardFocus(candidate);
                        return;
                    }
                }
            }

            private void SetKeyboardFocus(Button button)
            {
                if (button == null || !button.interactable) return;
                if (focusedButton != null && focusedButton != button) SetFocusOutline(focusedButton, false);
                focusedButton = button;
                SetFocusOutline(button, true);
                if (settingsContent != null && button.transform.IsChildOf(settingsContent)) ScrollIntoView(settingsScroll, (RectTransform)button.transform.parent);
                else if (toolsContent != null && button.transform.IsChildOf(toolsContent)) ScrollIntoView(toolsScroll, (RectTransform)button.transform.parent);
                EventSystem.current?.SetSelectedGameObject(button.gameObject);
            }

            // Valheim's template button has no distinct selected tint, so keyboard focus gets an amber rim.
            private static void SetFocusOutline(Button button, bool on)
            {
                if (button == null || button.targetGraphic == null) return;
                Outline outline = button.targetGraphic.GetComponent<Outline>();
                if (outline == null)
                {
                    if (!on) return;
                    outline = button.targetGraphic.gameObject.AddComponent<Outline>();
                    outline.effectColor = new Color(1f, 0.64f, 0.2f, 0.95f);
                    outline.effectDistance = new Vector2(3f, -3f);
                    outline.useGraphicAlpha = false;
                }
                outline.enabled = on;
            }

            private GameObject CreateButtonObject(string label, Vector2 position, Vector2 size)
            {
                GameObject go = new GameObject("VPM Native Button", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button));
                go.transform.SetParent(currentParent == null ? panel.transform : currentParent, false);
                Button button = go.GetComponent<Button>();
                Image image = go.GetComponent<Image>();
                bool isTab = IsTabLabel(label);
                image.sprite = FindNativeSprite(isTab ? "button_tab" : "button", "button_tab", "button");
                image.type = Image.Type.Sliced;
                image.pixelsPerUnitMultiplier = SceneManager.GetActiveScene().name == "start" ? 2f : 1f;
                image.color = Color.white;
                button.targetGraphic = image;
                ColorBlock colors = template.colors;
                button.colors = colors;
                button.transition = template.transition;
                Navigation navigation = template.navigation;
                navigation.mode = Navigation.Mode.Automatic;
                button.navigation = navigation;
                RectTransform rect = go.GetComponent<RectTransform>();
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = position;
                rect.sizeDelta = size;
                TMP_Text text = UnityEngine.Object.Instantiate(textTemplate, go.transform, false);
                text.gameObject.name = "Label";
                text.parseCtrlCharacters = false;
                text.text = label;
                text.color = Color.white;
                text.raycastTarget = false;
                text.alignment = TextAlignmentOptions.Center;
                text.textWrappingMode = TextWrappingModes.Normal;
                text.fontSize = Math.Min(textTemplate.fontSize, size.y < 45 ? 17 : 19);
                RectTransform textRect = text.rectTransform;
                textRect.anchorMin = Vector2.zero;
                textRect.anchorMax = Vector2.one;
                textRect.offsetMin = new Vector2(6, 2);
                textRect.offsetMax = new Vector2(-6, -2);
                return go;
            }

            private TMP_Text AddText(string value, Vector2 position, Vector2 size, float fontSize, TextAlignmentOptions alignment, bool bold)
            {
                GameObject go = UnityEngine.Object.Instantiate(textTemplate.gameObject, currentParent == null ? panel.transform : currentParent, false);
                DisableTemplateBehaviours(go);
                RectTransform rect = go.GetComponent<RectTransform>();
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = position;
                rect.sizeDelta = size;
                TMP_Text text = go.GetComponent<TMP_Text>();
                text.parseCtrlCharacters = false;
                text.text = value;
                text.color = Color.white;
                text.fontSize = fontSize;
                text.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
                text.alignment = alignment;
                text.textWrappingMode = TextWrappingModes.Normal;
                text.raycastTarget = false;
                return text;
            }

            // The game's own behaviours on a cloned menu text reset its alignment and layout; only the text stays on.
            private static void DisableTemplateBehaviours(GameObject go)
            {
                foreach (MonoBehaviour behaviour in go.GetComponents<MonoBehaviour>())
                    if (!(behaviour is TMP_Text)) behaviour.enabled = false;
            }

            private static void SetText(TMP_Text text, string value)
            {
                if (text != null && text.text != value) text.text = value ?? "";
            }

            private static readonly string[] ResultTileLabels = { "AVERAGE FPS", "1% LOW FPS", "FRAME TIME", "P99 FRAME", "OVER 50 MS", "DURATION" };

            private static void SetResultTile(TMP_Text text, string label, string value)
            {
                SetText(text, "<size=12><color=#B8AE9C>" + label + "</color></size>\n<color=#F0B34A>" + value + "</color>");
            }

            private static bool IsTabLabel(string label) { return label == "BENCHMARK" || label == "HISTORY" || label == "TOOLS" || label == "SETTINGS"; }

            private static void SetSelectedTint(Button button, bool selected)
            {
                Image image = button == null ? null : button.targetGraphic as Image;
                TMP_Text labelText = button == null ? null : button.GetComponentInChildren<TMP_Text>(true);
                string label = labelText == null ? "" : labelText.text;
                if (image != null && IsTabLabel(label))
                {
                    Sprite tabSprite = FindNativeSprite(selected ? "button_tab_selected" : "button_tab", "button_tab", "button");
                    if (tabSprite != null)
                    {
                        image.sprite = tabSprite;
                        image.type = Image.Type.Sliced;
                        image.pixelsPerUnitMultiplier = SceneManager.GetActiveScene().name == "start" ? 2f : 1f;
                    }
                }
                ColorBlock colors = button.colors;
                colors.normalColor = Color.white;
                button.colors = colors;
            }

            // One walk per asset type and scene builds a name index; every later lookup is a dictionary hit.
            private static string assetIndexScene;
            private static System.Collections.Generic.Dictionary<string, Sprite> spriteIndex;
            private static System.Collections.Generic.Dictionary<string, Material> materialIndex;

            private static System.Collections.Generic.Dictionary<string, T> AssetIndex<T>(ref System.Collections.Generic.Dictionary<string, T> index) where T : UnityEngine.Object
            {
                string scene = SceneManager.GetActiveScene().name;
                if (assetIndexScene != scene) { assetIndexScene = scene; spriteIndex = null; materialIndex = null; }
                if (index != null) return index;
                index = new System.Collections.Generic.Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
                foreach (T asset in Resources.FindObjectsOfTypeAll<T>())
                    if (asset != null && !index.ContainsKey(asset.name)) index[asset.name] = asset;
                return index;
            }

            private static Sprite FindNativeSprite(params string[] names)
            {
                System.Collections.Generic.Dictionary<string, Sprite> index = AssetIndex(ref spriteIndex);
                foreach (string name in names)
                {
                    Sprite found;
                    if (index.TryGetValue(name, out found) && found != null) return found;
                }
                return null;
            }

            private static Material FindNativeMaterial(string name)
            {
                Material found;
                return AssetIndex(ref materialIndex).TryGetValue(name, out found) && found != null ? found : null;
            }

            private static Button FindTemplateButton()
            {
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
                object startup = GetSingleton(typeof(FejdStartup), flags);
                if (startup != null)
                {
                    var field = typeof(FejdStartup).GetField("m_menuButtons", flags);
                    Button[] buttons = field == null ? null : field.GetValue(startup) as Button[];
                    if (buttons != null) foreach (Button button in buttons) if (button != null) return button;
                }
                object menu = GetSingleton(typeof(Menu), flags);
                if (menu != null)
                {
                    var field = typeof(Menu).GetField("m_continueButton", flags);
                    Button button = field == null ? null : field.GetValue(menu) as Button;
                    if (button != null) return button;
                }
                object popup = GetSingleton(typeof(UnifiedPopup), flags);
                if (popup != null)
                {
                    var field = typeof(UnifiedPopup).GetField("buttonConfirm", flags);
                    Button button = field == null ? null : field.GetValue(popup) as Button;
                    if (button != null) return button;
                }
                return null;
            }

            private static Image FindNativeDialogPanelImage()
            {
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
                object menu = GetSingleton(typeof(Menu), flags);
                var dialogField = typeof(Menu).GetField("m_menuDialog", flags);
                Transform dialog = menu == null || dialogField == null ? null : dialogField.GetValue(menu) as Transform;
                if (dialog == null) return null;

                Image best = null;
                float bestArea = 0;
                foreach (Image candidate in dialog.GetComponentsInChildren<Image>(true))
                {
                    if (candidate == null || candidate.sprite == null) continue;
                    Rect rect = candidate.rectTransform.rect;
                    float area = Mathf.Abs(rect.width * rect.height);
                    if (area > bestArea) { best = candidate; bestArea = area; }
                }
                return best;
            }

            internal static object GetSingleton(Type type, System.Reflection.BindingFlags flags)
            {
                var property = type.GetProperty("instance", flags);
                if (property != null) return property.GetValue(null, null);
                var field = type.GetField("instance", flags);
                return field == null ? null : field.GetValue(null);
            }
        }
    }

    // Reports the pointer entering a settings row without taking the wheel or drags from the list.
    internal sealed class SettingHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        public Action Enter, Exit;
        public void OnPointerEnter(PointerEventData eventData) { if (Enter != null) Enter(); }
        public void OnPointerExit(PointerEventData eventData) { if (Exit != null) Exit(); }
    }

    // Tells a settings slider when the pointer lets go, so a drag saves once instead of every frame.
    internal sealed class SliderRelease : MonoBehaviour, IPointerDownHandler, IPointerUpHandler
    {
        public bool Held;
        public Action Released;
        public void OnPointerDown(PointerEventData eventData) { Held = true; }
        public void OnPointerUp(PointerEventData eventData)
        {
            if (!Held) return;
            Held = false;
            if (Released != null) Released();
        }
    }

    // Valheim's input module scales wheel deltas to a small fraction per notch, so a plain ScrollRect
    // barely moves. Each wheel event here moves one fixed step (scrollSensitivity units) in its direction.
    internal sealed class NotchScrollRect : ScrollRect
    {
        public override void OnScroll(PointerEventData data)
        {
            float y = data.scrollDelta.y;
            if (Mathf.Approximately(y, 0f)) return;
            data.scrollDelta = new Vector2(0f, Mathf.Sign(y));
            base.OnScroll(data);
        }
    }
}
