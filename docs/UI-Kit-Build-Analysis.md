# Native WPF UI kit: build, dependency and test integration analysis

## Scope and verification

- Inspected worktree `C:/Users/wesch/source/repos/BIMassist-ui-kit`, branch `feat/native-wpf-ui-kit`, starting HEAD `252c175e8529cc03b59e805ce800106c342f6432`; initial `git status --short` was empty.
- Read-only repository inspection. No restore, build, test execution, deployment, package installation, or repository writes were performed by this inspection. Baseline build/test results belong to the parent agent; this report is **not execution evidence**.
- All repository paths below are relative to the exact root above; line numbers refer to this baseline. Appendix A inventories every tracked project and its explicit reference/source-link declarations, extracted programmatically rather than inferred from the solution.
- Final read-only status check retained HEAD `252c175e8529cc03b59e805ce800106c342f6432`; it showed concurrent untracked `docs/UI-Kit-Plan.md` and `tests/UiKitTests/`. Those other-agent files were not created, edited, built, or inventoried here. The 43-project total is explicitly the tracked baseline, not a count including work in progress.
- **43 tracked .csproj files:** production project plus 42 test/support projects. Of the latter, 15 enable WPF; 10 actually source-link AVA view code. `BIMassist.sln:6` and `BIMassist.Base.slnf:3-5` contain only the production project. Building the solution alone does not compile the test projects.

## Conclusions

1. A native WPF kit can live entirely in `BIMassist.dll` without a new runtime dependency or second production project. The project already compiles WPF and WinForms against .NET 8. There is **no existing ThemeManager, theme dictionary, App.xaml, or centralized theme infrastructure** in tracked baseline sources. Do not design against an assumed existing manager.
2. The principal integration hazard is the source-linked UI harnesses: moving styling into a new root `UI/` folder requires explicit links in the 10 affected projects; XAML dictionaries additionally require `Page` items and must not hard-code the production assembly URI in source-linked builds.
3. Existing image assets are already embedded, but the project also unnecessarily copies the same resources into the output directory. Deployment copies only DLL + manifest, so new UI code must load compiled resources, never loose output files.
4. There is no existing developer menu/command/feature flag. The least intrusive host entry seam is the existing Info command with an explicit developer-only environment opt-in (or DEBUG gate), invoking an **internal, file/model-free Gallery** and adding no Ribbon item, external command registration, or `.addin` entry.

## Production build and dependency contract

- `BIMassist.csproj:1-23`: SDK-style library (no OutputType override), `net8.0-windows`, `UseWPF=true`, `UseWindowsForms=true`, implicit usings + nullable enabled, x64, Prefer32Bit=false. Current declared assembly/file version is `2026.1.92.0`. Retain the .NET 8 target rather than following net10 UI test targets.
- `BIMassist.csproj:25-30`: WinForms implicit using is explicitly removed; WPF desktop FrameworkReference is present. `GlobalAliases.cs:1-2` aliases Revit TaskDialog and WinForms. Use fully qualified WPF names or existing `W = System.Windows.Controls` convention where WinForms/Revit types would be ambiguous.
- `BIMassist.csproj:33-40`: production compile/page/resource/none exclusions cover `tests/**` and legacy `AWESBox/**`. There is no AWESBox directory in this worktree. A new root `UI/**/*.cs` / `UI/**/*.xaml` is not excluded and will enter the SDK default compile/Page globs; do not manually duplicate those items.
- `BIMassist.csproj:43-59`: sole production PackageReference is `Autodesk.Revit.SDK` at exact `[$(RevitApiReferenceVersion)]`, property version `2026.0.0.9999` at line 7, with GeneratePathProperty=true, ExcludeAssets=all, PrivateAssets=all. Only RevitAPI and RevitAPIUI are explicitly referenced from that package's `ref/net8.0`; both have Private=false. This is a build-time API source, not a dependency to deploy beside the DLL.
- No tracked production ProjectReference, other third-party PackageReference, third-party UI namespace, vendored DLL/EXE, or assembly resolver was found. All explicit references across projects are listed in Appendix A. Do not introduce MahApps, MaterialDesign, Fluent libraries, System.Xaml packages, a separate UI DLL, theme satellite assembly, an assembly resolver, Fody/ILMerge/Costura, or a new Application class to solve styling.
- Test-only dependencies: `tests/AvaQuantityHostWiringTests/AvaQuantityHostWiringTests.csproj:5-6` references SDK-bundled Microsoft.CodeAnalysis / CSharp (Private=true); `tests/FileDialogFilterTests/FileDialogFilterTests.csproj:11-16` also references SDK Roslyn binaries. `tests/AvaQuantitySettingsTests/ApiCompile/AvaQuantitySettingsApiCompile.csproj:11-13` repeats the pinned non-copy-local Revit API baseline. `tests/RuntimeCompatibilityTests/Net8Smoke/Net8Smoke.csproj:17-22` can reference the already-built BIMassist.dll for production smoke. None belongs in production references.
- No tracked global.json, NuGet.config, Directory.Build.props, packages.config, package lock, build scripts, CI workflow, or custom import was found. The only tracked .targets file is `tests/AvaX31ReviewCommandTests/Directory.Build.targets:1-6`, defining `AVA_X31_API_DOUBLES` solely for that test folder.

## Deployment resources and one-DLL considerations

