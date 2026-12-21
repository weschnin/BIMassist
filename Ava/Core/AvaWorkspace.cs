using System.IO;
using System.Text;
using System.Text.Json;

namespace BIMassist.Ava.Core;

/// <summary>Per-user editing workspace; stores only a path, never a copy of or changes to the template.</summary>
public sealed class AvaWorkspace
{
    private readonly string settingsPath;
    internal string SettingsPath => settingsPath;
    private string? settingsError;
    public string? LastTemplatePath { get; private set; }
    internal bool HasRememberedTemplate => LastTemplatePath != null || settingsError != null;
    // Explicit host/test override also isolates existing parameterless-window tests from user settings.
    internal static string DefaultSettingsPath => Environment.GetEnvironmentVariable("BIMASSIST_AVA_WORKSPACE_SETTINGS") is { Length: > 0 } path
        ? path : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BIMassist", "ava-workspace.json");

    public AvaWorkspace(string? settingsPath = null)
    {
        this.settingsPath = settingsPath ?? DefaultSettingsPath;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(this.settingsPath));
            LastTemplatePath = json.RootElement.GetProperty(nameof(LastTemplatePath)).GetString();
            if (string.IsNullOrWhiteSpace(LastTemplatePath)) throw new InvalidDataException("Der letzte Vorlagenpfad fehlt.");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception ex) when (IsFileError(ex) || ex is JsonException or KeyNotFoundException)
        {
            LastTemplatePath = null;
            settingsError = "Arbeitsbereich-Einstellungen konnten nicht gelesen werden: " + ex.Message;
        }
    }

    // Validate before any editor/export write, not merely after writing in Remember.
    internal void EnsureTemplatePath(string path)
    {
        if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(settingsPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("AVA-Vorlage und Arbeitsbereich-Einstellungen dürfen nicht dieselbe Datei sein.");
    }

    public void Remember(string path)
    {
        EnsureTemplatePath(path);
        TemplateEditor.EnsureValid(TemplateJson.Load(path));
        RememberValidatedPath(path);
    }

    // The editor already validated the bytes it opened or published; don't read a possibly newer file here.
    internal void RememberValidatedPath(string path)
    {
        EnsureTemplatePath(path);
        string fullPath = Path.GetFullPath(path);
        string fullSettingsPath = Path.GetFullPath(settingsPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullSettingsPath)!);
        string temporary = fullSettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(new { LastTemplatePath = fullPath }), new UTF8Encoding(false));
            if (File.Exists(fullSettingsPath)) File.Replace(temporary, fullSettingsPath, null);
            else File.Move(temporary, fullSettingsPath);
            LastTemplatePath = fullPath;
            settingsError = null;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    /// <summary>Loads and semantically validates the last template for quantity calculation.</summary>
    public AvaTemplate LoadLast() => LoadLastSnapshot(requireSemanticValidation: true).Template;

    /// <summary>Loads a structurally valid working template so the editor can display and repair semantic diagnostics.</summary>
    internal (AvaTemplate Template, string Hash) LoadLastForEditing() => LoadLastSnapshot(requireSemanticValidation: false);

    private (AvaTemplate Template, string Hash) LoadLastSnapshot(bool requireSemanticValidation)
    {
        try
        {
            if (settingsError != null) throw new InvalidDataException(settingsError);
            if (string.IsNullOrWhiteSpace(LastTemplatePath)) throw new InvalidDataException("Noch keine AVA-Vorlage gespeichert oder geöffnet.");
            if (!Path.IsPathFullyQualified(LastTemplatePath)) throw new InvalidDataException("Der gespeicherte Vorlagenpfad ist nicht absolut.");
            var snapshot = TemplateJson.LoadSnapshot(LastTemplatePath);
            if (requireSemanticValidation) TemplateEditor.EnsureValid(snapshot.Template);
            return snapshot;
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            string guidance = requireSemanticValidation
                ? "Öffnen oder speichern Sie eine gültige JSON-Vorlage im AVA-Vorlageneditor. "
                : "Prüfen Sie die JSON-Datei im AVA-Vorlageneditor. ";
            throw new InvalidDataException($"Letzte AVA-Vorlage konnte nicht geladen werden{(LastTemplatePath == null ? "" : ": " + LastTemplatePath)}. {guidance}{ex.Message}", ex);
        }
    }

    private static bool IsFileError(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException;
}
