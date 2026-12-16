using CommunityToolkit.Mvvm.ComponentModel;
using PrismBolt.Core.Models;

namespace PrismBolt.App.ViewModels;

public sealed partial class TabGroupViewModel : ObservableObject
{
    public long Id { get; }
    public string SpaceId { get; }
    public string Color { get; }
    public TabGroupInfo Info { get; }

    public MainViewModel Owner { get; }

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private bool _collapsed;

    [ObservableProperty]
    private int _memberCount;

    public TabGroupViewModel(MainViewModel owner, TabGroupInfo info)
    {
        Owner = owner;
        Info = info;
        Id = info.Id;
        SpaceId = info.SpaceId;
        Color = info.Color;
        _name = info.Name;
        _collapsed = info.Collapsed;
    }
}
