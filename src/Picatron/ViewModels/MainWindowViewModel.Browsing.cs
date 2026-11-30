namespace Picatron.ViewModels;

// Orden, agrupación y búsqueda de la galería (se completa en la siguiente fase).
public partial class MainWindowViewModel
{
    private void InitBrowsing() { }

    private void InsertSorted(ImageItemViewModel item) => Images.Add(item);
}