- `BIMassist.addin:3-7`: one Application registration, assembly `BIMassist.dll`, class `BIMassist.App`. This manifest is necessarily a separate Revit registration file; “one DLL” should mean one add-in assembly, not removing this manifest.
- `BIMassist.csproj:18,335-337`: deployment defaults to false. The opt-in target executes exactly two xcopy commands: DLL and manifest, to the hard-coded per-user Revit 2026 Addins directory. It does not copy dependencies, resource directories, PDB, or .dll.config. Do not enlarge deployment for the kit.
- `BIMassist.csproj:177-291`: explicit EmbeddedResource image/icon list. `BIMassist.csproj:298-305`: *all* Resources files are also Content+PreserveNewest and WPF Resource. There are 119 tracked files under Resources (PNG/ICO assets). This produces loose output copies as well as compiled resources and duplication within the assembly, but the loose files are not part of current deployment.
- `App.cs:398-409`: existing image loader uses `pack://application:,,,/BIMassist;component/Resources/{name}`, caches on load and freezes BitmapImage. `Views/Hauptfenster.xaml:179-197` uses assembly-qualified component image URIs. These do not require a Resources directory beside the deployed DLL. Keep new icons native geometry or WPF Resource, not Content-only files.
- Existing images use both named manifest resources and compiled WPF resources. New XAML dictionaries should remain Page/BAML in the same project, **not** Content copied at runtime. Avoid putting theme XAML under Resources without considering the existing `Resource Include="Resources\\**\\*"` glob; a separate `UI/Themes/` folder avoids accidental raw Resource/Page double-classification.
- `Properties/Resources.resx:120-122` has the String1 data entry; `Info.resx:61-62` embeds a System.Drawing icon as base64 (legacy WinForms Info form). No external ResXFileRef was found. Generated resource/settings source is covered by `BIMassist.csproj:309-332`. No localized theme/resource satellite is present.
- `Properties/Settings.Designer.cs:16-28` supplies settings through ApplicationSettingsBase and generated DefaultSettingValue attributes; App.config contains matching defaults (`App.config:4-5,10-59`). This is existing desktop-framework/settings behavior, not a reason to add a configuration NuGet for the UI kit. Current deploy does not copy App.config output.
- Existing runtime data are **not UI deployment dependencies**: user-selected BGK XML, AVA JSON, X82/TXT catalogs and Revit family templates remain external data. `Ava/Core/AvaWorkspace.cs:16-25` uses `%LOCALAPPDATA%/BIMassist/ava-workspace.json` or `BIMASSIST_AVA_WORKSPACE_SETTINGS`; `Ava/Core/AvaParameterChoiceStore.cs:14-19` uses `ava-parameter-choices.json` or `BIMASSIST_AVA_PARAMETER_CHOICES`. Gallery samples must be in-memory and must not load or update either user file.
- Family creation depends on host/user RFT files (`Core/FamilyGeometryTools.cs:1303-1325,1462-1484`; `Services/VoidGeometryFamilyBuilder.cs:30-43`), not bundled DLLs. Windows P/Invoke targets are system kernel32 (`Ava/Core/AvaExportWindows.cs:191-210`) and user32 (`Commands/BoreholeManagerCommand.cs:120`), not deployable native binaries. The kit should not add native imports.

## Existing UI infrastructure and scoping risks

- Full tracked C#/XAML/project search found **no ThemeManager, ResourceDictionary/MergedDictionaries setup, ThemeInfo, SetResourceReference calls, App.xaml, or Application.Current.Resources mutation**. `App.cs` is a Revit IExternalApplication, not a WPF Application. Existing Application.Current accesses are dispatcher/window access, not styling.
- `Ava/Views/ParameterSourceEditor.cs:9-42`: `EditorUi` is the current shared AVA factory (Text/Button/Input/Field/Scroll/Choice plus input-error handling). It creates native controls with hardcoded local Padding/Margin/MinHeight. Updating this seam affects most AVA dialogs without replacing their logic, but style setters cannot override local values already assigned here. Retain the helper's behavioral methods and event wiring.
- `Ava/Views/AvaTemplateWindow.cs:95-108` sets window geometry, Segoe UI 13, and root margin; `:130-141` uses direct Gray/DarkRed brushes. `:976-984` builds table wrapping styles. These local values will override generic dictionary defaults until deliberately migrated.
- `Views/Hauptfenster.xaml:15-75` has local named button/protection/search styles; `:156` locally overrides inactive selection brush; `:169-174` binds IsExpanded/IsSelected. Preserve protection styling and selection/expansion bindings. Its local named styles can be BasedOn kit styles rather than removed.
- `Views/MetadataUserControl.xaml:8-71` has local implicit Button/TextBox/PasswordBox/DatePicker styles. Its Button template lacks normal ContentPresenter access-key/template padding propagation and only defines MouseOver; a replacement should restore native focus/disabled/keyboard state handling rather than indiscriminately replace handlers. Local dimensions/backgrounds (`:5-6,83-87`) also need deliberate migration.
- `Ava/Views/AvaQuantityRunWindow.cs:212-235` sets the column-selection menu in an explicit header style, uses a derivative filtered-header style, and installs the cell context menu in CellStyle. A global header/cell replacement would break menus and filtering markers. Preserve or derive these styles from kit styles, including the native SystemColors dynamic markers at `:228-229`.
- `Ava/Views/X31ReviewWindow.cs:129` has an explicit group-row style. Existing specialized styles and local validation/semantic colors should not be dropped in favor of a blanket recursive assignment.
- `Controls/TextBoxOwnControl.cs:8-47` implements selective focus/select-all behavior, not a theme framework. Preserve its handlers and style compatibility. `Core/RelayCommands.cs:6-59` and `Helpers/RelayCommand.cs:7-23` already implement ICommand; no MVVM toolkit dependency is needed.
- `Views/WpfOwner.cs:10-22` assigns the native Revit MainWindowHandle before showing modal/modeless WPF windows. New windows should reuse this ownership helper where a UIApplication is available; child dialogs should remain owned by their actual WPF parent.

## Revit boundaries: retain exactly, do not move into styling

- `Ava/Revit/AvaTemplateWindowHost.cs:82-91,111-132,136-190` owns ExternalEvent callbacks, queues requests without document access in the WPF callback, then validates native owner/document in Execute. `:195-215` clears references/disposes events with executing-state awareness. Styling/kit code must have **no Autodesk dependency** and must not alter this lifecycle.
- `Ava/Revit/AvaQuantityRunWindowHost.cs:42-44,58-76,80-112` creates the existing handler/event, posts all model/export/settings requests, cleans up on close, and uses WpfOwner. Preserve callback delegates, Names, field identities used by tests, grid menus, and window event ordering when applying presentation changes.
- `App.cs:337-395` explicitly closes AVA hosts and disposes viewmodel events at shutdown; `:580-604` only sweeps specified WPF/WinForms window types. If Gallery is modeless, it needs explicit lifecycle ownership/close, not reliance on the existing sweep magically finding its new type. Prefer a modal developer gallery from an existing command to avoid a new shutdown host entirely.
- `Commands/BGKManagerPaneProvider.cs:15-23` supplies the dockable Page and `App.cs:52-59` warns against instantiating pane UIs during startup. Theme the pane when it is constructed; do not eagerly instantiate gallery/panes in OnStartup and do not mutate Revit's Application resources.

## Tests that source-link UI: mandatory integration map

The production project does not have a shared UI assembly for tests to reference by default. These **10** projects compile real view source directly:

