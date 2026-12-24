# BIMassist internal WPF UI kit — complete architecture inventory

Repository: `C:/Users/wesch/source/repos/BIMassist-ui-kit` · HEAD `252c175e8529cc03b59e805ce800106c342f6432`.

Read-only inventory of **every tracked production C# and XAML source**. Test/generated-build trees are excluded; tracked designers are included. JSON carries the complete per-file SHA-256 manifest, class/caller inventory, command list and color/style sites. Counts are computed from arrays, not estimated. No repository files changed; no build, UI automation, deployment or push.

## Exact counts

| Metric | Count |
|---|---:|
| tracked_files | 456 |
| production_cs | 182 |
| production_xaml | 13 |
| production_cs_xaml_lines | 42973 |
| declared_window_classes | 27 |
| xaml_window_classes | 11 |
| code_created_window_classes | 16 |
| usercontrol_classes | 1 |
| page_classes | 1 |
| ad_hoc_window_construction_sites | 4 |
| ad_hoc_visible_window_sites | 3 |
| ad_hoc_hidden_owner_sites | 1 |
| visible_window_surface_definitions | 30 |
| total_wpf_roots_including_hidden_owner | 33 |
| standalone_resource_dictionary_files | 0 |
| explicit_resource_dictionary_tags | 0 |
| xaml_resource_scopes | 5 |
| xaml_style_definitions | 19 |
| code_style_construction_sites | 5 |
| xaml_control_templates | 1 |
| xaml_data_templates | 6 |
| xaml_hierarchical_templates | 1 |
| xaml_dynamic_resource_occurrences | 0 |
| code_dynamic_resource_extension_occurrences | 2 |
| external_command_classes | 31 |
| external_event_handler_classes | 22 |
| public_icommand_properties | 43 |
| winforms_form_classes | 2 |
| visual_basic_inputbox_call_sites | 9 |

Counts distinguish 28 named Window classes from three visible ad-hoc Window sites and one hidden native-dialog owner. Add one Page and one UserControl for 34 WPF root definitions/sites including hidden plumbing. These are source definitions/sites, not simultaneously open runtime instances.

The counts above describe the historical snapshot. The current migration manifest also tracks the embedded quantity pane: LV/AVA now has one modeless workspace, and `AvaQuantityRunWindow` is a `UserControl`, not another top-level window.

## Every declared WPF root

