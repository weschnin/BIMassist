# BIMassist: internes natives WPF-UI-Kit

## Auftrag und Arbeitsbasis

Ausgangspunkt ist die ausgelieferte Version 2026.1.92, Commit `252c175e8529cc03b59e805ce800106c342f6432`. Entwicklung erfolgt ausschließlich im isolierten Worktree `BIMassist-ui-kit`, Branch `feat/native-wpf-ui-kit`. Fremde Geometrieänderungen in `BIMassist` bleiben unverändert. Kein automatischer Push und keine Veröffentlichung. Revit-API-Befehle, ExternalEvents und Datenmodelle bleiben erhalten.

## Phasen und Gates

1. Gesamtinventar aller produktiven XAML- und Code-Oberflächen, Architektur und Abhängigkeiten; unveränderter Release-Ausgangsbuild. Inventar wird unter `docs/UI-Kit-Inventory.md` abgelegt.
2. Kompilierte ResourceDictionaries, Farb-/Typografie-/Abstands-/Dimensions-/Radius-Tokens, lokaler ThemeService. Nachweis durch STA-WPF-Tests: Default Dark, Light/Dark zur Laufzeit, keine Änderung an Hostressourcen, keine doppelten Merges und keine stark gehaltenen geschlossenen Fenster.
3. Native Eingabekomponenten, Buttons, Karten, Status, Vektoricons. Tests für Ressourcenauflösung, Zustände, Bindungen und Eingabefunktion. Keine zusätzliche UI-Assembly.
4. Daten-/Navigationskomponenten, Tabellen, Trees, Menüs und Popups; native Editierung, Tastatur-/Clipboard-/Sortierpfade und Virtualisierung erhalten. Nicht benötigte komplexe Templates werden nicht vorsorglich erfunden.
5. Lokales Fensterdesign mit nativer Windows-Titelleiste (native Resize/Maximize/DPI erhalten), Navigationslayout, vollständige interne Gallery und klar als Beispieldaten gekennzeichnetes Dashboard. Entwicklerzugang ohne neuen Ribbon-Button.
6. Alle inventarisierten eigenen WPF-Oberflächen schrittweise migrieren: lokale Theme-Anbindung und Austausch dekorativer Farbwerte, bestehende Bindungen/Commands/Owner/Close-Pfade erhalten. WinForms-, native Revit- und Dateidialoge gesondert ausweisen statt sie irrtümlich als migrierte WPF-Fenster zu zählen.
7. Releasebuild, komplette isolierte Regressionstestmatrix, neue UI-Kit-Tests, Review des exakten Stands; Dokumentation und manuelle Revit/DPI-/Mehrmonitor-Testliste. Keine Host-Liveabnahme aus API-Doubles ableiten.

## Architekturentscheidungen

- Namespace `BIMassist.UI`, einheitliche Schlüssel `Brush.*`, `Color.*`, `Font.*`, `FontSize.*`, `Spacing.*`, `Padding.*`, `Radius.*`, `Size.*`, `Icon.*` sowie benannte Komponentenstyles.
- `UI/DesignSystem/DesignSystem.xaml` enthält gemeinsame unveränderliche Ressourcen und Styles; `Themes/Dark.xaml` und `Themes/Light.xaml` enthalten identische Farb-/Brushschlüssel. WPF-SDK kompiliert XAML als `Page` in BIMassist.dll.
- `ThemeService.Apply(FrameworkElement)` bindet ausschließlich eigene Ressourcen lokal ein. Service hält Anbindungen nur schwach; keine Mutation von `Application.Current.Resources`, kein eigener Application-Start, kein globaler ClassHandler für fremde Fenster. Dynamische Brushes werden über `SetResourceReference`/`DynamicResource` gebunden.
- Gemeinsame Ressourcen pro Dispatcher werden wiederverwendet; jede Wurzel erhält genau einen kleinen lokalen Theme-Container. Disconnected Popups erhalten dieselben Ressourcen explizit über den jeweiligen eigenen Popup-Lifecycle.
- Themeauswahl nutzt die vorhandene Settings-Infrastruktur; Tests dürfen keine realen Benutzereinstellungen schreiben. Einstellungenfehler dürfen das Öffnen des Fensters nicht verhindern und werden nachvollziehbar behandelt.
- Native Fensterrahmen bleiben bestehen. Kein `AllowsTransparency=True` und keine unvollständige Nachbildung von WindowChrome-Funktionen.
- Vektoricons sind lokale WPF-Geometrien mit 24×24-System, dynamischem Stroke und runden Enden. Bei Fremdpfaden müssen die vollständigen Lizenztexte eingebettet und in der Gallery zugänglich sein.
- Lokale spezialisierten Styles erhalten ihre Bindings/Triggers und basieren nach Möglichkeit auf dem neuen Basisstyle. Semantische Status-/Auswahl-/Suchmarkierungen werden nicht blind global ersetzt.
- Kein neuer UI-PackageReference, kein ILMerge und keine Laufzeit-XAML-Dateien. Bestehende Revit-API-Referenzen bleiben Private=false. Vorhandene Deployment-Konflikte werden dokumentiert und nur überprüft behoben.

## Verifikation und Offenlegung

Automatische WPF-Tests laufen auf einem nicht aktivierten separaten Windows-Desktop. Beide AVA-Settingspfade werden pro Lauf in neue Scratchdateien umgeleitet. Screenshots werden aus Testfenstern gerendert, ohne Revit- oder Nutzerfenster zu manipulieren. Automatisierte Layouttests bei skalierten DIP-Layouts ersetzen keine reale 125/150/200-%-Mehrmonitorprüfung. Live-Revit-Verhalten und sämtliche nicht ausgeführten Prüfungen werden im Abschlussbericht ausdrücklich getrennt.