| Project path (under tests/) | Exact .csproj lines | Existing UI source inclusion |
|---|---:|---|
| AvaConstantUiTests/AvaConstantUiTests.csproj | 9 | Ava/**/*.cs excluding Ava/Revit/**/*.cs |
| AvaGroupedUiTests/AvaGroupedUiTests.csproj | 3 | same broad inclusion |
| AvaIndependentPositionUiTests/AvaIndependentPositionUiTests.csproj | 9 | same broad inclusion |
| AvaLvEditorUiTests/AvaLvEditorUiTests.csproj | 9 | same broad inclusion |
| AvaMappingPickerUiTests/AvaMappingPickerUiTests.csproj | 9 | same broad inclusion |
| AvaTemplateTests/AvaTemplateTests.csproj | 10-13 | same broad inclusion + BGK models/base VM |
| AvaWorkspaceTests/AvaWorkspaceTests.csproj | 3-4 | Ava/Core/**/*.cs + Ava/Views/**/*.cs + Views/WpfOwner.cs |
| AvaFileViewerTests/AvaFileViewerTests.csproj | 10-14 | Core + four explicit run/viewer/session files |
| AvaX31ReviewCommandTests/AvaX31ReviewCommandTests.csproj | 11-23 | explicit run/review views, Revit adapter/recovery, API doubles |
| RuntimeCompatibilityTests/Net8Smoke/Net8Smoke.csproj | 13-22 | Core/*.cs + Views/*.cs in source mode; built BIMassist.dll in production mode |

- With a root `UI/` implementation, add `Compile Include="../../UI/**/*.cs" LinkBase="UI"` to the nine shallow projects and `../../../UI/**/*.cs` to Net8Smoke's **non-production** ItemGroup. Exact chosen directories are new design choices, not files that already exist. Preserve the production-mode reference switch; otherwise the smoke may use local kit source while claiming to test deployed kit code.
- If choosing XAML dictionaries, also add matching `Page Include` links with correct logical/resource paths. A hard-coded `/BIMassist;component/UI/...` URI cannot resolve in test executables that source-link the kit and do not reference BIMassist. Use the actual defining assembly or avoid URI loading with code-built ResourceDictionary instances.
- Do **not** put WPF helpers under Ava/Core: pure net8/net10 tests include Core globs without WPF (`AvaConstantTests`, `AvaIndependentQuantityTests`, etc.). New view dependencies must remain UI-layer-only.
- STA entrypoint evidence: `tests/AvaConstantUiTests/Program.cs:9`, `AvaGroupedUiTests/Program.cs:15`, `AvaIndependentPositionUiTests/Program.cs:14`, `AvaLvEditorUiTests/Program.cs:13`, `AvaMappingPickerUiTests/Program.cs:11`, `AvaTemplateTests/Program.cs:15`, `AvaFileViewerTests/Program.cs:10`, `AvaWorkspaceTests/Program.cs:20`, `AvaX31ReviewCommandTests/Program.cs:13`, `RuntimeCompatibilityTests/Net8Smoke/Program.cs:12`.
- These are console Exe harnesses with assertions and API doubles, not xUnit/MSTest/NUnit test-SDK projects. Use their existing dotnet run contract when tests are eventually authorized; `dotnet test` alone is not adequate acceptance evidence.
- Some actually show windows and modal children (`AvaWorkspaceTests/Program.cs:26`, `AvaLvEditorUiTests/Program.cs:65-69`, `AvaMappingPickerUiTests/Program.cs:39,114`, `AvaX31ReviewCommandTests/Program.cs:213`). Run interactive regression on a verified unswitched Win32 desktop/VM, not the user's desktop; offscreen coordinates alone do not isolate message boxes. Use fresh scratch paths and both AVA environment overrides for every invocation.
- Preserve names and relevant field shapes: view tests use FindName/reflection (e.g. `AvaLvEditorUiTests/Program.cs:72-86`, `AvaMappingPickerUiTests/Program.cs:98-104`). `Net8Smoke/Program.cs:82-99` constructs the real editor, checks seven tabs, uses reflection to instantiate internal PositionEditorWindow with **three exact arguments**, then asserts no Revit API assembly was loaded.
- `tests/AvaRibbonTests/Program.cs:140-235` asserts current public Ribbon layout plus host navigation/shutdown/model boundaries. It source-links the host against non-WPF doubles (`AvaRibbonTests.csproj:10-11`); do not add theme work to AvaTemplateWindowHost merely to avoid applying it in the view, or this harness acquires unwanted UI dependencies.
- `tests/AvaQuantityHostWiringTests/ShutdownWiringTests.cs:12-14,49-71,88-101` extracts **production App.OnShutdown** into a stand-in compilation. Adding a direct new GalleryHost reference to that method requires matching stand-ins here. Modal Gallery avoids that extra shutdown coupling.
- `tests/BaseIsolationTests/Program.cs:4-11,35-54,69-85` enforces the single Application manifest registration and exact two-command deployment. Do not add a Gallery AddIn registration or extra copy command.
- `tests/RuntimeCompatibilityTests/Program.cs:17-46,53-58,93-103` verifies evaluated net8 target, pinned APIs, hashes and non-copy-local host references; it inspects all output DLLs but does **not** assert there is only one output DLL. A future kit test should explicitly prohibit new non-framework assembly refs/output dependencies rather than assuming this test proves one-DLL compliance.
- New tests should cover scoped application (host Application.Resources unchanged by identity/count/merged lists), independent light/dark root dictionaries, all gallery controls constructed/laid out, keyboard focus/disabled/error states, and no new public Ribbon/manifest registrations. Exercise the actual built BIMassist UI under the existing net8 production smoke as well as source-linked tests.

## Recommended minimal integration (proposal, not implemented)

