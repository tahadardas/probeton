using Propeton.Domain;
using Propeton.Infrastructure.Plc;

namespace Propeton.Desktop.ViewModels;

/// <summary>Read-only browser of the PLC tag catalog with its evidence level.</summary>
public sealed class TagBrowserViewModel : ViewModelBase
{
    private readonly TagCatalog _catalog;
    private string _filter = "";
    private bool _onlyPcToPlc;
    private IReadOnlyList<PlcTag> _items = Array.Empty<PlcTag>();
    private string _summary = "";
    public TagBrowserViewModel(TagCatalog catalog) { _catalog = catalog; Apply(); }
    public string Filter { get => _filter; set { if (Set(ref _filter, value)) Apply(); } }
    public bool OnlyPcToPlc { get => _onlyPcToPlc; set { if (Set(ref _onlyPcToPlc, value)) Apply(); } }
    public IReadOnlyList<PlcTag> Items { get => _items; private set => Set(ref _items, value); }
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    private void Apply()
    {
        var q = _catalog.Tags.AsEnumerable();
        if (_onlyPcToPlc) q = q.Where(t => t.Direction == TagDirection.PcToPlcPerPlcComment);
        if (!string.IsNullOrWhiteSpace(_filter))
        {
            string f = _filter.Trim();
            q = q.Where(t => t.Name.Contains(f, StringComparison.OrdinalIgnoreCase) || t.Address.ToString().Contains(f, StringComparison.OrdinalIgnoreCase)
                          || t.Comment.Contains(f, StringComparison.OrdinalIgnoreCase));
        }
        var list = q.Take(500).ToList();
        Items = list;
        Summary = $"المعروض {list.Count} من {_catalog.Tags.Count} رمزًا (قراءة فقط — لا توجد كتابة)";
    }
}
