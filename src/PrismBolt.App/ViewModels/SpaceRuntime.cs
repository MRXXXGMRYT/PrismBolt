using System.Collections.ObjectModel;
using PrismBolt.Core.Models;

namespace PrismBolt.App.ViewModels;

internal sealed class SpaceRuntime
{
    public required string SpaceId { get; init; }
    public ObservableCollection<TabViewModel> Tabs { get; } = new();
    public ObservableCollection<TabGroupViewModel> Groups { get; } = new();
    public ObservableCollection<object> StripItems { get; } = new();
    public TabViewModel? ActiveTab { get; set; }
    public TabViewModel? SplitTab { get; set; }
    public List<PinnedItem> Pins { get; set; } = new();
    public HashSet<long> ExpandedPinIds { get; } = new();
    public Dictionary<long, List<LiveFeedEntry>> LiveEntries { get; } = new();
    public bool PinsLoaded { get; set; }
}
