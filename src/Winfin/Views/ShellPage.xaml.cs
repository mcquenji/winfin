using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Winfin.Core;
using Winfin.Jellyfin;

namespace Winfin.Views;

public sealed partial class ShellPage : Page
{
    public Frame ContentFrame => ContentFrameHost;
    private readonly List<NavigationViewItem> _libraryItems = [];

    public ShellPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        // The built-in settings item is labelled in the OS language; the rest of the app is English.
        Nav.Loaded += (_, _) => { if (Nav.SettingsItem is NavigationViewItem s) s.Content = "Settings"; };
    }

    /// <summary>A library by id or name, once the libraries are loaded (used by developer hooks).</summary>
    public async Task<BaseItemDto?> FindLibraryAsync(string id)
    {
        for (int i = 0; i < 50 && _libraryItems.Count == 0; i++) await Task.Delay(100);
        return _libraryItems.Select(n => n.Tag as BaseItemDto).FirstOrDefault(v => v?.Id == id || string.Equals(v?.Name, id, StringComparison.OrdinalIgnoreCase));
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        AccountItem.Content = App.Settings.Current.UserName ?? "Account";
        if (ContentFrame.Content == null)
        {
            ContentFrame.Navigate(typeof(HomePage));
            Nav.SelectedItem = Nav.MenuItems[0];
        }
        if (_libraryItems.Count == 0) await LoadLibrariesAsync();
    }

    public void TogglePane() => Nav.IsPaneOpen = !Nav.IsPaneOpen;

    private async Task LoadLibrariesAsync()
    {
        try
        {
            var views = await App.Client.GetUserViewsAsync();
            int insertAt = Nav.MenuItems.IndexOf(LibrariesHeader) + 1;
            foreach (var v in views.Items)
            {
                var item = new NavigationViewItem
                {
                    Content = v.Name,
                    Tag = v,
                    Icon = new FontIcon { Glyph = GlyphFor(v.CollectionType, v.Name) },
                };
                _libraryItems.Add(item);
                Nav.MenuItems.Insert(insertAt++, item);
            }
        }
        catch (Exception e)
        {
            Log.Warn("Loading libraries failed: " + e.Message);
        }
    }

    /// <summary>
    /// Icon for a library. Jellyfin has no anime library type (anime libraries are "shows" or "movies"), so a library
    /// named like one gets its own icon instead of looking identical to the TV library next to it.
    /// </summary>
    public static string GlyphFor(string? collectionType, string? name = null)
    {
        if (name != null && System.Text.RegularExpressions.Regex.IsMatch(name, @"anime|アニメ|動畫|动画|애니", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return ""; // palette
        return collectionType switch
        {
            "movies" => "",      // film strip
            "tvshows" => "",     // TV
            "music" => "",       // note
            "musicvideos" => "", // video camera
            "homevideos" => "",  // camera
            "boxsets" => "",     // library shelf
            "photos" => "",      // picture
            "books" => "",       // book
            "livetv" => "",      // broadcast
            "playlists" => "",   // music list
            _ => "",             // folder
        };
    }

    private async void Nav_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        var transition = new EntranceNavigationTransitionInfo();
        if (args.IsSettingsInvoked)
        {
            ContentFrame.Navigate(typeof(SettingsPage), null, transition);
            return;
        }
        if (args.InvokedItemContainer is not NavigationViewItem item) return;
        switch (item.Tag)
        {
            case "home": ContentFrame.Navigate(typeof(HomePage), null, transition); break;
            case "favorites": ContentFrame.Navigate(typeof(LibraryPage), LibraryArgs.Favorites(), transition); break;
            case "account": await ShowAccountMenuAsync(); break;
            case BaseItemDto lib: ContentFrame.Navigate(typeof(LibraryPage), LibraryArgs.ForLibrary(lib), transition); break;
        }
    }

    private async Task ShowAccountMenuAsync()
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = App.Window.CurrentTheme,
            Title = App.Settings.Current.UserName,
            Content = $"Signed in to {App.Settings.Current.ServerName} ({App.Settings.Current.ServerUrl})",
            PrimaryButtonText = "Sign out",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await SignOutAsync();
    }

    public static async Task SignOutAsync()
    {
        var s = App.Settings.Current;
        await App.Client.LogoutAsync();
        if (s.ServerId != null && s.UserId != null) Secrets.Set(Secrets.JellyfinToken(s.ServerId, s.UserId), null);
        s.UserId = null;
        App.Settings.SaveNow();
        App.Window.SignedOut();
    }

    private void ContentFrame_Navigated(object sender, NavigationEventArgs e)
    {
        App.Window.UpdateChrome();
        if (e.SourcePageType != typeof(SearchPage)) App.Window.SetSearchText("");
        // Keep nav selection in sync with back navigation.
        if (e.SourcePageType == typeof(HomePage)) Nav.SelectedItem = Nav.MenuItems[0];
        else if (e.SourcePageType == typeof(SettingsPage)) Nav.SelectedItem = Nav.SettingsItem;
        else if (e.SourcePageType == typeof(LibraryPage) && e.Parameter is LibraryArgs la)
            Nav.SelectedItem = la.IsFavorites ? Nav.MenuItems[1] : _libraryItems.FirstOrDefault(i => (i.Tag as BaseItemDto)?.Id == la.ParentId) ?? Nav.SelectedItem;
    }
}
