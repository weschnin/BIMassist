// Only API-bound code-behind is stubbed. All 13 XAML pages below are the real compiled BAML.
// This harness tests presentation parsing/resources, not Revit callbacks or domain behavior.
using System;
using System.Windows;
using System.Windows.Controls;
using BIMassist.UI.Services;
namespace BIMassist { public sealed class MainViewModel { } public sealed class Baugruppe { } }
namespace BIMassist.Views { public partial class BoreholeManagerWindow : Window {
    public BoreholeManagerWindow() { InitializeComponent(); ThemeService.Apply(this); }
    private void HolesGrid_RowEditEnding(object sender, EventArgs e) { }
    private void LayersGrid_RowEditEnding(object sender, EventArgs e) { }
} }
namespace BIMassist.Fenster { public partial class DeleteMaterialsDialog : Window {
    public DeleteMaterialsDialog() { InitializeComponent(); ThemeService.Apply(this); }
    private void Cancel_Click(object sender, EventArgs e) { }
    private void Delete_Click(object sender, EventArgs e) { }
    private void SelectAllCheckBox_Checked(object sender, EventArgs e) { }
    private void SelectAllCheckBox_Unchecked(object sender, EventArgs e) { }
} }
namespace BIMassist.Views { public partial class ElementCoordinatesWindow : Window {
    public ElementCoordinatesWindow() { InitializeComponent(); ThemeService.Apply(this); }
    private void OnApplyAndCloseClick(object sender, EventArgs e) { }
    private void OnApplyClick(object sender, EventArgs e) { }
    private void OnSelectElementClick(object sender, EventArgs e) { }
} }
namespace BIMassist { public partial class Hauptfenster : Page {
    public Hauptfenster() { InitializeComponent(); ThemeService.Apply(this); }
    private void ClearBgkTypes_Click(object sender, EventArgs e) { }
    private void SelectAllBgkTypes_Click(object sender, EventArgs e) { }
    private void SelectBgkType_PreviewKeyDown(object sender, EventArgs e) { }
    private void SelectBgkType_PreviewMouseLeftButtonDown(object sender, EventArgs e) { }
    private void Typmarkierung_SelectionChanged(object sender, EventArgs e) { }
} }
namespace BIMassist.Views { public partial class LevelPickerWindow : Window {
    public LevelPickerWindow() { InitializeComponent(); ThemeService.Apply(this); }
    private void CancelButton_Click(object sender, EventArgs e) { }
    private void LevelListBox_MouseDoubleClick(object sender, EventArgs e) { }
    private void OkButton_Click(object sender, EventArgs e) { }
    private void SearchTextBox_TextChanged(object sender, EventArgs e) { }
} }
namespace BIMassist.Views { public partial class MaterialFavoritesWindow : Window {
    public MaterialFavoritesWindow() { InitializeComponent(); ThemeService.Apply(this); }
    private void AddFavoriteButton_Click(object sender, EventArgs e) { }
    private void AssignMaterialButton_Click(object sender, EventArgs e) { }
    private void CloseButton_Click(object sender, EventArgs e) { }
    private void FavoritesListBox_KeyDown(object sender, EventArgs e) { }
    private void FavoritesListBox_MouseDoubleClick(object sender, EventArgs e) { }
} }
namespace BIMassist.Views { public partial class MetadataUserControl : UserControl {
    public MetadataUserControl() { InitializeComponent(); ThemeService.Apply(this); }
    private void LoadTemplate_Click(object sender, EventArgs e) { }
    private void SaveTemplate_Click(object sender, EventArgs e) { }
    private void Save_Click(object sender, EventArgs e) { }
    private void Unlock_Click(object sender, EventArgs e) { }
} }
namespace BIMassist.Views { public partial class SectionBoxSaveWindow : Window {
    public SectionBoxSaveWindow() { InitializeComponent(); ThemeService.Apply(this); }
    private void List_MouseDoubleClick(object sender, EventArgs e) { }
    private void OnNewClick(object sender, EventArgs e) { }
    private void OnOverwriteClick(object sender, EventArgs e) { }
} }
namespace BIMassist.Views { public partial class SnapshotManagerWindow : Window {
    public SnapshotManagerWindow() { InitializeComponent(); ThemeService.Apply(this); }
    private void List_MouseDoubleClick(object sender, EventArgs e) { }
    private void OnCloseClick(object sender, EventArgs e) { }
    private void OnDeleteClick(object sender, EventArgs e) { }
    private void OnRenameClick(object sender, EventArgs e) { }
    private void OnShowClick(object sender, EventArgs e) { }
    private void SortOrder_SelectionChanged(object sender, EventArgs e) { }
} }
namespace BIMassist.Views { public partial class SnapshotPickerWindow : Window {
    public SnapshotPickerWindow() { InitializeComponent(); ThemeService.Apply(this); }
    private void OnRestoreClick(object sender, EventArgs e) { }
} }
