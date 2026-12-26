using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Avalonia.Threading;
using Microsoft.Toolkit.Mvvm.ComponentModel;
using Microsoft.Toolkit.Mvvm.Messaging;
using Splat;
using SS14.Launcher.Localization;
using SS14.Launcher.Models.Data;
using SS14.Launcher.Models.ServerStatus;
using SS14.Launcher.Utility;

namespace SS14.Launcher.ViewModels.MainWindowTabs;

public partial class ServerListTabViewModel : MainWindowTabViewModel
{
    private readonly LocalizationManager _loc = LocalizationManager.Instance;
    private readonly MainWindowViewModel _windowVm;
    private readonly ServerListCache _serverListCache;

    public ObservableList<ServerEntryViewModel> SearchedServers { get; } = [];
    private readonly Dictionary<string, ServerEntryViewModel> _serverViewModels = new();

    private string? _searchString;
    private readonly DispatcherTimer _searchThrottle = new() { Interval = TimeSpan.FromMilliseconds(200) };

    public override string Name => _loc.GetString("tab-servers-title");

    public string? SearchString
    {
        get => _searchString;
        set
        {
            if (_searchString == value)
                return;

            OnPropertyChanging();
            _searchString = value;
            OnPropertyChanged();

            // Search string was changed, stop a potential old throttle timer and restart it
            _searchThrottle.Stop();
            _searchThrottle.Start();
        }
    }

    public bool SpinnerVisible => _serverListCache.Status < RefreshListStatus.Updated;
    // Helix-Start
    public bool ShowMapColumn => _windowVm.Cfg.GetCVar(CVars.ServerListShowMap);
    public bool ShowModeColumn => _windowVm.Cfg.GetCVar(CVars.ServerListShowMode);
    public bool ShowPingColumn => _windowVm.Cfg.GetCVar(CVars.ServerListShowPing);
    // Helix-End

    public bool RefreshEnabled => _serverListCache.Status != RefreshListStatus.UpdatingMaster;

    public string ListText
    {
        get
        {
            var status = _serverListCache.Status;
            switch (status)
            {
                case RefreshListStatus.Error:
                    return WithErrorCode(_loc.GetString("tab-servers-list-status-error"));
                case RefreshListStatus.PartialError:
                    return WithErrorCode(_loc.GetString("tab-servers-list-status-partial-error"));
                case RefreshListStatus.UpdatingMaster:
                    return _loc.GetString("tab-servers-list-status-updating-master");
                case RefreshListStatus.NotUpdated:
                    return "";
                case RefreshListStatus.Updated:
                default:
                    if (SearchedServers.Count == 0 && _serverListCache.AllServers.Count != 0)
                        return _loc.GetString("tab-servers-list-status-none-filtered");

                    if (_serverListCache.AllServers.Count == 0)
                        return _loc.GetString("tab-servers-list-status-none");

                    return "";
            }
        }
    }

    private string WithErrorCode(string text)
    {
        if (_serverListCache.FailureCode is not { } code)
            return text;

        return text + "\n" + _loc.GetString("error-code-label", ("code", code.ToString()));
    }

    [ObservableProperty] private bool _filtersVisible;

    public ServerListFiltersViewModel Filters { get; }

    public ServerListTabViewModel(MainWindowViewModel windowVm)
    {
        Filters = new ServerListFiltersViewModel(windowVm.Cfg, _loc);
        Filters.FiltersUpdated += FiltersOnFiltersUpdated;

        _windowVm = windowVm;
        _serverListCache = Locator.Current.GetRequiredService<ServerListCache>();
        // Helix-Start
        WeakReferenceMessenger.Default.Register<ServerListDisplaySettingsChanged>(this, (_, _) => RaiseServerListDisplayPropertiesChanged());
        // Helix-End

        _serverListCache.AllServers.CollectionChanged += ServerListUpdated;

        _serverListCache.PropertyChanged += (_, args) =>
        {
            switch (args.PropertyName)
            {
                case nameof(ServerListCache.Status):
                    OnPropertyChanged(nameof(ListText));
                    OnPropertyChanged(nameof(SpinnerVisible));
                    OnPropertyChanged(nameof(RefreshEnabled));
                    break;
            }
        };

        _searchThrottle.Tick += (_, _) =>
        {
            // Interval since last search string change has passed, stop the timer and update the list
            _searchThrottle.Stop();
            UpdateSearchedList();
        };

        _loc.LanguageSwitched += () => Filters.UpdatePresentFilters(_serverListCache.AllServers);
    }

