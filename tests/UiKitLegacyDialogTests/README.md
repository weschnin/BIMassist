# Legacy native WPF dialog checks

Run from the repository root with the existing isolated-desktop runner:

```bash
python C:/Users/wesch/AppData/Local/hermes/cache/scratch/bimassist_isolated_release_tests.py UiKitLegacyDialogTests SurfaceEnclosureCommandTests SelectedGeometryFamilyTests VoidGeometryFamilyTests
```

The executable refuses to open any window unless its thread desktop name starts with `BIMassistQA_`. The runner creates an unswitched Win32 desktop, isolates both AVA settings files in a fresh scratch directory, verifies the real workspace hash before/after, bounds execution time, and retains per-project logs. Do not run these interactive tests directly on the user's desktop.

## Coverage and boundaries

- Source-linked production `Info`, `LegacyPrompt` and pipe-options WPF windows, not fake dialog implementations; no Revit references and no packages.
- Both `de-DE` and `en-US`, Dark and Light themes; native HWND ownership; unchanged prompt defaults and verbatim text results; actual modal acceptance, cancel, title-bar close and routed Escape key input; modeless `Info.Show()`/close and author/version/contact text.
- Pipe defaults (100 mm, 0 cm, conversion checked), first-choice selection, immutable scalar choice snapshots, IDs exceeding 32 bits, changed choices/values, both inclusive maxima, invalid text/ranges/missing choices, rejection followed by correction or cancellation, and old 1 mm / 10 cm spinner increments.
- Invalid-submission drivers assert that the modal remains visible and has no result. Every successful-submission driver asserts that it closed; failures close the test-owned window so `ShowDialog` can unwind.
- Source assertions verify all nine prompt callers supply the existing `uiapp.MainWindowHandle`, and that Revit collection/unit conversion remains in the pipe command adapter. This is wiring evidence, not execution of Revit geometry/transactions.
- Dialog actions use dynamic `PrimaryButton`/`SecondaryButton` references and the real ThemeService. Effective style-dictionary integration is owned by the shared kit tests; this harness verifies dynamic style references and active background tokens, not the entire kit style inventory.

## Production integration owned by the parent

`Info` is now `System.Windows.Window`, not a WinForms `Form`. Its old `.Show()` callers still work. Shutdown must close it in the WPF window loop; do not retain an `Info` type test in `System.Windows.Forms.Application.OpenForms`. `Info.Designer.cs` was deleted; the unused historical `Info.resx` was left outside this task's ownership. No App.cs or production project edits are made here.

## Keep geometry harnesses non-WPF

The existing `SelectedGeometryFamilyTests`, `VoidGeometryFamilyTests` and `SurfaceEnclosureCommandTests` are net8.0 non-WPF harnesses. Inspection found no direct source links to the seven changed command classes: those tests source-inspect the relevant commands and otherwise link geometry/services. Only SurfaceEnclosureCommandTests' obsolete InputBox naming-seam assertion changes to `BIMassist.UI.LegacyDialogs.LegacyPrompt.Show(`; validation-before-naming ordering remains asserted. None currently needs a WPF reference or prompt stub.

If a non-WPF geometry harness later source-links one of these commands, provide a test-only `BIMassist.UI.LegacyDialogs.LegacyPrompt.Show` stub (matching the 3-argument and native-owner overloads), or move command wiring to a separate WPF harness with the real UI source links. Do not add WPF to geometry-only tests merely to satisfy the prompt dependency. Real dialogs must continue to be exercised here, rather than treating stubbed geometry tests as UI proof.
