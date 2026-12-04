using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BIMassist.Ava.Core;
using BIMassist.Core;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.IO;

namespace BIMassist.Commands
{
    [Transaction(TransactionMode.Manual)]
    public class BGKManagerCommandStartup : IExternalCommand
    {
        // Called only by the AVA template ExternalEvent, not by a WPF click handler.
        internal static bool TransferCatalog(UIApplication application, string xml, string?[] protectedPaths, Func<bool> isCurrent)
        {
            var settings = Properties.Settings.Default;
            var configured = settings.PfadBGKDatei;
            var control = BGKManagerPaneProvider.BGKManagerCtrlInstance
                ?? throw new InvalidOperationException("Der Revit BGK-Manager ist nicht verfügbar.");
            if (string.IsNullOrWhiteSpace(configured) || !File.Exists(configured))
                throw new InvalidDataException("Keine bestehende BGK-Manager-XML konfiguriert. Wählen Sie zuerst einen Katalog im BGK-Manager oder speichern Sie den AVA-Katalog extern.");
            var path = Path.GetFullPath(configured);
            AvaExportDestination.EnsureNotProtected(path, protectedPaths);
            if (control.DataContext == null) control.InitDataContext(application, null);
            if (control.DataContext is not MainViewModel manager)
                throw new InvalidOperationException("Der Revit BGK-Manager konnte nicht initialisiert werden.");
            var pane = application.GetDockablePane(new DockablePaneId(GuidCollection.GetBGKManagerDockablePaneID()));
            Baugruppe? replacement = null;

            void EnsureCurrentManager()
            {
                if (!isCurrent() || !ReferenceEquals(control.DataContext, manager)
                    || !string.Equals(settings.PfadBGKDatei, configured, StringComparison.OrdinalIgnoreCase)
                    || !string.IsNullOrWhiteSpace(manager.EigeneDaten) && !string.Equals(Path.GetFullPath(manager.EigeneDaten), path, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Das aktive Projekt oder der BGK-Manager-Katalog hat sich geändert. Starten Sie die Übertragung erneut.");
                manager.EnsureCatalogReplaceAllowed();
            }

            var replaced = BgkManagerCatalogWriter.ReplaceConfigured(path, xml, protectedPaths, EnsureCurrentManager, target =>
            {
                // ReplaceConfigured has checked the exact identifiers before loading the Int32 model.
                replacement = MainViewModel.ReadTransferredCatalog(xml);
                var dialog = new TaskDialog("BGK-Katalog übertragen")
                {
                    MainInstruction = "Den konfigurierten Revit BGK-Katalog vollständig ersetzen?",
                    MainContent = target + "\n\nDer AVA-Katalog ersetzt die Datei und wird im BGK-Manager geladen. Revit-Elemente bleiben unverändert.",
                    CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                    DefaultButton = TaskDialogResult.No
                };
                return dialog.Show() == TaskDialogResult.Yes;
            });
            if (!replaced) return false;
            manager.ApplyTransferredCatalog(replacement!, path);
            try { pane.Show(); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("BGK-Katalog übertragen, Pane konnte nicht geöffnet werden: {0}", ex); }
            return true;
        }

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                DockablePane dp = commandData.Application.GetDockablePane(
                    new DockablePaneId(GuidCollection.GetBGKManagerDockablePaneID()));

                if (dp.IsShown())
                {
                    // If pane has unsaved changes, ask user to save before hiding
                    try
                    {
                        var pane = BGKManagerPaneProvider.BGKManagerCtrlInstance;
                        if (pane != null && pane.DataContext is MainViewModel mv && mv.changed)
                        {
                        var td = new TaskDialog("Änderungen speichern")
                        {
                            MainInstruction = "Die BGK-Daten wurden verändert. Sollen diese gespeichert werden?",
                            CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No
                        };
                        var res = td.Show();
                        if (res == TaskDialogResult.Yes)
                            {
                                var settingsPath = Properties.Settings.Default.PfadBGKDatei;
                                if (!string.IsNullOrWhiteSpace(settingsPath))
                                {
                                    try
                                    {
                                        mv.EigeneDaten = settingsPath;
                                        var dir = Path.GetDirectoryName(settingsPath);
                                        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                                        if (!File.Exists(settingsPath)) File.WriteAllText(settingsPath, string.Empty);
                                        mv.SaveData();
                                    }
                                    catch { mv.SaveData("true"); }
                                }
                                else
                                {
                                    mv.SaveData("true");
                                }
                            }
                        }
                    }
                    catch { }

                    dp.Hide();
                }
                else
                {
                    // Ensure DataContext is initialized so XML auto-load can run
                    try
                    {
                        var pane = BGKManagerPaneProvider.BGKManagerCtrlInstance;
                        if (pane != null)
                        {
                            try { pane.InitDataContext(commandData.Application, null); } catch { }
                        }
                    }
                    catch { }

                    dp.Show();
                }
            }
            catch (Exception msg)
            {
                Autodesk.Revit.UI.TaskDialog.Show("Warnung", msg.Message);
            }
            return Result.Succeeded;
        }
    }
}
