# UiKitGalleryTests

Pure, source-linked `net8.0-windows` WPF executable; no Autodesk references, Revit process, model files or AVA settings are required. Reuses the existing `Helpers/RelayCommand.cs` rather than introducing a second command implementation.

## Run safely

From `C:/Users/wesch/source/repos/BIMassist-ui-kit`, run:

```bash
python "C:/Users/wesch/AppData/Local/hermes/cache/scratch/bimassist_isolated_release_tests.py" UiKitGalleryTests
```

The existing runner creates an **unswitched private Windows desktop**, redirects both AVA settings paths and temp output to fresh scratch directories, and verifies the caller desktop and real workspace settings remain unchanged. Do not run these modal-window tests on the user's visible desktop. No production build is issued by this project or this command.

`status.log` and `UiKitGalleryTests.log` are written under the runner's printed `logs=` directory. PNGs are actual WPF `RenderTargetBitmap` output under `gallery-renders/`, not fabricated screenshots. They do not include the native non-client caption. Synthetic 125/150/200% render DPI plus normal/minimum DIP window layouts do **not** substitute for live multi-monitor Windows DPI acceptance.

During parallel UI-kit development the gallery fixture may explicitly merge compiled dictionaries that the parent has not yet merged into `DesignSystem.xaml`. The log reports the number as `Pending root dictionary test-fixture merges=N`. This does not change production resources. After the parent's final dictionary merge, this must be zero; rerun then for the exact production resource tree.

## Coverage

- Numeric invalid/nonfinite/range rejection, last-valid preservation, actual editor focus-loss route, decimal-comma culture and accessible editor names.
- Bindable navigation/items/content and pane collapse; eight gallery routes constructed and laid out.
- Four dashboard metric cards; deterministic mock-only analysis; edit invalidation; included rows; CSV quoting and invalid-data export guards.
- Actual ThemeSelector → ThemeService switch and reversible dynamic window background.
- Native search clear/filter, radio grouping and toggle state; label-to-editor focus targets.
- Native DataGrid header `OnClick` sorting path (not active-desktop UIA), edit/commit/model binding, copy command and virtualization configuration.
- Owned modal confirmation accept/cancel and message close through real button handlers on the isolated desktop.
- All gallery routes in both themes; dashboard minimum DIP layout, expanded/collapsed navigation, and scaled PNG rendering.
- Static source check of the developer-only About branch before normal About work, using the existing WpfOwner seam. This is **not live Revit verification**.

## Intentional boundaries

The export button prepares an in-memory CSV, opens an owned preview/consent dialog, then opens a native SaveFileDialog only after explicit consent. Filesystem writing occurs only after the user chooses the output path. Tests validate the snapshot/escaping/validation logic but do not drive a real save picker, write a user export file, use the system clipboard, or claim a live host command was exercised.

Gallery entry: set `BIMASSIST_UI_GALLERY=1` in the Revit process environment and invoke the existing About command. Other values preserve its ordinary About behavior. The gallery retains the OS title bar and adds no ribbon button.