1. Add **one dependency-free UI namespace/folder in the existing production project**. Keep the public surface small and internal where possible: theme enum/tokens, factory for a fresh per-root ResourceDictionary, root Apply(FrameworkElement, theme), standard native control styles/components, and an internal Gallery window. No new csproj, package, Application, service locator, external event, native import, or model object in this layer.
2. Prefer code-built dictionaries for the first increment. They enter SDK Compile globs, remain in BIMassist.dll and are source-linkable without BAML/assembly URI complexity. If the design demands XAML, compile it as Page in production and explicitly link it as Page in every affected harness; do not copy it alongside the DLL.
3. Apply only to each BIMassist Window/Page/UserControl.Resources and root Background/Foreground/Font tokens; never Application.Current.Resources and never all windows in Application.Current.Windows. Add/replace only the kit's own dictionary entry, idempotently; keep pre-existing local resources. Give explicit role styles stable kit-prefixed keys, retaining local semantic styles via BasedOn. Use dynamic tokens for actual runtime root theme changes.
4. Apply to the root view constructor before its control tree is populated / InitializeComponent as appropriate, and update EditorUi's local factory values deliberately. Do not change commands, external-event routing, models, transactions, saving, or viewmodel lifecycle. Preserve datagrid/header/cell context menus and local item selection behavior.
5. Add an **internal modal Gallery** containing only in-memory sample controls/data. Reuse an existing entrypoint: insert an early opt-in check near `Commands/AboutBimassistCommand.cs:13-17`, e.g. a deliberately new environment flag `BIMASSIST_UI_GALLERY=1`, optionally DEBUG-only. On opt-in, create Gallery and call `WpfOwner.ShowDialog(gallery, commandData.Application)`, return success; otherwise execute existing Info dialog unchanged (`:21-44`). There is no existing flag—name is proposed. Existing Ribbon registration remains exactly `App.cs:317-324`, and `.addin` is untouched. No public `IExternalCommand` for the gallery and no user-facing production Ribbon addition. The gallery must not query ActiveUIDocument, instantiate live viewmodels, read user settings, or call model commands.
6. Link the shared UI code in all 10 view-source test projects, preserving the conditional production smoke path. Avoid putting Gallery under Ava/Views because it would automatically join broad view globs; a separate root UI/Gallery location permits narrowly controlling optional test inclusion. A dedicated package-free STA kit harness can source-link the new UI folder; if XAML is used, test the actual BAML through production smoke too.
7. After parent baseline work is complete, build and test in a single coordinated sequence: net8 Release production compile with DeployToRevit=false; affected UI harnesses on a private desktop with isolated AVA paths; existing Ribbon/host/isolation checks; net8 source and production smoke; compatibility metadata inspection; output dependency/embedded resource checks. This inspection deliberately ran none of them concurrently.

## Remaining uncertainties / limits

- No compile, BAML load, runtime Gallery, packaging artifact, or in-Revit event behavior was exercised here. One-DLL/resource conclusions are project/source configuration findings, not a claim that a newly built output was inspected.
- Parent/view-inventory findings should decide the precise visual migration coverage. Default local property values can defeat an implicit theme; a kit-only build passing is not evidence that every legacy screen adopted the kit.
- Existing output folders may contain stale artifacts or a concurrent parent baseline output. No conclusions were drawn from their contents.

## Appendix A — complete project/reference/source-link inventory

Exact line numbers and declarations from each tracked project follow. SDK implicit framework references/default local compile items are additional to these explicit declarations. `OutputType=Exe` applies to every test project except the ApiCompile support library; production is a library. No ProjectReference declaration was found in any project.

### BIMassist.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/BIMassist.csproj`
- Target: `net8.0-windows`; WPF: `true`.

```xml
29: <FrameworkReference Include="Microsoft.WindowsDesktop.App.WPF" />
33: <Compile Remove="AWESBox\**\*.cs" />
34: <Compile Remove="tests\**\*.cs" />
35: <Page Remove="tests\**\*.xaml" />
37: <Page Remove="AWESBox\**\*.xaml" />
50: <PackageReference Include="Autodesk.Revit.SDK" Version="[$(RevitApiReferenceVersion)]"
52: <Reference Include="RevitAPI">
56: <Reference Include="RevitAPIUI">
309: <Compile Update="Properties\Resources.Designer.cs">
314: <Compile Update="Properties\Settings.Designer.cs">
```
- Full package metadata, HintPath, Private and resource/deployment declarations are documented above at lines 43–59, 177–305, 335–337.

### tests/AvaConstantTests/AvaConstantTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaConstantTests/AvaConstantTests.csproj`
- Target: `net10.0`; WPF: `false`.

```xml
8: <ItemGroup><Compile Include="../../Ava/Core/**/*.cs" LinkBase="Core" /></ItemGroup>
```

### tests/AvaConstantUiTests/AvaConstantUiTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaConstantUiTests/AvaConstantUiTests.csproj`
- Target: `net10.0-windows`; WPF: `true`.

```xml
9: <ItemGroup><Compile Include="..\..\Ava\**\*.cs" Exclude="..\..\Ava\Revit\**\*.cs" LinkBase="Ava" /></ItemGroup>
```

### tests/AvaFileViewerTests/AvaFileViewerTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaFileViewerTests/AvaFileViewerTests.csproj`
- Target: `net10.0-windows`; WPF: `true`.

```xml
10: <Compile Include="../../Ava/Core/*.cs" LinkBase="Core" />
11: <Compile Include="../../Ava/Views/AvaQuantityRunWindow.cs" Link="Views/AvaQuantityRunWindow.cs" />
12: <Compile Include="../../Ava/Views/LvX82ViewerWindow.cs" Link="Views/LvX82ViewerWindow.cs" />
13: <Compile Include="../../Ava/Views/X31FileViewerWindow.cs" Link="Views/X31FileViewerWindow.cs" Condition="Exists('../../Ava/Views/X31FileViewerWindow.cs')" />
14: <Compile Include="../../Ava/Views/AvaFileViewerSession.cs" Link="Views/AvaFileViewerSession.cs" Condition="Exists('../../Ava/Views/AvaFileViewerSession.cs')" />
```

### tests/AvaFormulaTests/AvaFormulaTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaFormulaTests/AvaFormulaTests.csproj`
- Target: `net10.0`; WPF: `false`.

```xml
9: <Compile Include="../../Ava/Core/QuantityFormula.cs" Link="Core/QuantityFormula.cs" />
10: <Compile Include="../../Ava/Core/UnitCatalog.cs" Link="Core/UnitCatalog.cs" />
```

### tests/AvaGroupedUiTests/AvaGroupedUiTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaGroupedUiTests/AvaGroupedUiTests.csproj`
- Target: `net10.0-windows`; WPF: `true`.

```xml
3: <ItemGroup><Compile Include="../../Ava/**/*.cs" Exclude="../../Ava/Revit/**/*.cs" LinkBase="Ava" /></ItemGroup>
```

### tests/AvaIndependentPositionUiTests/AvaIndependentPositionUiTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaIndependentPositionUiTests/AvaIndependentPositionUiTests.csproj`
- Target: `net10.0-windows`; WPF: `true`.

```xml
9: <ItemGroup><Compile Include="../../Ava/**/*.cs" Exclude="../../Ava/Revit/**/*.cs" LinkBase="Ava" /></ItemGroup>
```

### tests/AvaIndependentQuantityTests/AvaIndependentQuantityTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaIndependentQuantityTests/AvaIndependentQuantityTests.csproj`
- Target: `net10.0`; WPF: `false`.

```xml
8: <ItemGroup><Compile Include="../../Ava/Core/**/*.cs" LinkBase="Core" /></ItemGroup>
```