    private void FiltersOnFiltersUpdated()
    {
        UpdateSearchedList();
    }

    public override void Selected()
    {
        _serverListCache.RequestInitialUpdate();
    }

    public void RefreshPressed()
    {
        if (!RefreshEnabled)
            return;

        _serverListCache.RequestRefresh();
    }

    public void DirectConnectPressed()
    {
        _windowVm.HomeTab.DirectConnectPressed();
    }

    // Helix-Start
    private void RaiseServerListDisplayPropertiesChanged()
    {
        OnPropertyChanged(nameof(ShowMapColumn));
        OnPropertyChanged(nameof(ShowModeColumn));
        OnPropertyChanged(nameof(ShowPingColumn));
    }
    // Helix-End

    private void ServerListUpdated(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (args.Action == NotifyCollectionChangedAction.Reset)
            _serverViewModels.Clear();

        Filters.UpdatePresentFilters(_serverListCache.AllServers);

        UpdateSearchedList();
    }

    private void UpdateSearchedList()
    {
        var sortList = new List<ServerStatusData>();

        foreach (var server in _serverListCache.AllServers)
        {
            if (!DoesSearchMatch(server))
                continue;

            sortList.Add(server);
        }

        Filters.ApplyFilters(sortList);

        sortList.Sort(ServerSortComparer.Instance);

        var searchedServers = new List<ServerEntryViewModel>(sortList.Count);
        foreach (var server in sortList)
        {
            if (!_serverViewModels.TryGetValue(server.Address, out var vm))
            {
                vm = new ServerEntryViewModel(_windowVm, server, _serverListCache, _windowVm.Cfg);
                _serverViewModels.Add(server.Address, vm);
            }

            searchedServers.Add(vm);
        }

        SearchedServers.SetItems(searchedServers);

        // Helix-Start
        for (var i = 0; i < Math.Min(12, SearchedServers.Count); i++)
        {
            var cacheData = SearchedServers[i].CacheData;
            if (cacheData.Status != ServerStatusCode.Online)
                continue;

            if (cacheData.StatusInfo is not (ServerStatusInfoCode.NotFetched or ServerStatusInfoCode.Error))
                continue;

            ((IServerSource)_serverListCache).UpdateInfoFor(cacheData);
        }
        // Helix-End

        OnPropertyChanged(nameof(ListText));
    }

    private bool DoesSearchMatch(ServerStatusData data)
    {
        if (string.IsNullOrWhiteSpace(SearchString))
            return true;

        return data.Name != null &&
               data.Name.Contains(SearchString, StringComparison.CurrentCultureIgnoreCase);
    }

    private sealed class ServerSortComparer : NotNullComparer<ServerStatusData>
    {
        public static readonly ServerSortComparer Instance = new();

        public override int Compare(ServerStatusData x, ServerStatusData y)
        {
            // Sort by player count descending.
            var res = x.PlayerCount.CompareTo(y.PlayerCount);
            if (res != 0)
                return -res;

            // Sort by name.
            res = string.Compare(x.Name, y.Name, StringComparison.CurrentCultureIgnoreCase);
            if (res != 0)
                return res;

            // Sort by address.
            return string.Compare(x.Address, y.Address, StringComparison.Ordinal);
        }
    }
}
