using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Winfin.Player.Mpv;

namespace Winfin.Views;

/// <summary>Timing, size, position and styling of the subtitles, for the video that's playing. Shown in the subtitle menu.</summary>
public sealed partial class SubtitleOptionsPanel : UserControl
{
    private readonly Func<MpvPlayer?> _player;
    private readonly Action<double> _raise;
    private readonly bool _ready;

    /// <param name="player">The current player, or null once it's closed.</param>
    /// <param name="raised">How far the subtitles are raised, in percent of the picture's height.</param>
    /// <param name="raise">Raises them to a new height.</param>
    public SubtitleOptionsPanel(Func<MpvPlayer?> player, double raised, Action<double> raise)
    {
        _player = player;
        _raise = raise;
        InitializeComponent();
        var mpv = player();
        DelayText.Text = DelayLabel(mpv?.SubDelay ?? 0);
        ScaleSlider.Value = mpv?.GetDouble("sub-scale") ?? 1;
        RaiseSlider.Value = raised;
        var styling = mpv?.GetString("sub-ass-override") ?? "scale";
        StylingChoice.SelectedItem = StylingChoice.Items.Cast<RadioButton>().FirstOrDefault(i => (string)i.Tag == styling) ?? StylingChoice.Items[1];
        UpdateHeaders();
        _ready = true;
    }

    public void FocusFirst() => FirstControl.Focus(FocusState.Keyboard);

    private void UpdateHeaders()
    {
        // ValueChanged also fires while the panel is still being built, before both sliders exist.
        if (ScaleSlider == null || RaiseSlider == null) return;
        ScaleSlider.Header = FormattableString.Invariant($"Size: {ScaleSlider.Value:0.00}×");
        RaiseSlider.Header = $"Raise subtitles: {RaiseSlider.Value:0} %";
    }

    private static string DelayLabel(double v) => v == 0 ? "Timing: in sync with the file"
        : v < 0 ? FormattableString.Invariant($"Timing: {-v:0.0} s earlier") : FormattableString.Invariant($"Timing: {v:0.0} s later");

    private void Delay_Click(object sender, RoutedEventArgs e)
    {
        if (_player() is not { } mpv || sender is not Button { Tag: string tag }) return;
        double d = double.Parse(tag, CultureInfo.InvariantCulture);
        double v = d == 0 ? 0 : Math.Round(mpv.SubDelay + d, 2);
        mpv.SetProperty("sub-delay", v);
        DelayText.Text = DelayLabel(v);
    }

    private void Scale_Changed(object sender, RangeBaseValueChangedEventArgs e)
    {
        UpdateHeaders();
        if (_ready) _player()?.SetProperty("sub-scale", e.NewValue);
    }

    private void Raise_Changed(object sender, RangeBaseValueChangedEventArgs e)
    {
        UpdateHeaders();
        if (_ready) _raise(Math.Round(e.NewValue));
    }

    private void Styling_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && StylingChoice.SelectedItem is RadioButton { Tag: string v }) _player()?.SetProperty("sub-ass-override", v);
    }
}

/// <summary>
/// A menu entry that holds controls instead of a command. Menus only take menu items, so this is one that ignores
/// clicks and keys: a normal item would run and close the menu on every click inside it.
/// </summary>
public sealed partial class MenuFlyoutPanelItem : MenuFlyoutItem
{
    private readonly UIElement _panel;

    public MenuFlyoutPanelItem(UIElement panel)
    {
        _panel = panel;
        IsTabStop = false;
        Template = (ControlTemplate)Application.Current.Resources["MenuFlyoutPanelItemTemplate"];
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("Host") is Border host) host.Child = _panel;
    }

    // Deliberately without the base calls, which press and run the item.
    protected override void OnPointerPressed(PointerRoutedEventArgs e) => e.Handled = true;
    protected override void OnPointerReleased(PointerRoutedEventArgs e) => e.Handled = true;
    protected override void OnKeyDown(KeyRoutedEventArgs e) { }
    protected override void OnKeyUp(KeyRoutedEventArgs e) { }

    /// <summary>A plain container for screen readers, not something to invoke.</summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
}
