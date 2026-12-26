using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DynamicData;
using DynamicData.Alias;
using Microsoft.Toolkit.Mvvm.ComponentModel;
using Microsoft.Toolkit.Mvvm.Messaging;
using Splat;
using SS14.Launcher.Localization;
using SS14.Launcher.Models.Data;
using SS14.Launcher.Models.ServerStatus;
using SS14.Launcher.Models.Helix;
using SS14.Launcher.Utility;
using SS14.Launcher.Views;

namespace SS14.Launcher.ViewModels.MainWindowTabs;

public partial class HomePageViewModel : MainWindowTabViewModel
{
    public MainWindowViewModel MainWindowViewModel { get; }
    private readonly DataManager _cfg;
    private readonly ServerStatusCache _statusCache = new ServerStatusCache();
    private readonly ServerListCache _serverListCache;
    // Helix-Start
    private readonly RecentServerManager _recentServerManager;
    // Helix-End

    public HomePageViewModel(MainWindowViewModel mainWindowViewModel)
    {
        MainWindowViewModel = mainWindowViewModel;
        _cfg = Locator.Current.GetRequiredService<DataManager>();
        _serverListCache = Locator.Current.GetRequiredService<ServerListCache>();
        // Helix-Start
        _recentServerManager = Locator.Current.GetRequiredService<RecentServerManager>();
        _recentServerManager.Entries.CollectionChanged += (_, _) => RebuildRecentServers();
        WeakReferenceMessenger.Default.Register<ServerListDisplaySettingsChanged>(this, (_, _) => RaiseServerListDisplayPropertiesChanged());
        // Helix-End
        _serverListCache.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ServerListCache.Status))
            {
                OnPropertyChanged(nameof(RefreshEnabled));
            }
        };

        _cfg.FavoriteServers
            .Connect()
            .Select(x => new ServerEntryViewModel(MainWindowViewModel, _statusCache.GetStatusFor(x.Address), x, _statusCache, _cfg) { ViewedInFavoritesPane = true })
            .OnItemAdded(a =>
            {
                if (IsSelected)
                {
                    _statusCache.InitialUpdateStatus(a.CacheData);
                    PreloadInfo(a);
                }
            })
            // Removed favorites must not keep being refreshed (and queried) from the cache.
            .OnItemRemoved(a => _statusCache.Remove(a.CacheData.Address))
            .SortAndBind(out var favorites, Comparer<ServerEntryViewModel>.Create((a, b) => {
                var dc = a.Favorite!.RaiseTime.CompareTo(b.Favorite!.RaiseTime);
                if (dc != 0)
                {
                    return -dc;
                }
                return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            }))
            .Subscribe(_ =>
            {
                FavoritesEmpty = favorites.Count == 0;
            });

        Favorites = favorites;
        // Helix-Start
        RebuildRecentServers();
        // Helix-End
    }

    public ReadOnlyObservableCollection<ServerEntryViewModel> Favorites { get; }
    public ObservableCollection<ServerEntryViewModel> Suggestions { get; } = new();
    // Helix-Start
    public ObservableCollection<ServerEntryViewModel> RecentServers { get; } = new();
    // Helix-End

    [ObservableProperty] private bool _favoritesEmpty = true;
    // Helix-Start
    [ObservableProperty] private bool _recentServersEmpty = true;
    // Helix-End

    public override string Name => LocalizationManager.Instance.GetString("tab-home-title");
    public Control? Control { get; set; }
    // Helix-Start
    public bool ShowMapColumn => _cfg.GetCVar(CVars.ServerListShowMap);
    public bool ShowModeColumn => _cfg.GetCVar(CVars.ServerListShowMode);
    public bool ShowPingColumn => _cfg.GetCVar(CVars.ServerListShowPing);
    // Helix-End

    public bool RefreshEnabled => _serverListCache.Status != RefreshListStatus.UpdatingMaster;

    public async void DirectConnectPressed()
    {
        if (!TryGetWindow(out var window))
        {
            return;
        }

        // Helix-Start
        var res = await new DirectConnectDialog().ShowDialog<string?>(window);
        // Helix-End
        if (res == null)
        {
            return;
        }

        ConnectingViewModel.StartConnect(MainWindowViewModel, res);
    }

    public async void AddFavoritePressed()
    {
        if (!TryGetWindow(out var window))
        {
            return;
        }

        var dialog = new AddFavoriteDialog(
            null,
            null,
            address => _cfg.FavoriteServers.Lookup(address).HasValue,
            editing: false);

        // Null if the dialog was closed without adding anything.
        if (await dialog.ShowDialog<(string name, string address)?>(window) is not { } result)
        {
            return;
        }

        try
        {
            // No name means the favorite shows the name the server reports.
            _cfg.AddFavoriteServer(new FavoriteServer(string.IsNullOrEmpty(result.name) ? null : result.name, result.address));
            _cfg.CommitConfig();
        }
        catch (ArgumentException)
        {
            // The dialog doesn't allow an address that is already a favorite, so this should not happen.
        }
    }

    private bool TryGetWindow([NotNullWhen(true)] out Window? window)
    {
        window = (Control is null ? null : TopLevel.GetTopLevel(Control)) as Window;
        return window != null;
    }

    public void RefreshPressed()
    {
        if (!RefreshEnabled)
            return;

        _statusCache.Refresh();
        _serverListCache.RequestRefresh();
    }

    // Helix-Start
    public void ClearRecentServersPressed()
    {
        _recentServerManager.Clear();
    }
    // Helix-End

    public override void Selected()
    {
        foreach (var favorite in Favorites)
        {
            _statusCache.InitialUpdateStatus(favorite.CacheData);
            PreloadInfo(favorite);
        }

        // Helix-Start
        foreach (var recent in RecentServers)
        {
            _statusCache.InitialUpdateStatus(recent.CacheData);
            PreloadInfo(recent);
        }
        // Helix-End

        _serverListCache.RequestInitialUpdate();
    }

    // Helix-Start
    private void RaiseServerListDisplayPropertiesChanged()
    {
        OnPropertyChanged(nameof(ShowMapColumn));
        OnPropertyChanged(nameof(ShowModeColumn));
        OnPropertyChanged(nameof(ShowPingColumn));
    }
    // Helix-End

    // Helix-Start
    private void RebuildRecentServers()
    {
        RecentServers.Clear();

        foreach (var entry in _recentServerManager.Entries)
        {
            var statusData = _statusCache.GetStatusFor(entry.Address);
            var vm = new ServerEntryViewModel(
                MainWindowViewModel,
                new ServerStatusDataWithFallbackName(statusData, entry.DisplayName),
                _statusCache,
                _cfg);

            RecentServers.Add(vm);

            if (IsSelected)
            {
                _statusCache.InitialUpdateStatus(vm.CacheData);
                PreloadInfo(vm);
            }
        }

        RecentServersEmpty = RecentServers.Count == 0;
    }

    private void PreloadInfo(ServerEntryViewModel viewModel)
    {
        if (viewModel.CacheData.Status != ServerStatusCode.Online)
            return;

        if (viewModel.CacheData.StatusInfo is not (ServerStatusInfoCode.NotFetched or ServerStatusInfoCode.Error))
            return;

        ((IServerSource)_statusCache).UpdateInfoFor(viewModel.CacheData);
    }
    // Helix-End
}