| Class | Path / line | Construction and integration |
|---|---|---|
| `AvaQuantityRunWindow` (UserControl) | `Ava/Views/AvaQuantityRunWindow.cs` | Embedded in **8 Mengenermittlung**; owns no HWND. The project-bound quantity host wires the Revit ExternalEvent, settings session and file viewers. Preserve local theming, mandatory columns, numeric-ID sort, grouping, filters/context menus, ordered XLSX snapshot and settings cleanup; toolbar remains two rows. |
| `AvaTemplateWindow` (Window) | `Ava/Views/AvaTemplateWindow.cs` | Single modeless **LV/AVA** workspace, Revit HWND-owned through AvaTemplateWindowHost. Owns the quantity pane and file viewer windows. Tab changes do not invoke the dirty-close guard; actual workspace close still does. |
| `BgkEntryEditorWindow` (Window) | `Ava/Views/BgkEntryEditorWindow.cs:10` | Modal child of AvaTemplateWindow; edits catalog snapshot. **Integrate:** Theme local editor root; retain per-type editing, accept/cancel and validation. |
| `LvPositionDetailsWindow` (Window) | `Ava/Views/LvPositionDetailsWindow.cs:8` | Modeless owned child from AvaTemplateWindow catalog double-click. **Integrate:** Theme its own Window; preserve read-only full plain-text description and parent ownership. |
| `LvPositionPickerWindow` (Window) | `Ava/Views/LvPositionPickerWindow.cs:9` | Legacy multi-select picker; no production constructor call found (tests still construct it); owns ad-hoc longtext child. **Integrate:** Include in kit coverage despite no production caller; preserve tests/checkbox behavior; do not restore obsolete picker into current single-position workflow. |
| `CumulativeLvQuantityPickerWindow` (Window) | `Ava/Views/CumulativeLvQuantityPickerWindow.cs` | Modeless child owned by the position or formula-variable editor. Themes its own root and uses the catalog hierarchy to return one effective LV position by exact ID. |
| `AvaQuantityAttemptReportWindow` (Window) | `Ava/Views/AvaQuantityRunWindow.cs` | Modeless result report with a local theme root, selectable details and an explicit file-save action. |
| `LvSupplementEditorWindow` (Window) | `Ava/Views/LvSupplementEditorWindow.cs:9` | Modal child of AvaTemplateWindow; applies validated supplement through callback. **Integrate:** Theme local root and error state; preserve original catalog immutability and callback validation. |
| `LvProjectTitleEditorWindow` (Window) | `Ava/Views/LvSupplementEditorWindow.cs:73` | Modal child of AvaTemplateWindow; project LV-title creation. **Integrate:** Theme local root/error state; retain validated apply callback. |
| `LvX82ViewerWindow` (Window) | `Ava/Views/LvX82ViewerWindow.cs:15` | Modeless file-only viewer; Create/Show factories; AvaFileViewerSession owns child or command sets Revit HWND. **Integrate:** Theme private constructor/factory route, tree/table headers and longtext; keep file-only independence and owned-window closure. |
| `MappingEditorWindow` (Window) | `Ava/Views/MappingEditorWindow.cs:12` | Modal child of AvaTemplateWindow; condition/position child dialogs owned by this. **Integrate:** Theme local root + grids/tree, retain duplicate/unavailable position checks and exact saved tree-path reveal. |
| `ConditionEditorWindow` (Window) | `Ava/Views/MappingEditorWindow.cs:257` | Modal child of MappingEditorWindow. **Integrate:** Theme shared source editor and local input controls; preserve order/join/unit semantics and accept/cancel. |
| `ParameterChoiceWindow` (Window) | `Ava/Views/ParameterChoiceWindow.cs:7` | Modal Revit-HWND-owned ambiguity selection in AvaQuantityTakeoffCommand. **Integrate:** Theme constructor independently of WpfOwner; preserve explicit exact candidate identity and cancel semantics. |
| `ParameterSourceWindow` (Window) | `Ava/Views/ParameterSourceEditor.cs:112` | Modal child of AvaTemplateWindow. **Integrate:** Theme root and embedded ParameterSourceEditor; preserve source kind/GUID/name/scope/spec validation. |
| `PositionEditorWindow` (Window) | `Ava/Views/PositionEditorWindow.cs:13` | Modal child of template or mapping editor; owns FormulaVariableWindow. **Integrate:** Theme root/tree/formula controls; keep constructor signature, independent per-position quantities, units, validation and reflection smoke callers. |
| `FormulaVariableWindow` (Window) | `Ava/Views/PositionEditorWindow.cs:352` | Modal child of PositionEditorWindow. **Integrate:** Theme root and ParameterSourceEditor; retain binding identity and preview/validation behavior. |
| `X31FileViewerWindow` (Window) | `Ava/Views/X31FileViewerWindow.cs:9` | Modeless owned file-only viewer via AvaFileViewerSession; private constructor/Create factory. **Integrate:** Theme factory constructor; keep parse/display-only operation independent of active model or selected rows. |
| `X31ReviewWindow` (Window) | `Ava/Views/X31ReviewWindow.cs:14` | Legacy modeless command-launched review; Revit HWND via WpfOwner; handler.Window cleared + event disposed on Closed. **Integrate:** Theme local root; base custom group-row style on kit row style; preserve row-kind converter, explicit Select/Isolate and model-ID preflight. |
| `BoreholeManagerWindow` (Window) | `Views/BoreholeManagerWindow.xaml:1` | Modeless static command singleton; BoreholeManagerViewModel; Revit HWND set directly; shutdown closes via command. **Integrate:** Theme XAML root and local toolbar/status styles; retain editable grids, selection synchronization, menu PlacementTarget binding and async ExternalEvent requests. |
| `DeleteMaterialsDialog` (Window) | `Views/DeleteMaterialsDialog.xaml:1` | Modal via DeleteUnusedMaterialsWpfCommand; plain ShowDialog with no owner set; MaterialCheck observable selection. **Integrate:** Theme XAML root; retain explicit checked deletion set, validation and command-owned transaction. |
| `Einstellungen` (Window) | `Views/Einstellungen.xaml:1` | Modeless from MainViewModel.Einstellungen; same DataContext; currently plain Show with Topmost and no HWND owner. **Integrate:** Theme constructor, preserve BGK/3DText settings and CloseSettingsWindow binding; ownership improvement must not change command semantics. |
| `ElementCoordinatesWindow` (Window) | `Views/ElementCoordinatesWindow.xaml:1` | Modeless static command singleton; own request interface/ExternalEvent; WpfOwner sets HWND; shutdown type sweep. **Integrate:** Theme XAML root + local status/card colors; keep queue-only model actions, input validation and apply/close behavior. |
| `Hauptfenster` (Page) | `Views/Hauptfenster.xaml:1` | Page, not Window/UserControl; BGK dockable pane via provider, MainViewModel and IInitData; ViewActivated refreshes document context. **Integrate:** Theme only Page.Resources, never host container; remove white local color conflicts; retain protection/search converters, keyed styles, templates, all bindings and KeepAlive. |
| `LevelPickerWindow` (Window) | `Views/LevelPickerWindow.xaml:1` | Modal via ChangeFloorBaseLevelCommand; plain ShowDialog with no owner set; LevelOption snapshot. **Integrate:** Theme XAML root; retain natural ordering, preferred level, keyboard/select/cancel and ElementId contract. |
| `MaterialFavoritesWindow` (Window) | `Views/MaterialFavoritesWindow.xaml:1` | Modeless static AssignMaterialCommand singleton; Revit HWND owner; two ExternalEvents; nested picker opened in API callback. **Integrate:** Theme XAML root/status colors; preserve callbacks/favorites JSON; lifecycle cleanup is pre-existing technical debt, not a reason to move API work into UI. |
| `MaterialPickerWindow` (Window) | `Views/MaterialPickerWindow.xaml:1` | Modal picker from AddFavoriteMaterialHandler via WpfOwner; string snapshot/search. **Integrate:** Theme XAML root; keep accepted name/search/keyboard validation; parent dialog remains host-owned as now. |
| `MetadataUserControl` (UserControl) | `Views/MetadataUserControl.xaml:1` | Dockable pane via MetadataPaneProvider; MetadataViewModel; replaced/disposed on document context changes, Unloaded disposes timer. **Integrate:** Theme only UserControl.Resources; replace local white/blue template tokens; preserve PasswordBox code-behind bridge, commands, disposal and data bindings. |
| `NamePromptWindow` (Window) | `Views/NamePromptWindow.xaml:1` | Modal owned child of SectionBoxSaveWindow or SnapshotManagerWindow. **Integrate:** Theme XAML root; preserve nonblank input, default/cancel and parent owner. |
| `SectionBoxSaveWindow` (Window) | `Views/SectionBoxSaveWindow.xaml:1` | Modal from SaveSectionBoxCommand/WpfOwner; document/schema snapshot and owned name prompt. **Integrate:** Theme XAML root; leave command-side write/transaction boundary and duplicate replacement confirmation unchanged. |
| `SnapshotManagerWindow` (Window) | `Views/SnapshotManagerWindow.xaml:1` | Modeless from RestoreSectionBoxCommand/WpfOwner; retains document/schema + SectionBoxExternalEventHandler. **Integrate:** Theme XAML root; retain sorting, show/rename/delete request routing and document guards; audit non-button-close cleanup separately. |
| `SnapshotPickerWindow` (Window) | `Views/SnapshotPickerWindow.xaml:1` | Compiled legacy picker, no production constructor call found. **Integrate:** Theme XAML root for complete coverage; preserve selection/result contract; do not silently delete. |
| `TemporaryViewManagerWindow` (Window) | `Views/TemporaryViewManagerWindow.xaml:1` | Modeless child opened by TemporaryViewHost; project-bound TemporaryViewSession owns ExternalEvent work. **Integrate:** Theme this root; preserve Revit ownership, queued scalar requests, read-only list refresh and guarded shutdown; all model changes remain in the ExternalEvent callback. |

