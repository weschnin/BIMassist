# BIMassist: internes natives WPF-UI-Kit

## Ziel und Architektur

Das Kit liegt in `BIMassist.dll`, nicht in einer weiteren Assembly. Produktiv bleibt `net8.0-windows`/x64; WPF übernimmt Layout und Eingaben. Es gibt keine eigene `Application`, keine `App.xaml`, kein externes UI-/MVVM-Paket, keinen SVG-Renderer und keine zusätzlichen Schriften. Revit-Ribbon, Revit-TaskDialogs und native Windows-Dateidialoge liegen außerhalb der Theme-Grenze.

Die vollständige Ausgangsinventur steht in [UI-Kit-Inventory.md](UI-Kit-Inventory.md), die Projekt-/Referenzanalyse in [UI-Kit-Build-Analysis.md](UI-Kit-Build-Analysis.md), die Reihenfolge und Gates in [UI-Kit-Plan.md](UI-Kit-Plan.md). Diese beiden Inventare beschreiben ausdrücklich den ursprünglichen Stand 2026.1.92; sie sind keine Behauptung über bereits erfolgte Migrationen.

### Ressourcen

- `UI/DesignSystem/DesignSystem.xaml`: gemeinsame kompilierte Ressourcen und Styles.
- `UI/DesignSystem/Themes/Dark.xaml`, `Light.xaml`: identische Schlüssel für Farbwerte und Brushes.
- `UI/DesignSystem/Tokens/`: Typografie, Abstände, Maße, Eckenradien, kurze Animationszeiten.
- `UI/Services/ThemeService.cs`: lokale Anbindung und Themewechsel.
- `Properties/UiThemePreferences.cs`: Adapter an die bestehende `Properties.Settings`-Infrastruktur, ohne neue Konfigurationsbibliothek.
- `UI/DesignSystem/Styles/`: native und semantische Styles.
- `UI/DesignSystem/Icons/`: native Vektorgeometrien.
- `UI/Controls/`, `UI/Views/`, `UI/Gallery/`: wiederverwendbare Komponenten und reine Entwicklungsbeispiele.

Die WPF-SDK-`Page`-Buildaktion kompiliert die XAML-Dictionaries als BAML in die vorhandene `.g.resources` von BIMassist. Keine XAML-Datei wird beim Benutzer neben der DLL gesucht. Ressourcen-URIs im ThemeService verwenden die tatsächlich definierende Assembly, damit dieselben Quellen auch in den source-linked Regressionstests funktionieren.

## Tokens und Kontraste

`Color.<Name>` ist ein `Color`, `Brush.<Name>` ein `SolidColorBrush`. Die Namen umfassen Background, Surface, SurfaceElevated, SurfaceHover, SurfacePressed, Border, Accent, AccentHover, AccentPressed, AccentSecondary, AccentSubtle, TextPrimary, TextSecondary, TextMuted, TextDisabled, TextAccent, TextOnAccent, Success, Warning, Error und Information.

Themeabhängige Ressourcen immer über `DynamicResource` bzw. `SetResourceReference` verwenden. Unveränderliche Geometrien und definierte Typografiestyles können `StaticResource` verwenden. Eigene View-Farben oder `Brushes.Gray` umgehen das Designsystem und sind nicht als Standardgestaltung zulässig.

Die vorgegebenen Ausgangswerte wurden gezielt korrigiert und gegen die tatsächlich verwendeten Zustände geprüft:

- Dark TextDisabled: `#8F96A3` statt `#626873`; Light TextDisabled: `#6B7280` statt `#9CA3AF`.
- Dark TextMuted: `#A6ACB7`; Light TextMuted: `#596273` (jeweils mindestens 4,5:1 auf getesteten neutralen und gedrückten Flächen).
- Dark Information: `#6A98F8` statt `#5689F5` (4,90:1 auf SurfaceElevated).
- Dark AccentHover: `#2F6BE6` statt `#3474F4` (weiße Buttonbeschriftung ungefähr 4,81:1).
- `TextOnAccent` ist in beiden Themes weiß. `TextAccent` ist ein eigener, themeabhängiger Text-/Outline-Akzent: Dark `#8AAEFF`, Light `#1D4ED8`. Nicht `Accent` als kleingesetzten Text auf dunkler Fläche wiederverwenden.

