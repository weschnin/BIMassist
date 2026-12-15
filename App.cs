using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using BIMassist.Commands;
using BIMassist.Ava.Revit;
using BIMassist.Ava.Views;
using BIMassist.Core;
using BIMassist.Helpers;
using BIMassist.ViewModels;
using System;
using BIMassist.Views;
using System.Reflection;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BIMassist
{
    internal class App : IExternalApplication
    {

        public static MetadataUserControl MetadataCtrl;
        bool MetadataCtrlPane = false;
        private bool _isShuttingDown;

        internal static App _app = null;
        public static App Instance
        {
            get { return _app; }
        }

        private string _lastMetadataDocumentKey = null;
        public Result OnStartup(UIControlledApplication a)
        {
            _app = this;
            _isShuttingDown = false;
            Properties.UiThemePreferences.Initialize();

            string tabName = "BIMassist";
            PushButtonData btnData;

            a.CreateRibbonTab(tabName);
            var panel = a.CreateRibbonPanel(tabName, "BIMassist");

            try
            {
                a.ViewActivated += new EventHandler<ViewActivatedEventArgs>(viewActivated);

                // Register dockable panes. Do NOT instantiate the pane UI here (InitializeComponent can throw
                // because WPF visual tree isn't available at startup). The PaneProvider will create the UI when Revit
                // requests it during registration.
                a.RegisterDockablePane(new DockablePaneId(GuidCollection.GetMetadataDockablePaneID()),
                    "Metadaten", new MetadataPaneProvider());
            }
            catch
            {
                
            }


            try
            {

                var bgkGroup = panel.AddItem(new PulldownButtonData("AVA", "LV/AVA")
                {
                    ToolTip = "BGK-Zuordnung, AVA-Vorlagen und Mengenermittlung",
                    Image = GetImageSource("label_16px.png"),
                    LargeImage = GetImageSource("label_24px.png"),
                }) as PulldownButton ?? throw new InvalidOperationException("Die BGK-Gruppe konnte nicht angelegt werden.");
                bgkGroup.AddPushButton(new PushButtonData("AVA Vorlagen", "AVA-Vorlage verwalten", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.AvaTemplateCommand")
                { ToolTip = "AVA-Vorlage verwalten", LongDescription = "Bearbeitet portable AVA-Vorlagen und bietet die Modellaktionen im BGK-Katalog." });

                bgkGroup.AddPushButton(new PushButtonData("AVA Mengenermittlung", "Mengenermittlung", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.AvaQuantityTakeoffCommand")
                { ToolTip = "Mengenermittlung öffnen, prüfen und nach X31 oder X82 exportieren" });

                //Matadata-Funktionen

                btnData = new PushButtonData("Metadaten", "Metadaten", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.MetadataCommandStartup")
                {
                    ToolTip = "Metadaten lesen/bearbeiten",
                    LongDescription = "Metadaten der Familien lesen/bearbeiten",
                    Image = GetImageSource("metadata_16px.png"),
                    LargeImage = GetImageSource("metadata_32px.png")
                };
                panel.AddItem(btnData);

                // Borehole Manager
                btnData = new PushButtonData("BoreholeManager", "Borehole\nManager", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.BoreholeManagerCommand")
                {
                    ToolTip = "Borehole Manager öffnen",
                    LongDescription = "Öffnet den Borehole Manager (nicht-modales Fenster)",
                    Image = GetImageSource("Borehole Manager_16px.png"),
                    LargeImage = GetImageSource("Borehole Manager_32px.png")
                };
                panel.AddItem(btnData);

                // Geometrie-Funktionen

                PulldownButtonData PanelgroupData = new PulldownButtonData("Geometrien", "Geometrien")
                {
                    Image = GetImageSource("geometrie_16px.png"),
                    LargeImage = GetImageSource("geometrie_32px.png"),
                };
                PulldownButton pulldownGroup = panel.AddItem(PanelgroupData) as PulldownButton;

                btnData = new PushButtonData("Neue Familie aus gewählten Geometrien erstellen", "Neue Familie aus gewählten Geometrien erstellen", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.SolidsToNewFamilyCommand")
                {
                    ToolTip = "Neue Familie aus gewählten Geometrien erstellen",
                    LongDescription = "Neue Familie aus gewählten Geometrien erstellen",
                };
                pulldownGroup.AddPushButton(btnData);

                btnData = new PushButtonData("Einen Abzugskörper aus gewählter Geometrie erstellen", "Abzugskörper aus\ngewählter Geometrie", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.SolidsToVoidFamilyCommand")
                {
                    ToolTip = "Neue Familie mit Abzugskörpern aus gewählten Geometrien erstellen",
                    LongDescription = "Erzeugt aus den ausgewählten Volumenkörpern eine neue Familie mit Abzugskörpern und aktiviert 'Mit Abzugskörpern schneiden, wenn geladen'. Meshes ohne Volumen können nicht als Abzugskörper übernommen werden."
                };
                pulldownGroup.AddPushButton(btnData);

                btnData = new PushButtonData("Neue Familie als Schnittmenge", "Neue Familie\nals Schnittmenge", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.SolidsIntersectionToNewFamilyCommand")
                {
                    ToolTip = "Neue Familie aus Schnittmengen gewählter Geometrien erstellen",
                    LongDescription = "Wählt zwei oder mehr Geometrien aus, berechnet alle volumetrischen paarweisen Schnittmengen und erstellt daraus analog zur Funktion 'Neue Familie aus gewählten Geometrien erstellen' eine neue Familie. Alle erzeugten Schnittmengen-Geometrien werden in die neue Familie aufgenommen.",
                };
                pulldownGroup.AddPushButton(btnData);

                btnData = new PushButtonData("Hülle / Shell Offset", "Hülle /\nShell Offset", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.ShellOffsetCommand")
                {
                    ToolTip = "Hülle / Shell Offset aus Flächen oder Solids erstellen",
                    LongDescription = "Versetzt ausgewählte Revit-Flächen oder ganze vorselektierte Solid-Elemente nach innen oder außen um eine definierte Wandstärke. Gekrümmte Flächen werden über einstellbare Tessellierung approximiert; das Ergebnis wird als neue Familie erzeugt.",
                };
                pulldownGroup.AddPushButton(btnData);

                btnData = new PushButtonData("Gewählte Geometrien zu einer Familie hinzufügen", "Gewählte Geometrien zu einer Familie hinzufügen", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.SolidsToFamilyCommand")
                {
                    ToolTip = "Gewählte Geometrien zu einer Familie hinzufügen",
                    LongDescription = "Gewählte Geometrien zu einer Familie hinzufügen",
                };
                pulldownGroup.AddPushButton(btnData);

                btnData = new PushButtonData("Eine Extrusion an selektierten Fläche erstellen", "Eine Extrusion an selektierten Fläche erstellen", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.CreateExtrusionCommand")
                {
                    ToolTip = "Eine Extrusion an selektierten Fläche erstellen",
                    LongDescription = "Eine Extrusion an selektierten Fläche erstellen",
                };
                pulldownGroup.AddPushButton(btnData);

                btnData = new PushButtonData("Volumenkörper konstruieren", "Volumenkörper\nkonstruieren", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.ConstructVolumeFromFacesCommand")
                {
                    ToolTip = "Aus selektierten Flächen einen Volumenkörper konstruieren",
                    LongDescription = "Konstruiert aus mehreren selektierten Begrenzungsflächen einen Volumenkörper. Unterstützt derzeit konvexe Körper aus planaren Flächen sowie zylindrische Körper aus einer Zylinderfläche und planaren Begrenzungsflächen."
                };
                pulldownGroup.AddPushButton(btnData);

                btnData = new PushButtonData("Bodenverdrängung", "Bodenverdrängung", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.BodenverdrängungCommand")
                {
                    ToolTip = "Außenhülle durch Raycasting erstellen",
                    LongDescription = "Erstellt eine approximierte Außenhülle eines 3D-Elements durch Abtastung von außen. Das Ergebnis wird als DirectShape im Modell gespeichert.",
                };
                pulldownGroup.AddPushButton(btnData);

                btnData = new PushButtonData("Geometrie auf umschlossenen Flächen erstellen", "Geometrie aus\nFlächen", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.SurfaceEnclosureFamilyCommand")
                {
                    ToolTip = "Aus umschließenden Flächen eine ladbare Familie erstellen",
                    LongDescription = "Wählt planare oder gekrümmte Flächen aus. Eine vollständig ausgewählte, bestehende Körperhülle wird mit Öffnungen übernommen; sonst werden nur tatsächlich geschlossene ausgewählte Flächen zusammengesetzt oder geeignete konvexe Flächen beschnitten. Offene oder mehrdeutige Hüllen werden nicht gespeichert."
                };
                pulldownGroup.AddPushButton(btnData);

                btnData = new PushButtonData("Wandschichten auflösen", "Wandschichten auflösen", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.SplitWallLayersCommand")
                {
                    ToolTip = "Erzeugt aus einer mehrschichtigen Wand einzelne einschichtige Wände.",
                    LongDescription = "Die neuen Wände sind separat bearbeitbar. Die ausgewählte Originalwand bleibt unverändert."
                };
                pulldownGroup.AddPushButton(btnData);

                btnData = new PushButtonData("Deckenschichten auflösen", "Deckenschichten auflösen", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.SplitFloorLayersCommand")
                {
                    ToolTip = "Erzeugt aus einer mehrschichtigen Geschossdecke einzelne einschichtige Geschossdecken.",
                    LongDescription = "Die neuen Geschossdecken sind separat bearbeitbar. Die ausgewählte Originaldecke bleibt unverändert."
                };
                pulldownGroup.AddPushButton(btnData);

                // Leitungs-Funktionen

                PanelgroupData = new PulldownButtonData("Leitungen", "Leitungen")
                {
                    Image = GetImageSource("pipe_16px.png"),
                    LargeImage = GetImageSource("pipe_24px.png"),
                    ToolTip = "Leitungswerkzeuge",
                    LongDescription = "Werkzeuge zum Erzeugen und Bearbeiten von Leitungen.",
                };
                pulldownGroup = panel.AddItem(PanelgroupData) as PulldownButton;

                btnData = new PushButtonData("Neue Leitung aus Linien erstellen", "Neue Leitung\naus Linien", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.CreatePipePlaceholdersFromLinesCommand")
                {
                    ToolTip = "Rohrplatzhalter entlang ausgewählter Linien erstellen",
                    LongDescription = "Wählt eine oder mehrere Revit-Linien oder importierte/eingebettete CAD-Linien aus und erzeugt entlang der Linien durchgehende Rohrplatzhalter. Unterbrechungen zwischen Linien werden optional überbrückt. Durchmesser, Systemtyp, Rohrtyp und Ebene werden in einem Eingabefenster gewählt.",
                };
                pulldownGroup.AddPushButton(btnData);

                // Positions-Funktionen

                PanelgroupData = new PulldownButtonData("Position", "Position")
                {
                    Image = GetImageSource("Position_16px.png"),
                    LargeImage = GetImageSource("Position_32px.png"),
                    ToolTip = "Positionswerkzeuge",
                    LongDescription = "Werkzeuge zum Anzeigen und Ändern von Elementpositionen.",
                };
                pulldownGroup = panel.AddItem(PanelgroupData) as PulldownButton;

                btnData = new PushButtonData("Elementkoordinaten", "Elementkoordinaten", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.ElementCoordinatesCommand")
                {
                    ToolTip = "Familie oder Projektfamilie nach Rechts-/Hochwert setzen",
                    LongDescription = "Zeigt die aktuellen Rechts-/Hochwerte einer ausgewählten ladbaren Familie oder Projektfamilie an und verschiebt das Element auf neu eingegebene Koordinaten. Systemfamilien sind ausgeschlossen.",
                };
                pulldownGroup.AddPushButton(btnData);

                btnData = new PushButtonData("Basisebene wechseln", "Basisebene\nwechseln", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.ChangeFloorBaseLevelCommand")
                {
                    ToolTip = "Basisebene einer Geschossdecke, Wand oder eines Rohrs wechseln",
                    LongDescription = "Wählt zuerst eine Geschossdecke, Wand oder ein Rohr. Die neue Ebene wird über eine Liste der vorhandenen Ebenen gewählt. Bei Wänden und Rohren mit unterschiedlichen Start-/End- bzw. oberer/unterer Ebene werden die Ebenen nacheinander abgefragt. Die Versätze werden so neu berechnet, dass die Höhenpositionen erhalten bleiben.",
                };
                pulldownGroup.AddPushButton(btnData);

                // Pläne-Funktionen
                PanelgroupData = new PulldownButtonData("Pläne", "Pläne")
                {
                    Image = GetImageSource("doc_16px.png"),
                    LargeImage = GetImageSource("doc_24px.png"),
                    ToolTip = "Planwerkzeuge",
                };
                pulldownGroup = panel.AddItem(PanelgroupData) as PulldownButton;

                btnData = new PushButtonData("Schnitte bereinigen", "Schnitte\nbereinigen",
                    Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.CleanSectionsOnSheetsCommand")
                {
                    ToolTip = "Schnittmarker planbezogen ein- oder ausblenden",
                    LongDescription = "Bearbeitet die Ansichten des aktiven Plans oder aller Pläne. Schnittmarker zu Schnitten auf demselben Plan werden eingeblendet, Marker zu anderen Plänen ausgeblendet.",
                    Image = GetImageSource("doc_16px.png"),
                    LargeImage = GetImageSource("doc_24px.png"),
                };
                pulldownGroup.AddPushButton(btnData);

                // Materialien-Funktionen


                PanelgroupData = new PulldownButtonData("Materialien", "Materialien")
                {
                    Image = GetImageSource("material_16px.png"),
                    LargeImage = GetImageSource("material_32px.png"),
                    ToolTip = "Materialien Werkzeuge",
                    LongDescription = "Zusätzliche Materialien Werkzeuge",
                };
                pulldownGroup = panel.AddItem(PanelgroupData) as PulldownButton;

                btnData = new PushButtonData("Standard - Material bereinigen", "Standard - Material bereinigen", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.MaterialBereinigenCommand")
                {
                    ToolTip = "Standard - Material bereinigen",
                    LongDescription = "Materialbibliothek vom Element \"Standard\" bereinigen",
                };
                pulldownGroup.AddPushButton(btnData);

                btnData = new PushButtonData("Nicht verwendete Materialen entfernen", "Nicht verwendete Materialen entfernen", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.DeleteUnusedMaterialsWpfCommand")
                {
                    ToolTip = "Nicht verwendete Materialen entfernen",
                    LongDescription = "Nicht verwendete Materialen entfernen",
                };
                pulldownGroup.AddPushButton(btnData);

                btnData = new PushButtonData("Material zuweisen", "Material zuweisen", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.AssignMaterialCommand")
                {
                    ToolTip = "Favorisierte Materialien speichern und ausgewählten Elementen zuweisen",
                    LongDescription = "Öffnet eine dauerhaft geöffnete Favoritenliste für Materialien. Nach Auswahl eines Favoriten können Elemente markiert und das Material zugewiesen werden.",
                };
                pulldownGroup.AddPushButton(btnData);

                // Schnittboxfunktionen

                PanelgroupData = new PulldownButtonData("Ansichten", "Ansichten")
                {
                    ToolTip = "Ansichts-Funktionen",
                    LongDescription = "Werkzeuge für Ansichten und Referenzen",
                    Image = GetImageSource("3D Box.png"), //GetImageSource(_3D_Box),
                    LargeImage = GetImageSource("3D Box.png"),  //GetImageSource(_3D_Box),
                };
                pulldownGroup = panel.AddItem(PanelgroupData) as PulldownButton;

                btnData = new PushButtonData("Schnittbereich verwalten/auswählen", "Schnittbereich verwalten/auswählen", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.RestoreSectionBoxCommand");
                pulldownGroup.AddPushButton(btnData);

                btnData = new PushButtonData("Schnittbereich ausrichten", "Schnittbereich ausrichten", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.Ausrichtung3DCommand");
                pulldownGroup.AddPushButton(btnData);

                btnData = new PushButtonData("Schnittbereich speichern", "Schnittbereich speichern", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.SaveSectionBoxCommand");
                pulldownGroup.AddPushButton(btnData);

                btnData = new PushButtonData("Temporäre Ansicht speichern", "Temporäre Ansicht speichern", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.SaveTemporaryViewCommand")
                {
                    ToolTip = "Speichert die Element-IDs der aktiven Ansicht als temporären Snapshot im Projekt.",
                    LongDescription = "Erfasst alle Elemente der aktiven grafischen Ansicht, die aktuell sichtbar sind, und speichert ihre IDs im RVT. Ein Snapshot enthält keine Geometrie oder Ansichtsparameter."
                };
                pulldownGroup.AddPushButton(btnData);

                btnData = new PushButtonData("Temporäre Ansicht wiederherstellen", "Temporäre Ansicht wiederherstellen", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.RestoreTemporaryViewCommand")
                {
                    ToolTip = "Isoliert temporär die gespeicherten sichtbaren Elemente in der aktiven Ansicht.",
                    LongDescription = "Stellt die gespeicherte Element-ID-Menge ausschließlich als temporäre Isolierung wieder her. Dauerhafte Sichtbarkeitseinstellungen werden nicht verändert."
                };
                pulldownGroup.AddPushButton(btnData);

                btnData = new PushButtonData("Temporäreansicht invertieren", "Temporäreansicht invertieren", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.InvertTemporaryViewCommand")
                {
                    ToolTip = "Kehrt die temporäre Sichtbarkeit von Elementen in der aktiven Ansicht um.",
                    LongDescription = "Erfasst die aktuell temporär sichtbaren Elemente, setzt die temporäre Ausblendung/Isolation zurück und isoliert die vorher temporär ausgeblendeten Elemente der regulären Ansicht. Dauerhafte Ausblendungen bleiben unverändert. Zuschnitt und Verdeckungen werden nicht exakt geprüft."
                };
                pulldownGroup.AddPushButton(btnData);

                btnData = new PushButtonData("Reference abhängige Elemente auswählen", "Reference abhängige\nElemente auswählen", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.SelectReferenceDependentElementsCommand")
                {
                    ToolTip = "Wählt in der aktuellen Ansicht alle Elemente aus, die von einer Ebene, Referenzebene oder Referenzlinie abhängen.",
                    LongDescription = "Nach Auswahl einer Ebene, Referenzebene oder Referenzlinie werden alle in der aktiven Ansicht dargestellten abhängigen Elemente selektiert."
                };
                pulldownGroup.AddPushButton(btnData);

                panel.AddSeparator();


                btnData = new PushButtonData("BIMassist Info", "Info", Assembly.GetExecutingAssembly().Location, "BIMassist.Commands.AboutBimassistCommand")
                {
                    ToolTip = "Info über BIMassist anzeigen",
                    LongDescription = "Zeigt Add-In-Name, Version, Autor, Kontakt und Lizenz-/Haftungshinweise für BIMassist an.",
                    Image = GetImageSource("info_24px.png"),
                    LargeImage = GetImageSource("info_24px.png"),
                };
                panel.AddItem(btnData);

                panel.AddSeparator();

            }
            catch (Exception ex)
            {
                Autodesk.Revit.UI.TaskDialog.Show("Meldung", ex.Message);
            }

            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication a)
        {
            _isShuttingDown = true;

            try
            {
                a.ViewActivated -= new EventHandler<ViewActivatedEventArgs>(viewActivated);
            }
            catch { }
            try
            {
                DisposeMetadataViewModel();
            }
            catch { }

            try
            {
                AvaTemplateWindowHost.CloseForShutdown();
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceError("Closing AVA template editor at shutdown: {0}", ex); }

            try
            {
                AvaQuantityRunWindowHost.CloseForShutdown();
            }
            catch { } // The general window sweep must still run if the AVA close fails.

            try
            {
                BIMassist.Services.TemporaryViewHost.Shutdown();
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceError("Closing temporary-view manager at shutdown: {0}", ex); }

            try
            {
                CloseModelessWindows();
            }
            catch { }

            return Result.Succeeded;
        }

        public static ImageSource GetImageSource(string name)
        {
            // Load images as WPF resources via pack URI from the AddIn assembly
            var uri = new Uri($"pack://application:,,,/BIMassist;component/Resources/{name}", UriKind.Absolute);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = uri;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze(); // für Revit wichtig

            return bitmap;
        }

        private void viewActivated(object sender, ViewActivatedEventArgs e)
        {
            if (_isShuttingDown)
                return;

            try
            {
                UIApplication uiapp = sender as UIApplication;
                if (uiapp != null)
                    AvaTemplateWindowHost.CaptureActiveDocument(uiapp);

                // If there's no document (e.g. all documents closed), don't run project-switch logic
                // and don't trigger save prompts.
                if (uiapp?.ActiveUIDocument?.Document == null)
                    return;

                var activeDocumentKey = GetDocumentKey(uiapp.ActiveUIDocument.Document);
                
                if (MetadataPaneProvider.MetadataCtrlInstance != null && uiapp?.ActiveUIDocument != null)
                {
                    if (!string.Equals(_lastMetadataDocumentKey, activeDocumentKey, StringComparison.OrdinalIgnoreCase)
                        || MetadataPaneProvider.MetadataCtrlInstance.DataContext is not MetadataViewModel)
                    {
                        DisposeMetadataViewModel();
                        MetadataPaneProvider.MetadataCtrlInstance.DataContext = new MetadataViewModel(uiapp);
                        _lastMetadataDocumentKey = activeDocumentKey;
                    }
                }

                DockablePane dp = uiapp.GetDockablePane(new DockablePaneId(GuidCollection.GetMetadataDockablePaneID()));
                if (!MetadataCtrlPane && dp.IsShown())
                {
                    dp.Hide();
                    MetadataCtrlPane = true;
                }
            }
            catch (Exception ex)
            {
                Autodesk.Revit.UI.TaskDialog.Show("Error", ex.Message);
            }
        }

        private static string GetDocumentKey(Autodesk.Revit.DB.Document doc)
        {
            if (doc == null)
                return string.Empty;

            return !string.IsNullOrWhiteSpace(doc.PathName) ? doc.PathName : doc.Title ?? string.Empty;
        }

        private static void DisposeMetadataViewModel()
        {
            if (MetadataPaneProvider.MetadataCtrlInstance?.DataContext is MetadataViewModel metadataVm)
            {
                metadataVm.Dispose();
                MetadataPaneProvider.MetadataCtrlInstance.DataContext = null;
            }
        }

        private static void CloseModelessWindows()
        {
            BoreholeManagerCommand.CloseWindow();

            var windows = System.Windows.Application.Current?.Windows;
            if (windows != null)
            {
                foreach (Window window in windows.OfType<Window>().ToList())
                {
                    if (window is SnapshotManagerWindow || window is ElementCoordinatesWindow
                        || window is AvaQuantityRunWindow || window is X31FileViewerWindow || window is LvX82ViewerWindow || window is Info)
                    {
                        try { window.Close(); } catch { }
                    }
                }
            }


        }

    }

}