## Ad-hoc windows (do not miss these)

| Method / path | Lifetime | Integration |
|---|---|---|
| `LvPositionPickerWindow.ShowLongText` — `Ava/Views/LvPositionPickerWindow.cs:144` | visible owned modeless longtext | Theme this ad-hoc root or reuse LvPositionDetailsWindow without changing content/owner. |
| `AvaQuantityTakeoffCommand.ShowFileDialog` — `Commands/AvaQuantityTakeoffCommand.cs:494` | unshown HWND-only CommonDialog owner | Do not show or add interactive chrome; retain EnsureHandle and finally Close. Exclude from visible surface acceptance count. |
| `BgkTransferFromReferenceCommand.SelectReferenceProject` — `Commands/BgkTransferFromReferenceCommand.cs:143` | visible modal project selector, Revit HWND owned | Theme ad-hoc root; preserve project Document identity, active-project exclusion and modal acceptance. |
| `CreateGroundModelHandler.AskAreaName` — `Services/ExternalEvents.cs:764` | visible modal area-name prompt, currently unowned CenterScreen | Theme ad-hoc root; retain API-callback execution and result/cancel behavior; ownership improvement is separate scope. |

## Custom native controls / column

- `Ava/Views/AvaQuantityRunWindow.cs:602` — `MandatoryColumn : DataGridTextColumn`. Not a visual root; retain mandatory visibility/order behavior; style generated cells/headers, not the column object.
- `Ava/Views/AvaQuantityRunWindow.cs:608` — `QuantityGrid : DataGrid`. Retain ReplaceSelectedRows and BeginUpdateSelectedItems/EndUpdateSelectedItems batched selection behavior; derive presentation style from native DataGrid kit. Cell/fallback popup routing comes from local cell/grid ContextMenu assignments, not an override.
- `Ava/Views/ParameterSourceEditor.cs:45` — `ParameterSourceEditor : W.StackPanel`. Reuse embedded native StackPanel editor; style children through local scope/EditorUi.
- `Controls/TextBoxOwnControl.cs:8` — `TextBoxOwnControl : System.Windows.Controls.TextBox`. Retain focus/select-all behavior; explicit kit TextBox style may be required for derived-control lookup.