### tests/AvaLvEditorUiTests/AvaLvEditorUiTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaLvEditorUiTests/AvaLvEditorUiTests.csproj`
- Target: `net10.0-windows`; WPF: `true`.

```xml
9: <ItemGroup><Compile Include="../../Ava/**/*.cs" Exclude="../../Ava/Revit/**/*.cs" LinkBase="Ava" /></ItemGroup>
```

### tests/AvaMappingGroupTests/AvaMappingGroupTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaMappingGroupTests/AvaMappingGroupTests.csproj`
- Target: `net10.0`; WPF: `false`.

```xml
6: <ItemGroup><Compile Include="../../Ava/Core/*.cs" LinkBase="Core" /></ItemGroup>
```

### tests/AvaMappingPickerUiTests/AvaMappingPickerUiTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaMappingPickerUiTests/AvaMappingPickerUiTests.csproj`
- Target: `net10.0-windows`; WPF: `true`.

```xml
9: <ItemGroup><Compile Include="../../Ava/**/*.cs" Exclude="../../Ava/Revit/**/*.cs" LinkBase="Ava" /></ItemGroup>
```

### tests/AvaQuantityHostWiringTests/AvaQuantityHostWiringTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaQuantityHostWiringTests/AvaQuantityHostWiringTests.csproj`
- Target: `net10.0`; WPF: `false`.

```xml
4: <Reference Include="Microsoft.CodeAnalysis" HintPath="$(MSBuildSDKsPath)/../Roslyn/bincore/Microsoft.CodeAnalysis.dll" Private="true" />
5: <Reference Include="Microsoft.CodeAnalysis.CSharp" HintPath="$(MSBuildSDKsPath)/../Roslyn/bincore/Microsoft.CodeAnalysis.CSharp.dll" Private="true" />
```

### tests/AvaQuantityPresentationTests/AvaQuantityPresentationTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaQuantityPresentationTests/AvaQuantityPresentationTests.csproj`
- Target: `net10.0`; WPF: `false`.

```xml
10: <Compile Include="../../Ava/Core/AvaQuantityViewSettings.cs" Link="Core/AvaQuantityViewSettings.cs" Condition="Exists('../../Ava/Core/AvaQuantityViewSettings.cs')" />
11: <Compile Include="../../Ava/Core/AvaQuantityDisplay.cs" Link="Core/AvaQuantityDisplay.cs" Condition="Exists('../../Ava/Core/AvaQuantityDisplay.cs')" />
12: <Compile Include="../../Ava/Core/AvaQuantityTable.cs" Link="Core/AvaQuantityTable.cs" Condition="Exists('../../Ava/Core/AvaQuantityTable.cs')" />
13: <Compile Include="../../Ava/Core/AvaQuantityXlsxWriter.cs" Link="Core/AvaQuantityXlsxWriter.cs" Condition="Exists('../../Ava/Core/AvaQuantityXlsxWriter.cs')" />
14: <Compile Include="../../Ava/Core/AvaExportWindows.cs" Link="Core/AvaExportWindows.cs" Condition="Exists('../../Ava/Core/AvaExportWindows.cs')" />
15: <Compile Include="../../Ava/Core/AvaExportDestination.cs" Link="Core/AvaExportDestination.cs" Condition="Exists('../../Ava/Core/AvaExportDestination.cs')" />
```

### tests/AvaQuantitySettingsTests/ApiCompile/AvaQuantitySettingsApiCompile.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaQuantitySettingsTests/ApiCompile/AvaQuantitySettingsApiCompile.csproj`
- Target: `net8.0-windows`; WPF: `true`.

```xml
11: <PackageReference Include="Autodesk.Revit.SDK" Version="[2026.0.0.9999]" GeneratePathProperty="true" ExcludeAssets="all" PrivateAssets="all" />
12: <Reference Include="RevitAPI"><HintPath>$(PkgAutodesk_Revit_SDK)/ref/net8.0/RevitAPI.dll</HintPath><Private>false</Private></Reference>
13: <Reference Include="RevitAPIUI"><HintPath>$(PkgAutodesk_Revit_SDK)/ref/net8.0/RevitAPIUI.dll</HintPath><Private>false</Private></Reference>
14: <Compile Include="../../../Ava/Core/AvaQuantityViewSettings.cs" Link="AvaQuantityViewSettings.cs" />
15: <Compile Include="../../../Ava/Revit/AvaQuantityViewSettingsStorage.cs" Link="AvaQuantityViewSettingsStorage.cs" />
16: <Compile Include="../../../Ava/Revit/AvaQuantityViewSettingsSession.cs" Link="AvaQuantityViewSettingsSession.cs" />
17: <Compile Include="../../../Ava/Revit/X31ReviewTransactionRecovery.cs" Link="X31ReviewTransactionRecovery.cs" />
```

### tests/AvaQuantitySettingsTests/AvaQuantitySettingsTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaQuantitySettingsTests/AvaQuantitySettingsTests.csproj`
- Target: `net8.0`; WPF: `false`.

```xml
8: <Compile Remove="ApiCompile/**" />
9: <Compile Include="../../Ava/Core/AvaQuantityViewSettings.cs" Link="AvaQuantityViewSettings.cs" />
10: <Compile Include="../../Ava/Revit/AvaQuantityViewSettingsStorage.cs" Link="AvaQuantityViewSettingsStorage.cs" />
11: <Compile Include="../../Ava/Revit/AvaQuantityViewSettingsSession.cs" Link="AvaQuantityViewSettingsSession.cs" Condition="Exists('../../Ava/Revit/AvaQuantityViewSettingsSession.cs')" />
12: <Compile Include="../../Ava/Revit/X31ReviewTransactionRecovery.cs" Link="X31ReviewTransactionRecovery.cs" />
```

### tests/AvaRevitReaderTests/AvaRevitReaderTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaRevitReaderTests/AvaRevitReaderTests.csproj`
- Target: `net8.0`; WPF: `false`.

```xml
4: <Compile Include="../../Ava/Core/*.cs" Link="Core/%(Filename)%(Extension)" />
5: <Compile Include="../../Ava/Revit/RevitQuantityReader.cs" Link="RevitQuantityReader.cs" />
6: <Compile Include="../../Ava/Revit/AvaPhysicalModelCandidates.cs" Link="AvaPhysicalModelCandidates.cs" />
7: <Compile Include="../../Ava/Revit/RevitUnitCatalog.cs" Link="RevitUnitCatalog.cs" />
```

### tests/AvaRibbonTests/AvaRibbonTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaRibbonTests/AvaRibbonTests.csproj`
- Target: `net10.0`; WPF: `false`.

