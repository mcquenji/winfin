using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Winfin.ViewModels;

namespace Winfin.Views;

public sealed partial class Templates : ResourceDictionary
{
    public Templates() => InitializeComponent();

    private void PlayEpisode_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ItemViewModel vm) Navigator.Play(vm.Item, collectionId: vm.CollectionId);
    }

    /// <summary>Play button in the search dropdown.</summary>
    private void PlaySuggestion_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ItemViewModel vm) App.Window.PlaySuggestion(vm.Item);
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is ItemViewModel vm) Navigator.BuildMenu(vm).ShowAt(fe);
    }
}
