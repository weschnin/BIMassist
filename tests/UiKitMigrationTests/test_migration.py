"""Static source wiring gates, not a substitute for WPF/host runtime tests.
Run: python tests/UiKitMigrationTests/test_migration.py
"""
import json
from pathlib import Path
import re
import unittest
import xml.etree.ElementTree as ET

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
INVENTORY = json.loads((HERE / "coverage.json").read_text(encoding="utf-8"))
COVERAGE = INVENTORY["surfaces"]

class MigrationCoverage(unittest.TestCase):
    def test_legacy_dialog_boundary_records_current_migration(self):
        boundaries = INVENTORY["boundaries"]
        self.assertEqual(0, boundaries["remaining_winforms_forms"])
        self.assertEqual(0, boundaries["remaining_visual_basic_input_boxes"])
        self.assertEqual(9, boundaries["migrated_wpf_prompt_call_sites"])
        self.assertEqual(32, boundaries["current_wpf_named_window_classes"])
        self.assertEqual(1, boundaries["current_embedded_ava_panes"])

    def test_inventory_covers_every_existing_root(self):
        self.assertEqual(38, len(COVERAGE))
        self.assertEqual(38, len({r["surface"] for r in COVERAGE}))
        declared = set()
        ava_panes = set()
        for path in (ROOT / "Ava/Views").glob("*.cs"):
            source = path.read_text(encoding="utf-8-sig")
            declared.update(re.findall(r"class (\w+)\s*:\s*Window\b", source))
            ava_panes.update(re.findall(r"class (\w+)\s*:\s*UserControl\b", source))
        self.assertEqual(ava_panes, {r["surface"] for r in COVERAGE if r["kind"] == "embedded-pane"})
        for path in [ROOT / "Info.cs", *(ROOT / "UI/LegacyDialogs").glob("*.cs")]:
            declared.update(re.findall(r"class (\w+)\s*:\s*Window\b", path.read_text(encoding="utf-8-sig")))
        for path in (ROOT / "Views").glob("*.xaml"):
            x = ET.parse(path).getroot()
            declared.add(x.attrib["{http://schemas.microsoft.com/winfx/2006/xaml}Class"].split(".")[-1])
        self.assertEqual(declared, {r["surface"] for r in COVERAGE if r["kind"] not in {"ad-hoc-window", "embedded-pane"}})

    def test_every_constructor_and_ad_hoc_root_attaches_local_theme(self):
        for record in COVERAGE:
            with self.subTest(surface=record["surface"]):
                source = (ROOT / record["path"]).read_text(encoding="utf-8-sig")
                if record["kind"] == "ad-hoc-window":
                    # Scope to the root construction, excluding earlier call sites.
                    pattern = r"var " + record["root"] + r" = new (?:System\.Windows\.)?Window\b"
                    match = re.search(pattern, source)
                    self.assertIsNotNone(match)
                    tail = source[match.end():]
                    self.assertRegex(tail[:tail.index(".Show", tail.index("};"))], r"ThemeService\.Apply\(" + record["root"] + r"\)")
                    continue
                if record["kind"] == "xaml-root":
                    self.assertRegex(source, r"InitializeComponent\(\);\s*(?:BIMassist\.UI\.Services\.)?ThemeService\.Apply\(this\);")
                elif record["kind"] == "legacy-dialog-window":
                    self.assertIn("LegacyDialogLayout.Initialize(this,", source)
                else:
                    constructors = re.findall(r"(?:public|private|internal)\s+" + record["surface"] + r"\s*\([^;]*?\)\s*(?::\s*this\([^;]*?\))?\s*\{", source, re.S)
                    self.assertTrue(constructors)
                    # Chained overloads delegate to the one actual root constructor.
                    bodies = re.findall(r"(?:public|private|internal)\s+" + record["surface"] + r"\s*\([^;{}:]*?\)\s*\{([^}]*)", source, re.S)
                    self.assertTrue(bodies)
                    for body in bodies:
                        self.assertRegex(body, r"ThemeService\.Apply\(this\);")

    def test_explicit_styles_compose_kit(self):
        expected = {
            "Ava/Views/AvaQuantityRunWindow.cs": ["Ui.DataGrid", "Ui.DataGridColumnHeader", "Ui.DataGridCell"],
            "Ava/Views/X31ReviewWindow.cs": ["Ui.DataGridRow", "Brush.AccentSubtle"],
            "Ava/Views/AvaTemplateWindow.cs": ["Ui.TextBlock"],
        }
        for path, keys in expected.items():
            source = (ROOT / path).read_text(encoding="utf-8-sig")
            for key in keys:
                self.assertIn(key, source, (path, key))
        for name in ["Hauptfenster", "MetadataUserControl", "BoreholeManagerWindow"]:
            source = (ROOT / "Views" / (name + ".xaml")).read_text(encoding="utf-8-sig")
            self.assertIn("/BIMassist;component/UI/DesignSystem/DesignSystem.xaml", source)
            self.assertIn("BasedOn=", source)
        metadata = (ROOT / "Views/MetadataUserControl.xaml").read_text(encoding="utf-8-sig")
        self.assertNotIn("<ControlTemplate", metadata)

    def test_decorative_brushes_are_dynamic_and_settings_exposes_theme(self):
        files = list((ROOT / "Ava/Views").glob("*.cs")) + list((ROOT / "Views").glob("*.xaml")) + list((ROOT / "Views").glob("*.xaml.cs"))
        for path in files:
            text = path.read_text(encoding="utf-8-sig")
            self.assertNotRegex(text, r"(?:WpfBrushes|Brushes)\.(?:DimGray|Gray|DarkRed|Firebrick|LemonChiffon|Gainsboro|LightGray|DarkGoldenrod)", str(path))
            self.assertNotRegex(text, r'(?:Foreground|Background|BorderBrush)="#[0-9A-Fa-f]+"', str(path))
        settings = (ROOT / "Views/Einstellungen.xaml.cs").read_text(encoding="utf-8-sig")
        self.assertIn("ThemeService.Current", settings)
        self.assertIn("ThemeService.TrySetTheme(", settings)
        self.assertIn("ThemeStatus.Visibility", settings)
        xaml = (ROOT / "Views/Einstellungen.xaml").read_text(encoding="utf-8-sig")
        self.assertIn('AutomationProperties.Name=', xaml)
        self.assertIn('x:Name="ThemeSelector"', xaml)

    def test_application_windows_and_file_pickers_are_native_wpf(self):
        vm = (ROOT / "ViewModels/MainViewModel.cs").read_text(encoding="utf-8-sig")
        self.assertNotIn("using System.Windows.Forms;", vm)
        self.assertIn("new Microsoft.Win32.OpenFileDialog", vm)
        self.assertIn("new Microsoft.Win32.SaveFileDialog", vm)
        self.assertGreaterEqual(vm.count("WpfOwner.ShowModeless(wnd, uiapp)"), 2)
        about = (ROOT / "Info.cs").read_text(encoding="utf-8-sig")
        self.assertIn("Info : Window", about)
        self.assertIn("LegacyDialogLayout.Initialize", about)
        pipe = (ROOT / "Commands/CreatePipePlaceholdersFromLinesCommand.cs").read_text(encoding="utf-8-sig")
        self.assertNotIn("System.Windows.Forms", pipe)
        self.assertNotIn("WF.Form", pipe)

if __name__ == "__main__":
    unittest.main(verbosity=2)