Automatisierte Kontrasttests laden die kompilierten Produktionsdictionaries für beide Themes. Sie prüfen 22 relevante Text-/Flächenpaare einschließlich Elevated/Popup-, Hover-, Pressed- und ausgewählter Flächen, sekundärer/muted/statusbezogener Texte, `TextAccent` sowie weiße Beschriftung auf Accent/AccentHover/AccentPressed gegen mindestens 4,5:1. Disabled-Text wird separat auf neutraler Fläche geprüft; disabled Zustände werden nicht mit dem Normaltext-Grenzwert gleichgesetzt. Dekorative Trennlinien sind keine Textkontrastgarantie; sichtbarer Tastaturfokus und Statusbeschriftung müssen zusätzlich vorhanden sein. Systemischer High-Contrast-Modus und reale Monitore bleiben Bestandteil der manuellen Abnahme.

### Unveränderliche Ressourcen

- `Font.Family`: Segoe UI.
- `FontSize.Caption/Small/Body/BodyStrong/Subtitle/Heading/Title/Display`: 11/12/13/13/15/20/24/32 DIP; entsprechende `Typography.*`-Styles für TextBlock.
- `Spacing.4/8/12/16/20/24/32/48`: double; `Padding.<Zahl>`: Thickness; `Margin.Bottom.<Zahl>`: unterer Abstand.
- `Padding.Control`, `Padding.Compact`, `Margin.Control`: wiederkehrende Eingabeabstände.
- `Radius.Small/Medium/Large/ExtraLarge/Pill`: CornerRadius 4/6/8/12/1000.
- `Size.Compact/Standard/Large`: 28/36/44; `Size.Row`: 32; `Size.Icon.Small/Standard/Large/Display`: 16/20/24/32.
- `Animation.Quick/Standard`: 100/150 ms. Bestehende Bedienung wird nicht durch dekorative Animationen verzögert.

## Einbindung in ein neues Fenster

```csharp
using BIMassist.UI.Services;

public ExampleWindow()
{
    InitializeComponent();
    ThemeService.Apply(this);
}
```

Für ein programmatisch aufgebautes Fenster `Apply(this)` vor dem Zugriff auf benannte Basisstyles aufrufen. Für einen DockablePane-UserControl oder eine Page dieselbe Methode nur auf die eigene Wurzel anwenden; niemals auf das Revit-Hauptfenster oder einen Revit-Pane-Container.

Wenn XAML bereits beim Parsen `BasedOn` auf Kit-Styles benötigt, gemeinsame Ressourcen in der eigenen Wurzel vorladen:

```xml
<Window.Resources>
  <ResourceDictionary>
    <ResourceDictionary.MergedDictionaries>
      <ResourceDictionary Source="/BIMassist;component/UI/DesignSystem/DesignSystem.xaml"/>
    </ResourceDictionary.MergedDictionaries>
    <Style x:Key="MyAction" TargetType="Button" BasedOn="{StaticResource SecondaryButton}">
      <Setter Property="Margin" Value="{StaticResource Margin.Control}"/>
    </Style>
  </ResourceDictionary>
</Window.Resources>
```

ThemeService erkennt ein vorab geladenes DesignSystem und fügt es nicht nochmals hinzu. Bestehende eigene Ressourcen und semantische Styles bleiben erhalten. Nicht bei jedem Themewechsel dieselben Style-Dictionaries nachladen; nur die kleine Farbpalette wird ausgetauscht.

```xml
<Button Content="Exportieren" Style="{StaticResource PrimaryButton}"/>
<TextBlock Text="Zuordnung prüfen"
           Foreground="{DynamicResource Brush.TextSecondary}"/>
```

### Laufzeitwechsel und Lebensdauer

```csharp
ThemeService.SetTheme(UiTheme.Light);
ThemeService.SetTheme(UiTheme.Dark);
```

Bereits angehängte eigene Wurzeln werden aktualisiert, neue übernehmen `Current`. Es wird kein Fenster neu erzeugt und keine Revit-Ressource geändert. Die Registrierung verwendet schwache Referenzen; geschlossene Fenster werden abgemeldet. Dispatcherwechsel werden auf den jeweiligen Eigentümerdispatcher geleitet, nicht als Erlaubnis für Revit-API-Zugriffe interpretiert.

Beim Revit-Startup verbindet `UiThemePreferences.Initialize()` die bestehende Benutzereinstellung `UiThemeName` mit dem Service. Default ist Dark. Fehler beim Lesen werden diagnostiziert und fallen auf Dark zurück; ein Schreibfehler wird nicht als erfolgreich gespeicherte Auswahl gemeldet. Reine Kit-Tests und Gallery-Konstruktion initialisieren keine echten Nutzerdateien.

ContextMenu- und explizite ToolTip-Wurzeln werden über lokale Opening-Ereignisse der eigenen Wurzel an dieselbe Theme-Infrastruktur angebunden. Drop-down-Templates müssen ihre Ressourcen aus der eigenen Kit-Wurzel beziehen. Neue Popup-Komponenten benötigen eigene Laufzeittests, nicht nur einen Screenshot des geschlossenen Controls.