```xml
9: <Compile Include="..\..\Commands\AvaTemplateCommand.cs" Link="AvaTemplateCommand.cs" />
10: <Compile Include="..\..\Ava\Revit\AvaTemplateWindowHost.cs" Link="AvaTemplateWindowHost.cs" />
```

### tests/AvaTakeoffCommandTests/AvaTakeoffCommandTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaTakeoffCommandTests/AvaTakeoffCommandTests.csproj`
- Target: `net8.0`; WPF: `false`.

```xml
1: <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup><ItemGroup><Compile Include="../../Ava/Core/*.cs" Link="Core/%(Filename)%(Extension)" /><Compile Include="../../Ava/Revit/RevitQuantityReader.cs" Link="RevitQuantityReader.cs" /><Compile Include="../../Ava/Revit/AvaPhysicalModelCandidates.cs" Link="AvaPhysicalModelCandidates.cs" /><Compile Include="../../Commands/AvaQuantityTakeoffCommand.cs" Link="AvaQuantityTakeoffCommand.cs" /><Compile Include="../AvaRevitReaderTests/RevitDoubles.cs" Link="RevitDoubles.cs" /><Compile Include="../AvaRevitReaderTests/SpatialDoubles.cs" Link="SpatialDoubles.cs" /></ItemGroup></Project>
```

### tests/AvaTakeoffTests/AvaTakeoffTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaTakeoffTests/AvaTakeoffTests.csproj`
- Target: `net10.0`; WPF: `false`.

```xml
10: <Compile Include="../../Ava/Core/AvaTemplate.cs" Link="Core/AvaTemplate.cs" />
11: <Compile Include="../../Ava/Core/CatalogReaders.cs" Link="Core/CatalogReaders.cs" />
12: <Compile Include="../../Ava/Core/TemplateValidation.cs" Link="Core/TemplateValidation.cs" />
13: <Compile Include="../../Ava/Core/BuiltInParameterCatalog.cs" Link="Core/BuiltInParameterCatalog.cs" />
14: <Compile Include="../../Ava/Core/TemplateEditor.cs" Link="Core/TemplateEditor.cs" />
15: <Compile Include="../../Ava/Core/TemplateJson.cs" Link="Core/TemplateJson.cs" />
16: <Compile Include="../../Ava/Core/QuantityFormula.cs" Link="Core/QuantityFormula.cs" />
17: <Compile Include="../../Ava/Core/UnitCatalog.cs" Link="Core/UnitCatalog.cs" />
18: <Compile Include="../../Ava/Core/QuantityTakeoff.cs" Link="Core/QuantityTakeoff.cs" Condition="Exists('../../Ava/Core/QuantityTakeoff.cs')" />
19: <Compile Include="../../Ava/Core/AvaQuantityRun.cs" Link="Core/AvaQuantityRun.cs" Condition="Exists('../../Ava/Core/AvaQuantityRun.cs')" />
20: <Compile Include="../../Ava/Core/AvaQuantityRunFactory.cs" Link="Core/AvaQuantityRunFactory.cs" Condition="Exists('../../Ava/Core/AvaQuantityRunFactory.cs')" />
21: <Compile Include="../../Ava/Core/BgkReferenceTransfer.cs" Link="Core/BgkReferenceTransfer.cs" Condition="Exists('../../Ava/Core/BgkReferenceTransfer.cs')" />
```

### tests/AvaTemplateTests/AvaTemplateTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaTemplateTests/AvaTemplateTests.csproj`
- Target: `net10.0-windows`; WPF: `true`.

```xml
10: <Compile Include="../../Ava/**/*.cs" Exclude="../../Ava/Revit/**/*.cs" LinkBase="Ava" />
11: <Compile Include="../../Models/Baugruppe.cs" Link="ManagerModel/Baugruppe.cs" />
12: <Compile Include="../../Models/Typmarkierung.cs" Link="ManagerModel/Typmarkierung.cs" />
13: <Compile Include="../../ViewModels/ViewModelBase.cs" Link="ManagerModel/ViewModelBase.cs" />
```

### tests/AvaWorkspaceTests/AvaWorkspaceTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaWorkspaceTests/AvaWorkspaceTests.csproj`
- Target: `net8.0-windows`; WPF: `true`.

```xml
3: <ItemGroup><Compile Include="../../Ava/Core/**/*.cs" LinkBase="Ava/Core" /><Compile Include="../../Ava/Views/**/*.cs" LinkBase="Ava/Views" /></ItemGroup>
4: <ItemGroup><Compile Include="../../Views/WpfOwner.cs" Link="WpfOwner.cs" /></ItemGroup>
```

### tests/AvaX31ReviewCommandTests/AvaX31ReviewCommandTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaX31ReviewCommandTests/AvaX31ReviewCommandTests.csproj`
- Target: `net10.0-windows`; WPF: `true`.

```xml
11: <Compile Include="../../Ava/Core/AvaQuantityRun.cs" Link="AvaQuantityRun.cs" />
12: <Compile Include="../../Ava/Core/AvaQuantityViewSettings.cs" Link="AvaQuantityViewSettings.cs" />
13: <Compile Include="../../Ava/Core/AvaQuantityDisplay.cs" Link="AvaQuantityDisplay.cs" />
14: <Compile Include="../../Ava/Core/AvaQuantityTable.cs" Link="AvaQuantityTable.cs" />
15: <Compile Include="../../Ava/Views/AvaQuantityRunWindow.cs" Link="AvaQuantityRunWindow.cs" />
16: <Compile Include="../../Ava/Core/X31ReviewReader.cs" Link="X31ReviewReader.cs" />
17: <Compile Include="../../Ava/Core/X31ElementSelectionPlanner.cs" Link="X31ElementSelectionPlanner.cs" />
18: <Compile Include="../../Ava/Views/X31ReviewWindow.cs" Link="X31ReviewWindow.cs" />
19: <Compile Include="../../Ava/Revit/X31ReviewViewCandidates.cs" Link="X31ReviewViewCandidates.cs" />
20: <Compile Include="../../Ava/Revit/AvaPhysicalModelCandidates.cs" Link="AvaPhysicalModelCandidates.cs" />
21: <Compile Include="../../Ava/Revit/X31ReviewTransactionRecovery.cs" Link="X31ReviewTransactionRecovery.cs" />
22: <Compile Include="../AvaRevitReaderTests/RevitDoubles.cs" Link="RevitDoubles.cs" />
23: <Compile Include="../AvaRevitReaderTests/SpatialDoubles.cs" Link="SpatialDoubles.cs" />
```