## Dictionaries, styles and templates

**No standalone ResourceDictionary files, explicit ResourceDictionary tags, merged dictionaries or application theme entrypoints exist.** The following are the complete style declarations/construction sites; inline Resources scopes are listed separately.

| Source | Style key / target | Integration |
|---|---|---|
| `Views/BoreholeManagerWindow.xaml:20` | `implicit/local` → `GroupBox` | Retain toolbar sizing/status DataTriggers; compose kit type style and map success/error foregrounds to semantic dynamic tokens. |
| `Views/BoreholeManagerWindow.xaml:25` | `implicit/local` → `Button` | Retain toolbar sizing/status DataTriggers; compose kit type style and map success/error foregrounds to semantic dynamic tokens. |
| `Views/BoreholeManagerWindow.xaml:30` | `implicit/local` → `TextBlock` | Retain toolbar sizing/status DataTriggers; compose kit type style and map success/error foregrounds to semantic dynamic tokens. |
| `Views/BoreholeManagerWindow.xaml:55` | `implicit/local` → `TextBlock` | Retain toolbar sizing/status DataTriggers; compose kit type style and map success/error foregrounds to semantic dynamic tokens. |
| `Views/BoreholeManagerWindow.xaml:67` | `implicit/local` → `TextBlock` | Retain toolbar sizing/status DataTriggers; compose kit type style and map success/error foregrounds to semantic dynamic tokens. |
| `Views/Hauptfenster.xaml:18` | `ProtectedNode` → `{x:Type StackPanel}` | Retain semantic triggers, binding paths and BasedOn chain; replace literal presentation colors with local dynamic tokens and compose applicable kit base style. |
| `Views/Hauptfenster.xaml:26` | `ItemButtonStyle` → `{x:Type Button}` | Retain semantic triggers, binding paths and BasedOn chain; replace literal presentation colors with local dynamic tokens and compose applicable kit base style. |
| `Views/Hauptfenster.xaml:41` | `ItemButtonSendValuesStyle` → `{x:Type Button}` | Retain semantic triggers, binding paths and BasedOn chain; replace literal presentation colors with local dynamic tokens and compose applicable kit base style. |
| `Views/Hauptfenster.xaml:56` | `SelectedTypTransferStyle` → `{x:Type Button}` | Retain semantic triggers, binding paths and BasedOn chain; replace literal presentation colors with local dynamic tokens and compose applicable kit base style. |
| `Views/Hauptfenster.xaml:64` | `SelectedTypTextStyle` → `{x:Type Button}` | Retain semantic triggers, binding paths and BasedOn chain; replace literal presentation colors with local dynamic tokens and compose applicable kit base style. |
| `Views/Hauptfenster.xaml:72` | `SearchTextResult` → `{x:Type TextBlock}` | Retain semantic triggers, binding paths and BasedOn chain; replace literal presentation colors with local dynamic tokens and compose applicable kit base style. |
| `Views/Hauptfenster.xaml:162` | `implicit/local` → `{x:Type ContentPresenter}` | Retain semantic triggers, binding paths and BasedOn chain; replace literal presentation colors with local dynamic tokens and compose applicable kit base style. |
| `Views/Hauptfenster.xaml:170` | `implicit/local` → `{x:Type TreeViewItem}` | Retain semantic triggers, binding paths and BasedOn chain; replace literal presentation colors with local dynamic tokens and compose applicable kit base style. |
| `Views/Hauptfenster.xaml:218` | `implicit/local` → `{x:Type Image}` | Retain semantic triggers, binding paths and BasedOn chain; replace literal presentation colors with local dynamic tokens and compose applicable kit base style. |
| `Views/MetadataUserControl.xaml:12` | `implicit/local` → `Button` | Retain field sizing/label semantics; replace literal brushes and local Button template colors with theme tokens; compose matching kit style and accessible states. |
| `Views/MetadataUserControl.xaml:44` | `implicit/local` → `TextBox` | Retain field sizing/label semantics; replace literal brushes and local Button template colors with theme tokens; compose matching kit style and accessible states. |
| `Views/MetadataUserControl.xaml:51` | `implicit/local` → `PasswordBox` | Retain field sizing/label semantics; replace literal brushes and local Button template colors with theme tokens; compose matching kit style and accessible states. |
| `Views/MetadataUserControl.xaml:58` | `implicit/local` → `DatePicker` | Retain field sizing/label semantics; replace literal brushes and local Button template colors with theme tokens; compose matching kit style and accessible states. |
| `Views/MetadataUserControl.xaml:67` | `LabelStyle` → `TextBlock` | Retain field sizing/label semantics; replace literal brushes and local Button template colors with theme tokens; compose matching kit style and accessible states. |
| `Ava/Views/AvaQuantityRunWindow.cs:223` | `implicit/local` → `typeof(DataGridColumnHeader))` | Base on matching kit DataGrid header/cell style while retaining column-menu/cell-menu setter and filtered-header marker; do not overwrite menus or filter status. |
| `Ava/Views/AvaQuantityRunWindow.cs:226` | `implicit/local` → `typeof(DataGridColumnHeader), headerStyle)` | Base on matching kit DataGrid header/cell style while retaining column-menu/cell-menu setter and filtered-header marker; do not overwrite menus or filter status. |
| `Ava/Views/AvaQuantityRunWindow.cs:232` | `implicit/local` → `typeof(DataGridCell))` | Base on matching kit DataGrid header/cell style while retaining column-menu/cell-menu setter and filtered-header marker; do not overwrite menus or filter status. |
| `Ava/Views/AvaTemplateWindow.cs:981` | `implicit/local` → `typeof(W.TextBlock))` | Compose kit TextBlock element style while retaining text wrapping and per-column margins. |
| `Ava/Views/X31ReviewWindow.cs:129` | `implicit/local` → `typeof(DataGridRow))` | Base on kit DataGridRow style, retain group-row trigger/weight and replace LemonChiffon with semantic group token. |