## Komponenten und Entwickler-Gallery

- Native Styles: Buttons, Labels, TextBox, CheckBox/RadioButton/ToggleButton, ComboBox, DatePicker, ScrollBar, DataGrid, ListBox/ListView, TreeView, TabControl, Expander, GroupBox, ProgressBar, StatusBar, MenuItem, ContextMenu und ToolTip. Semantische Buttonvarianten und die Navigationsleiste verwenden dieselben Tokens.
- Wiederverwendbare Komponenten: `NumericInput`, `SearchBox`, `NavigationView`, `MetricCard`, `InformationBanner`, `VectorIcon`, `KitDialog` sowie `KitUi` für gemeinsamen Aufbau. Lokale Vektorpfade stehen in `Icons.xaml`; die Gallery zeigt die Schlüssel und die Herkunft der Originalgrafiken.
- Entwicklerzugang: Revit mit `BIMASSIST_UI_GALLERY=1` starten und den bestehenden BIMassist-Info-Befehl öffnen. Ohne Opt-in erscheint weiterhin die normale Info. Die Gallery zeigt Dashboard, Grundlagen, Eingaben, Aktionen/Menüs, Datenbearbeitung, Listen, Feedback und Icons. Die Beispieldaten sind fiktiv; eine CSV entsteht nur über die ausdrückliche Exportaktion.

## Regeln für Komponenten und Migration

1. Native Steuerelemente und deren Commands/Bindings weiterverwenden. Keine Geschäftslogik und keine Revit-API in Templates.
2. Spezialstyles aus `Ui.<Typ>` oder dem entsprechenden semantischen Style ableiten; Trigger, ContextMenus, `IsExpanded`-/`IsSelected`-Bindings nicht entfernen.
3. Lokale DependencyProperty-Werte haben Vorrang vor Styles. Alte Farbzuweisungen müssen gezielt ersetzt werden; eine Rekursion, die jedes lokale Style überschreibt, ist verboten.
4. Native Fensterrahmen bleiben erhalten: Größenänderung, Maximierung, Snap, Mehrmonitor-/DPI-Verhalten und Standardtastatur bleiben Windows-Aufgabe. Kein transparentes Fake-Fenster.
5. DataGrid in einem begrenzten Grid-Bereich, nicht in einem äußeren unendlichen vertikalen ScrollViewer platzieren. Virtuelle Zeilen/Spalten beibehalten; Sortierung, Clipboard, Zell- und Spaltenmenüs prüfen.
6. Automationsnamen für reine Iconaktionen setzen; Status nicht ausschließlich durch Farbe vermitteln. Lange deutsche Beschriftungen bei Mindestgröße prüfen.
7. Eigene Freezables nur einfrieren, wenn sie keine lebenden Themebindungen enthalten.
8. Revit-Owner wie bisher über `WpfOwner` oder `WindowInteropHelper`; modale Kindfenster gehören ihrem WPF-Elternfenster. Bestehende ExternalEvents und Transaktions-/Close-Pfade bleiben unverändert.
9. Neue Dateien unter UI werden im Hauptprojekt automatisch kompiliert. Source-linked WPF-Testprojekte importieren `tests/UiKit.SourceLinks.targets`; der ProductionAssembly-Smoke importiert absichtlich keine lokale UI-Kopie.

## Build, Auslieferung und Tests

```text
dotnet build BIMassist.csproj -c Release -p:DeployToRevit=false -p:UseRevitApiDoubles=false
```

Es wird keine zweite UI-DLL erzeugt. Die bereits vorhandene Autodesk.Revit.SDK-Paketreferenz liefert ausschließlich gepinnte Build-APIs; RevitAPI/RevitAPIUI bleiben `Private=false`. Alte lose Bildkopien im Standard-bin-Ausgang sind historisch vorhandene Buildausgaben, keine notwendigen UI-Laufzeitdateien; sie sind nicht Teil des Zwei-Dateien-Deployments. Benutzerkataloge, Projekte und Familientemplates sind Nutzdaten, keine einkompilierbaren Themeabhängigkeiten.

Der Auftrag untersagt automatischen Push und Veröffentlichung. Produktivdateien unter Addins werden nicht durch Testbuilds ersetzt. Für die benutzerweite Bereitstellung: Revit geschlossen prüfen, exaktes geprüftes Artefakt kopieren und installierten Hash, Version und Manifestziel zurücklesen. Nextcloud-Backups erfolgen nur nach direkter Anweisung.