### tests/AvaX31ReviewReaderTests/AvaX31ReviewReaderTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaX31ReviewReaderTests/AvaX31ReviewReaderTests.csproj`
- Target: `net10.0`; WPF: `false`.

```xml
8: <Compile Include="../../Ava/Core/X31ReviewReader.cs" Link="Core/X31ReviewReader.cs" />
```

### tests/AvaX31Tests/AvaX31Tests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AvaX31Tests/AvaX31Tests.csproj`
- Target: `net10.0`; WPF: `false`.

```xml
7: <Compile Include="../../Ava/Core/AvaTemplate.cs" Link="Core/AvaTemplate.cs" />
8: <Compile Include="../../Ava/Core/CatalogReaders.cs" Link="Core/CatalogReaders.cs" />
9: <Compile Include="../../Ava/Core/TemplateJson.cs" Link="Core/TemplateJson.cs" />
10: <Compile Include="../../Ava/Core/TemplateValidation.cs" Link="Core/TemplateValidation.cs" />
11: <Compile Include="../../Ava/Core/BuiltInParameterCatalog.cs" Link="Core/BuiltInParameterCatalog.cs" />
12: <Compile Include="../../Ava/Core/TemplateEditor.cs" Link="Core/TemplateEditor.cs" />
13: <Compile Include="../../Ava/Core/QuantityFormula.cs" Link="Core/QuantityFormula.cs" />
14: <Compile Include="../../Ava/Core/UnitCatalog.cs" Link="Core/UnitCatalog.cs" />
15: <Compile Include="../../Ava/Core/QuantityTakeoff.cs" Link="Core/QuantityTakeoff.cs" />
16: <Compile Include="../../Ava/Core/AvaQuantityRun.cs" Link="Core/AvaQuantityRun.cs" />
17: <Compile Include="../../Ava/Core/AvaExportDestination.cs" Link="Core/AvaExportDestination.cs" />
18: <Compile Include="../../Ava/Core/AvaExportWindows.cs" Link="Core/AvaExportWindows.cs" />
19: <Compile Include="../../Ava/Core/AvaQuantityTable.cs" Link="Core/AvaQuantityTable.cs" />
20: <Compile Include="../../Ava/Core/AvaQuantityDisplay.cs" Link="Core/AvaQuantityDisplay.cs" />
21: <Compile Include="../../Ava/Core/AvaQuantityXlsxWriter.cs" Link="Core/AvaQuantityXlsxWriter.cs" />
22: <Compile Include="../../Ava/Core/AvaQuantityRunExport.cs" Link="Core/AvaQuantityRunExport.cs" />
23: <Compile Include="../../Ava/Core/X31Writer*.cs" LinkBase="Core" />
24: <Compile Include="../../Ava/Core/X82QuantityWriter.cs" Link="Core/X82QuantityWriter.cs" />
25: <Compile Include="../../Ava/Core/X31ReviewReader.cs" Link="Core/X31ReviewReader.cs" />
26: <Compile Include="../../Ava/Core/X31ElementSelectionPlanner.cs" Link="Core/X31ElementSelectionPlanner.cs" />
```

### tests/AxialEnvelopeProfileTests/AxialEnvelopeProfileTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/AxialEnvelopeProfileTests/AxialEnvelopeProfileTests.csproj`
- Target: `net8.0`; WPF: `false`.

```xml
9: <Compile Include="../../Core/AxialEnvelopeProfile.cs" Link="AxialEnvelopeProfile.cs" />
10: <Compile Include="../../Core/AxialLoopCoverage.cs" Link="AxialLoopCoverage.cs" />
```

### tests/BaseIsolationTests/BaseIsolationTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/BaseIsolationTests/BaseIsolationTests.csproj`
- Target: `net8.0`; WPF: `false`.
- No explicit assembly/package/project references or external Compile/Page links; SDK default local sources only.

### tests/Bgk3DTextTests/Bgk3DTextTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/Bgk3DTextTests/Bgk3DTextTests.csproj`
- Target: `net8.0`; WPF: `false`.

```xml
9: <Compile Include="..\..\Core\Bgk3DTextSpec.cs" Link="Bgk3DTextSpec.cs" />
10: <Compile Include="..\..\Core\Bgk3DTextBatch.cs" Link="Bgk3DTextBatch.cs" />
11: <Compile Include="..\..\Core\BgkSelectionSnapshot.cs" Link="BgkSelectionSnapshot.cs" />
```

### tests/BgkBulkSelectionTests/BgkBulkSelectionTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/BgkBulkSelectionTests/BgkBulkSelectionTests.csproj`
- Target: `net10.0-windows`; WPF: `true`.

```xml
10: <Compile Include="..\..\Core\BgkTypeBulkSelection.cs" Link="BgkTypeBulkSelection.cs" />
```

### tests/BgkProtectionTests/BgkProtectionTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/BgkProtectionTests/BgkProtectionTests.csproj`
- Target: `net8.0`; WPF: `false`.

```xml
9: <Compile Include="..\..\Models\GroundModelAxis.cs" Link="GroundModelAxis.cs" />
10: <Compile Include="..\..\ViewModels\ViewModelBase.cs" Link="ViewModelBase.cs" />
11: <Compile Include="..\..\Models\Baugruppe.cs" Link="Baugruppe.cs" />
12: <Compile Include="..\..\Models\Typmarkierung.cs" Link="Typmarkierung.cs" />
13: <Compile Include="..\..\Core\BgkNodeProtection.cs" Link="BgkNodeProtection.cs" />
```

### tests/BgkReferenceImportTests/BgkReferenceImportTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/BgkReferenceImportTests/BgkReferenceImportTests.csproj`
- Target: `net8.0-windows`; WPF: `true`.

```xml
10: <Compile Include="..\..\Ava\Core\BgkReferenceTransfer.cs" Link="BgkReferenceTransfer.cs" />
11: <Compile Include="..\..\Ava\Core\AvaExportDestination.cs" Link="AvaExportDestination.cs" />
12: <Compile Include="..\..\Ava\Core\AvaExportWindows.cs" Link="AvaExportWindows.cs" />
13: <Compile Include="..\..\Core\BgkReferenceImportWriter.cs" Link="BgkReferenceImportWriter.cs" />
14: <Compile Include="..\..\Ava\Revit\X31ReviewTransactionRecovery.cs" Link="X31ReviewTransactionRecovery.cs" />
15: <Compile Include="..\..\Commands\BgkTransferFromReferenceCommand.cs" Link="BgkTransferFromReferenceCommand.cs" />
16: <Compile Include="..\..\Core\BgkReferenceImportSession.cs" Link="BgkReferenceImportSession.cs" />
17: <Compile Include="..\..\Core\BgkClearSelectionSession.cs" Link="BgkClearSelectionSession.cs" />
18: <Compile Include="..\AvaTakeoffTests\BgkReferenceTransferTests.cs" Link="BgkReferenceTransferTests.cs" />
```