Resource scopes: `Views/BoreholeManagerWindow.xaml:19` `WrapPanel.Resources`; `Views/Hauptfenster.xaml:15` `Page.Resources`; `Views/Hauptfenster.xaml:111` `TreeView.Resources`; `Views/Hauptfenster.xaml:301` `DataGrid.Resources`; `Views/MetadataUserControl.xaml:8` `UserControl.Resources`.

Templates: `Views/DeleteMaterialsDialog.xaml:22` DataTemplate `inline`; `Views/Hauptfenster.xaml:112` DataTemplate `EditTemplate`; `Views/Hauptfenster.xaml:134` DataTemplate `ReadOnlyTemplate`; `Views/Hauptfenster.xaml:159` HierarchicalDataTemplate `{x:Type md:Baugruppe}`; `Views/Hauptfenster.xaml:286` DataTemplate `inline`; `Views/Hauptfenster.xaml:344` DataTemplate `inline`; `Views/LevelPickerWindow.xaml:36` DataTemplate `inline`; `Views/MetadataUserControl.xaml:26` ControlTemplate `Button`.

The sole existing dynamic color resources are two `DynamicResourceExtension(SystemColors.InfoBrushKey/InfoTextBrushKey)` setters in `AvaQuantityRunWindow.cs:228-229`; these are not an app light/dark system.

## MVVM / commands / host boundaries