Alle automatisierten WPF-Tests sind auf einem nicht aktivierten separaten Win32-Desktop auszuführen, mit frischen `BIMASSIST_AVA_WORKSPACE_SETTINGS`- und `BIMASSIST_AVA_PARAMETER_CHOICES`-Pfaden. Ein außerhalb des Bildschirms platziertes Fenster isoliert native Dialoge nicht ausreichend.

### Manuelle Abnahme, nicht durch Build ersetzbar

- Revit 2026 starten, tatsächlich geladene DLL/Version prüfen; beide DockablePanes öffnen.
- Mehrere eigene modeless Fenster und modale Kinder gleichzeitig öffnen; Dark/Light ohne Neuerstellung wechseln, anschließend neu öffnen.
- Popups, Menüs, ToolTips, Editier-ComboBox, Kalender sowie gesperrte/fehlerhafte/ausgewählte Controls in beiden Themes öffnen.
- DataGrid: Sortieren, Mehrfachauswahl, Editieren, Checkboxen, Zwischenablage, Filtern, Spaltenmenü und Virtualisierung an großen echten Daten testen.
- AVA-Mengenermittlung: vorhandene Spalten-/Gruppen-/Filtereinstellungen und maximal zweireihige Toolbar prüfen; X31/X82 neu und nach Bestätigung überschreibend exportieren.
- Modale und modeless Schließen/Abbrechen-/Dirty-Pfade sowie Revit-Dokumentwechsel und Shutdown prüfen; kein Callback darf ein geschlossenes Fenster oder falsches Dokument verwenden.
- Windows-DPI 100/125/150/200 %, Mindestfenstergröße, Maximieren/Wiederherstellen/Snap und Verschieben zwischen unterschiedlich skalierten Monitoren prüfen.
- Nur Tastatur: Tab/Shift+Tab, Alt-Zugriffstasten, Escape, Enter, Kontextmenütaste und sichtbarer Fokus.
- Hostoberfläche und fremdes Add-in vor/nach Themewechsel vergleichen: unverändert.

## Verifizierter Stand am 5. Dezember 2026

- Die Migration deckt 35 inventarisierte WPF-Oberflächen ab: 30 benannte Fenster, zwei Dockable-Pane-Wurzeln und drei ad-hoc erzeugte Fenster. Die vollständige Zuordnung zu den Quelldateien steht in `tests/UiKitMigrationTests/coverage.json`. Der ausgeblendete Common-Dialog-Owner bleibt absichtlich ohne sichtbare Oberfläche.
- Die zwei bisherigen WinForms-Formulare und neun Visual-Basic-InputBox-Aufrufe sind auf WPF umgestellt. Die Revit-TaskDialogs bleiben unverändert. Die aus `MainViewModel` geöffneten Dateidialoge verwenden die WPF-Anbindung an die nativen Windows-Dialoge und bleiben außerhalb des Kits.
- Der Gallery-Regressionstest prüft die tatsächlich gerenderte Auswahlfarbe eines ListBoxItems in Dark und Light. Das Kit-Template bindet den Stil-Background direkt, damit WPFs Standardtemplate die inaktive Auswahl nicht mit seiner Systemfarbe übermalt. Der Test scrollt außerdem in beiden Themes bis zum Dashboard-Ende, prüft die Sichtbarkeit des abschließenden Mock-Hinweises und speichert je einen Screenshot.
- `tests/UiKitMigrationTests/test_migration.py`: 6/6 bestanden. `python3 tools/run-ui-tests-isolated.py full`: 45 Testprojekte plus Produktionsbuild, ApiCompile und zwei Smoke-Checks; 49/49 erfolgreich. Nutzer-Desktop und AVA-Einstellungen blieben unverändert. Aktueller Lauf: `bimassist-ui-full-477a30a3`; Gallery-Renders: 24 in `bimassist-ui-UiKitGalleryTests-d5bf22cc` (Hermes-Scratch-Verzeichnis).
- Drei unabhängige Read-only-Reviews des UI-/WPF-Stands einschließlich des neuen Dashboard-Scrolltests: PASS, keine konkreten Findings. `git diff --check` ist sauber.
- Produktionsbuild: 0 Fehler, 948 Warnungen. Die Warnungen sind nicht gleichbedeutend mit neu eingeführten Fehlern; der frühere Baselinevergleich ergab keine neue Warnungsart.

Offen bleiben Live-Abnahme in Revit 2026 und reale 100/125/150/200-%-Monitor-/DPI-Prüfung. Das lokale Prüfpaket enthält ausschließlich `BIMassist.dll` und `BIMassist.addin`; es überschreibt keine aktive Installation und wird nicht veröffentlicht. Die manuelle Abnahmeliste oben gilt auch für dieses Paket.