### tests/ClosedTriangleShellTests/ClosedTriangleShellTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/ClosedTriangleShellTests/ClosedTriangleShellTests.csproj`
- Target: `net8.0`; WPF: `false`.

```xml
9: <Compile Include="../../Core/FaceIntersectionMath.cs" Link="FaceIntersectionMath.cs" />
10: <Compile Include="../../Core/ClosedTriangleShell.cs" Link="ClosedTriangleShell.cs" />
11: <Compile Include="../../Core/ExactSelectedSolidFaces.cs" Link="ExactSelectedSolidFaces.cs" />
```

### tests/CompoundLayerSeparationTests/CompoundLayerSeparationTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/CompoundLayerSeparationTests/CompoundLayerSeparationTests.csproj`
- Target: `net8.0`; WPF: `false`.

```xml
9: <Compile Include="../../Core/CompoundLayerLayout.cs" Link="CompoundLayerLayout.cs" />
10: <Compile Include="../../Core/CompoundLayerSeparationException.cs" Link="CompoundLayerSeparationException.cs" />
11: <Compile Include="../../Core/CompoundLayerSlabProfile.cs" Link="CompoundLayerSlabProfile.cs" />
```

### tests/FaceIntersectionMathTests/FaceIntersectionMathTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/FaceIntersectionMathTests/FaceIntersectionMathTests.csproj`
- Target: `net8.0`; WPF: `false`.

```xml
9: <Compile Include="../../Core/FaceIntersectionMath.cs" Link="FaceIntersectionMath.cs" />
```

### tests/FileDialogFilterTests/FileDialogFilterTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/FileDialogFilterTests/FileDialogFilterTests.csproj`
- Target: `net10.0-windows`; WPF: `true`.

```xml
11: <Reference Include="Microsoft.CodeAnalysis">
14: <Reference Include="Microsoft.CodeAnalysis.CSharp">
```
- Roslyn HintPaths: lines 12 and 15 = `$(MSBuildBinPath)/Roslyn/bincore/Microsoft.CodeAnalysis[.CSharp].dll`.

### tests/RuntimeCompatibilityTests/Net8Smoke/Net8Smoke.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/RuntimeCompatibilityTests/Net8Smoke/Net8Smoke.csproj`
- Target: `net8.0-windows`; WPF: `true`.

```xml
14: <Compile Include="../../../Ava/Core/*.cs" LinkBase="Ava/Core" />
15: <Compile Include="../../../Ava/Views/*.cs" LinkBase="Ava/Views" />
19: <Reference Include="BIMassist">
```
- Lines 13–16 are conditional source mode; lines 17–23 are conditional production mode, HintPath at line 20 and Private=true at line 21.

### tests/RuntimeCompatibilityTests/RuntimeCompatibilityTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/RuntimeCompatibilityTests/RuntimeCompatibilityTests.csproj`
- Target: `net10.0`; WPF: `false`.

```xml
9: <ItemGroup><Compile Remove="Net8Smoke/**/*.cs" /></ItemGroup>
```

### tests/SelectedGeometryFamilyTests/SelectedGeometryFamilyTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/SelectedGeometryFamilyTests/SelectedGeometryFamilyTests.csproj`
- Target: `net8.0`; WPF: `false`.

```xml
9: <Compile Include="../../Core/FamilyGeometryTools.cs" Link="FamilyGeometryTools.cs" />
10: <Compile Include="../../Core/SelectedFamilyGeometry.cs" Link="SelectedFamilyGeometry.cs" />
11: <Compile Include="../../Core/SelectedGeometryPart.cs" Link="SelectedGeometryPart.cs" />
```

### tests/SheetSectionVisibilityTests/SheetSectionVisibilityTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/SheetSectionVisibilityTests/SheetSectionVisibilityTests.csproj`
- Target: `net8.0`; WPF: `false`.

```xml
9: <Compile Include="../../Core/SheetSectionVisibilityPolicy.cs" Link="SheetSectionVisibilityPolicy.cs" />
```

### tests/SnapshotSortTests/SnapshotSortTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/SnapshotSortTests/SnapshotSortTests.csproj`
- Target: `net10.0-windows`; WPF: `true`.

```xml
10: <Compile Include="..\..\Core\SnapshotListSorting.cs" Link="SnapshotListSorting.cs" />
```

### tests/SurfaceEnclosureCommandTests/SurfaceEnclosureCommandTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/SurfaceEnclosureCommandTests/SurfaceEnclosureCommandTests.csproj`
- Target: `net8.0`; WPF: `false`.
- No explicit assembly/package/project references or external Compile/Page links; SDK default local sources only.

### tests/SurfaceEnclosureFamilyTests/SurfaceEnclosureFamilyTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/SurfaceEnclosureFamilyTests/SurfaceEnclosureFamilyTests.csproj`
- Target: `net8.0`; WPF: `false`.
- No explicit assembly/package/project references or external Compile/Page links; SDK default local sources only.

### tests/SurfaceEnclosureGeometryTests/SurfaceEnclosureGeometryTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/SurfaceEnclosureGeometryTests/SurfaceEnclosureGeometryTests.csproj`
- Target: `net8.0`; WPF: `false`.
- No explicit assembly/package/project references or external Compile/Page links; SDK default local sources only.

### tests/VoidGeometryFamilyTests/VoidGeometryFamilyTests.csproj

- Full path: `C:/Users/wesch/source/repos/BIMassist-ui-kit/tests/VoidGeometryFamilyTests/VoidGeometryFamilyTests.csproj`
- Target: `net8.0`; WPF: `false`.
- No explicit assembly/package/project references or external Compile/Page links; SDK default local sources only.

## Appendix B — tracked build/solution files outside .csproj

- `BIMassist.sln:6-7`: one production project; Debug/Release x64 mappings at lines 9–17.
- `BIMassist.Base.slnf:2-6`: same production project filter only.
- `tests/AvaX31ReviewCommandTests/Directory.Build.targets:1-6`: local AVA_X31_API_DOUBLES constant.
- `Properties/launchSettings.json:3-5`: existing developer launch profile starts `C:/Program Files/Autodesk/Revit 2026/Revit.exe`; no Gallery/developer action.
- `BIMassist.addin:3-7`, `App.config:1-63`: manifest and legacy settings defaults described above.