- `ViewModels/BGKManagerViewModel.cs`: `SendValuesCommand`, `ImportCommand`.
- `ViewModels/BgkAssignExternalEventHandler.cs`: notification/request support, no public ICommand properties.
- `ViewModels/BoreholeManagerViewModel.cs`: `ImportHolesCmd`, `ImportGeologyCmd`, `ImportPairCmd`, `DeleteHoleCmd`, `DeleteLayerCmd`, `CreateExtrusionsCmd`, `CreateGroundModelCmd`, `ClearAllCmd`, `NewBoreholeCmd`, `NewLayerCmd`, `SaveChangesCmd`, `PickCoordinateCmd`, `SetBoundaryCmd`.
- `ViewModels/MainViewModel.cs`: `NewOwnDataCommand`, `OpenOwnDataCommand`, `SaveOwnDataCommand`, `Einstellungen`, `Infos`, `AddLabel`, `ItemUp`, `ItemDown`, `ItemCopy`, `ItemDelete`, `ItemToParent`, `ItemToSub`, `ExpandCloseNodesCmd`, `AddTypenmarkierung`, `CopyTypenmarkierung`, `MoveUpTypenmarkierung`, `MoveDownTypenmarkierung`, `DelTypenmarkierung`, `AllSubNodesProtectionCmd`, `SendValues`, `Generate3DText`, `ImportBgkFromReference`, `ClearSelectedBgk`, `LoadOwnDataFromConfiguredPathCommand`, `CloseSettingsWindow`.
- `ViewModels/MetadataViewModel.cs`: `UnlockCommand`, `SaveCommand`, `CopyCommand`.
- `ViewModels/ViewModelBase.cs`: notification/request support, no public ICommand properties.
- `MainViewModel` (not legacy `BGKManagerViewModel`) is the BGK pane context; its ExternalEvents, `BgkReferenceImportSession` and `BgkClearSelectionSession` remain API boundaries. `MetadataViewModel` owns selection timer and three ExternalEvents; `BoreholeManagerViewModel` owns five ExternalEvents. AVA views use callbacks/EditorUi rather than a new MVVM framework.
- All external command classes are enumerated below; `*` means the fully qualified class appears in App.cs ribbon registration. Preserve them all, including non-ribbon legacy entrypoints.
  - `Commands/AboutBimassistCommand.cs:11` — `AboutBimassistCommand` *
  - `Commands/AssignMaterialCommand.cs:10` — `AssignMaterialCommand` *
  - `Commands/Ausrichtung3DCommand.cs:12` — `Ausrichtung3DCommand` *
  - `Commands/AvaLvViewerCommand.cs:11` — `AvaLvViewerCommand`
  - `Commands/AvaQuantityTakeoffCommand.cs:17` — `AvaQuantityTakeoffCommand` *
  - `Commands/AvaTemplateCommand.cs:12` — `AvaTemplateCommand` *
  - `Commands/AvaX31ReviewCommand.cs:18` — `AvaX31ReviewCommand`
  - `Commands/BGKManagerCommandStartup.cs:16` — `BGKManagerCommandStartup` *
  - `Commands/BgkTransferFromReferenceCommand.cs:15` — `BgkTransferFromReferenceCommand`
  - `Commands/BodenverdrängungCommand.cs:22` — `BodenverdrängungCommand` *
  - `Commands/BoreholeManagerCommand.cs:10` — `BoreholeManagerCommand` *
  - `Commands/ChangeFloorBaseLevelCommand.cs:14` — `ChangeFloorBaseLevelCommand` *
  - `Commands/CleanSectionsOnSheetsCommand.cs:12` — `CleanSectionsOnSheetsCommand` *
  - `Commands/ConstructVolumeFromFacesCommand.cs:15` — `ConstructVolumeFromFacesCommand` *
  - `Commands/CreateExtrusionCommand.cs:11` — `CreateExtrusionCommand` *
  - `Commands/CreatePipePlaceholdersFromLinesCommand.cs:13` — `CreatePipePlaceholdersFromLinesCommand` *
  - `Commands/DeleteUnusedMaterialsWpfCommand.cs:13` — `DeleteUnusedMaterialsWpfCommand` *
  - `Commands/ElementCoordinatesCommand.cs:13` — `ElementCoordinatesCommand` *
  - `Commands/MaterialBereinigenCommand.cs:16` — `MaterialBereinigenCommand` *
  - `Commands/MetadataCommandStartup.cs:12` — `MetadataCommandStartup` *
  - `Commands/RestoreSectionBoxCommand.cs:11` — `RestoreSectionBoxCommand` *
  - `Commands/SaveSectionBoxCommand.cs:13` — `SaveSectionBoxCommand` *
  - `Commands/SelectReferenceDependentElementsCommand.cs:12` — `SelectReferenceDependentElementsCommand` *
  - `Commands/ShellOffsetCommand.cs:10` — `ShellOffsetCommand` *
  - `Commands/SolidsIntersectionToNewFamilyCommand.cs:10` — `SolidsIntersectionToNewFamilyCommand` *
  - `Commands/SolidsToFamilyCommand.cs:10` — `SolidsToFamilyCommand` *
  - `Commands/SolidsToNewFamilyCommand.cs:10` — `SolidsToNewFamilyCommand` *
  - `Commands/SolidsToVoidFamilyCommand.cs:11` — `SolidsToVoidFamilyCommand` *
  - `Commands/SplitCompoundLayersCommands.cs:10` — `SplitWallLayersCommand` *
  - `Commands/SplitCompoundLayersCommands.cs:17` — `SplitFloorLayersCommand` *
  - `Commands/SurfaceEnclosureFamilyCommand.cs:10` — `SurfaceEnclosureFamilyCommand` *

## Reusable mechanisms

- BIMassist.csproj already targets net8.0-windows/x64 with UseWPF; only NuGet is pinned Autodesk.Revit.SDK, excluded runtime assets, host API Private=false. No UI package or third-party UI assembly to remove.
- Views/WpfOwner.cs is the central HWND/modal/modeless ownership seam and also applies the scoped ThemeService at its entrypoints. Several direct Show/ShowDialog and private factories bypass it; constructor/root attachment must cover those too, including before XAML resolves static resources.
- Ava/Views/ParameterSourceEditor.cs: EditorUi Text/Button/Input/Field/Scroll/Choice/Guard is a dependency-free factory seam used across AVA editors. Local values for spacing/padding/min-size currently outrank style setters.
- Helpers/RelayCommand.cs supports explicit RaiseCanExecuteChanged; Core/RelayCommands<T> conditionally hooks CommandManager.RequerySuggested. Borehole AwesRelay aliases RelayCommands<object>. Preserve both semantics.
- ViewModels/ViewModelBase.cs, Models/Baugruppe.cs, Models/Typmarkierung.cs, four converters and snapshot sorting are reusable native binding support. SearchTextConverter currently returns Aqua/Transparent directly.
- AvaFileViewerSession owns/deduplicates modeless file viewers, uses actual parent Window and tears them down on parent Closed/dispatcher shutdown. Keep this pattern.
- AvaQuantityViewSettingsSession owns coalesced ExternalEvent + Idling retries and terminal transaction recovery; Queue is UI-safe. Theme state must not replace or corrupt per-project presentation settings.
- Embedded PNG/icon resources and pack://application:,,,/BIMassist;component/... already work within BIMassist.dll. csproj also copies Content and embeds resources: a single DLL has assets internally, but output is not currently DLL-only because Content copy is enabled.

## Migration traps / acceptance boundaries

- No App.xaml or WPF Application subclass. ThemeService applies compiled design/theme dictionaries locally to BIMassist roots and updates those scopes without changing host resources. App.cs is Revit IExternalApplication. Never instantiate/replace Application or write Application.Current.Resources/SystemParameters/Revit UI resources.
- Install token/style dictionaries on each BIMassist Window/Page/UserControl only; runtime changes update those local dictionaries on their Dispatcher. Owners are not a safe assumption for dynamic-resource inheritance across independent Window trees. Avoid static strong root registries or detach on Closed/Unloaded.
- Local hardcoded colors and direct Brushes assignments defeat implicit styles; audit JSON color sites plus search highlight converter, error/success/warning colors, protected-node backgrounds, white dock roots, X82 headers and X31 group rows. DynamicResource exists only twice in C# filtered-header system colors; XAML has none.
- Existing explicit/local Style values (quantity header/cell, filtered header, X31 group row, editor TextBlock column style) do not automatically compose with implicit kit styles. Base them on the kit style while keeping ContextMenu and triggers. Preserve current semantic keyed styles and data templates.
- Popups require explicit coverage: ComboBox dropdowns, DatePicker calendar, ContextMenu/MenuItem, ToolTip, ScrollBar/thumbs, editable TextBox and DataGrid header/cell/row/group/editor states. Keep TemplateBinding/selection/focus/disabled/high-contrast behavior; avoid replacing QuantityGrid behavior.
- Preserve all command names, bindings, event handlers, public/internal dialog constructors and results; tests source-link production UI/host files and Net8Smoke uses reflection. New internal helpers/dictionaries require test compile/resource inclusion, not a runtime UI DLL.
- Revit API is not made safe by WPF Dispatcher: queue ExternalEvents, retain Document.Equals identity and active-origin checks. Keep template dirty-close guard, independent Revit ownership, quantity handler UpdateRun-before-SetRun, snapshot document guards and unfinished transaction recovery.
- Pre-existing lifecycle gaps: MaterialFavoritesWindow has two ExternalEvents without disposal/Closed cleanup and is omitted from App.CloseModelessWindows type sweep; Borehole five events are not disposed when its command drops VM; ElementCoordinates event reference is nulled without disposal; SnapshotManager Close button clears callback/request but no general Closed disposal. Metadata Dispose stops timer/clears handler targets but does not dispose its three events. Do not copy these patterns into theme service; full fix is outside this read-only inventory.
- App.OnShutdown explicitly closes template and quantity hosts, Borehole, then selected WPF types (SnapshotManager/Einstellungen/ElementCoordinates/AvaQuantityRun/X31FileViewer/LvX82Viewer) and Info Forms. Legacy X31ReviewWindow is not in this sweep. Runtime shutdown cannot be certified by static inspection.
- Not everything is WPF: Info WinForms form (legacy MainViewModel.Infos; ribbon About uses TaskDialog), PipePlaceholderOptionsDialog WinForms, nine VisualBasic InputBox sites plus host TaskDialogs/native file pickers/message boxes. A WPF-only pass cannot claim all add-in interaction surfaces themed. Keep host/native dialogs unchanged or explicitly migrate owned non-host prompts preserving callbacks.
- Legacy LvPositionPickerWindow and SnapshotPickerWindow are compiled even with no production constructor calls; include them in coverage. Hidden Window in ShowFileDialog is plumbing, not a visible dialog.
- Fixed root dimensions, local MinHeight/Padding and toolbar width assumptions need light/dark, 100/150/200% DPI, minimum-size and keyboard acceptance tests. Do not blindly remove local values that encode layout or semantic states.

## Non-WPF completeness boundary

- `Commands/CreatePipePlaceholdersFromLinesCommand.cs:448` — `PipePlaceholderOptionsDialog : WF.Form`. Retain or explicitly convert to native WPF without losing behavior; not reachable by WPF resource lookup.
- `Info.cs:14` — `Info : Form`. Retain or explicitly convert to native WPF without losing behavior; not reachable by WPF resource lookup.
- VisualBasic InputBox call sites: `Commands/CreateExtrusionCommand.cs:23`, `Commands/CreateExtrusionCommand.cs:26`, `Commands/ShellOffsetCommand.cs:52`, `Commands/ShellOffsetCommand.cs:153`, `Commands/ShellOffsetCommand.cs:166`, `Commands/SolidsIntersectionToNewFamilyCommand.cs:44`, `Commands/SolidsToNewFamilyCommand.cs:32`, `Commands/SolidsToVoidFamilyCommand.cs:46`, `Commands/SurfaceEnclosureFamilyCommand.cs:62`.

## Suggested implementation order / verification

1. Add internal `Ui` token/style ResourceDictionaries compiled as WPF Page into BIMassist.dll and a per-root local theme attachment service. No application-level resources, UI NuGets, separate DLL, host-theme mutation or Revit API dependency in pure UI code.
2. Attach every listed visible root, both dock roots and child factory paths. Add optional attachment in WpfOwner only as a guard, not sole coverage. Add runtime light/dark controls scoped to own roots and detach observers cleanly.
3. Compose existing styles using BasedOn; replace only theme-sensitive local colors with dynamic token references. Keep current bindings, commands, callbacks, status semantics, constructor/result contracts and host lifetimes.
4. Exercise native template states and popups, minimum widths and DPI, selection/filter/group/order persistence, owned children, dirty editor transitions and shutdown. Existing AVA UI/source-linked, host-wiring, file-viewer, settings and Net8Smoke suites must include new helper/resources; run WPF tests on isolated unswitched desktop. No live Revit correctness is claimed here.

## Coverage and verification

- Read and hashed 195 production source files, 42973 lines. All paths and role classifications are in JSON `source_manifest`; other production tracked paths are in `tracked_non_source_production_paths`.
- Static whole-source pattern scan plus XML parsing and targeted lifecycle/caller reads. Counts cross-checked against source class set and XAML roots. No code generated by build counted; no unsupported third-party style library inferred.
- JSON `verification` records observed git status; artifacts are scratch-only. Runtime visual/host tests deliberately not run for read-only architecture task.

This document records the baseline only. See [UI-Kit.md](UI-Kit.md) for the implemented migration and its verification.
