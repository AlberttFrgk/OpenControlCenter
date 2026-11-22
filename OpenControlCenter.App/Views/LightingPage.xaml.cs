using System.ComponentModel;
using OpenControlCenter.App.Helpers;
using OpenControlCenter.App.Services;
using OpenControlCenter.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;

namespace OpenControlCenter.App.Views;

public sealed partial class LightingPage : Page
{
    private readonly UserSelectionSync _brightnessSync;
    private readonly UserSelectionSync _speedSync;
    private readonly UserSelectionSync _effectSync;
    private bool _pageReady;

    public LightingPage()
    {
        ViewModel = App.Current.Services.GetRequiredService<LightingViewModel>();
        Loc = App.Current.Services.GetRequiredService<LocService>();
        InitializeComponent();

        _brightnessSync = new UserSelectionSync(
            BrightnessSegmented,
            DispatcherQueue,
            () => ViewModel.IsSnapshotLoaded && BrightnessSegmented.SelectedIndex >= 0,
            () => ViewModel.SelectBrightnessStep(BrightnessSegmented.SelectedIndex),
            () =>
            {
                if (BrightnessSegmented.SelectedIndex != ViewModel.BrightnessIndex)
                {
                    BrightnessSegmented.SelectedIndex = ViewModel.BrightnessIndex;
                }
            });

        _speedSync = new UserSelectionSync(
            SpeedSegmented,
            DispatcherQueue,
            () => ViewModel.IsSnapshotLoaded && SpeedSegmented.SelectedIndex >= 0,
            () => ViewModel.SelectAnimationSpeed(SpeedSegmented.SelectedIndex),
            () =>
            {
                if (SpeedSegmented.SelectedIndex != ViewModel.AnimationSpeedIndex)
                {
                    SpeedSegmented.SelectedIndex = ViewModel.AnimationSpeedIndex;
                }
            });

        _effectSync = new UserSelectionSync(
            EffectsList,
            DispatcherQueue,
            () => ViewModel.IsSnapshotLoaded && EffectsList.SelectedItem is KeyboardEffectItem,
            () => ViewModel.SelectEffectItem((KeyboardEffectItem)EffectsList.SelectedItem),
            () =>
            {
                if (!ReferenceEquals(EffectsList.SelectedItem, ViewModel.SelectedEffect))
                {
                    EffectsList.SelectedItem = ViewModel.SelectedEffect;
                }
            });
    }

    public LightingViewModel ViewModel { get; }

    public LocService Loc { get; }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _pageReady = false;
        _brightnessSync.ResetInteraction();
        _speedSync.ResetInteraction();
        _effectSync.ResetInteraction();
        Loaded += OnPageLoaded;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.Attach();
        _brightnessSync.Sync();
        _speedSync.Sync();
        _effectSync.Sync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        Loaded -= OnPageLoaded;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _pageReady = false;
        _brightnessSync.ResetInteraction();
        _speedSync.ResetInteraction();
        _effectSync.ResetInteraction();
        ViewModel.Detach();
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        DispatcherQueue.TryEnqueue(() => _pageReady = true);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(LightingViewModel.BrightnessIndex):
                _brightnessSync.Sync();
                break;
            case nameof(LightingViewModel.AnimationSpeedIndex):
                _speedSync.Sync();
                break;
            case nameof(LightingViewModel.SelectedEffect):
                _effectSync.Sync();
                break;
        }
    }

    private void OnColorPickerColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (!PickerFlyout.IsOpen || ViewModel.IsSyncingUi || !ViewModel.IsSnapshotLoaded)
        {
            return;
        }

        ViewModel.CommitPickerColor(args.NewColor);
    }

    private void HexBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            ViewModel.CommitHexInput(HexBox.Text);
            e.Handled = true;
        }
    }

    private void HexBox_LostFocus(object sender, RoutedEventArgs e)
    {
        ViewModel.CommitHexInput(HexBox.Text);
    }

    private void RgbSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_pageReady || ViewModel.IsSyncingUi || !IsLoaded || !ViewModel.IsSnapshotLoaded)
        {
            return;
        }

        ViewModel.CommitRgbSliders(RedSlider.Value, GreenSlider.Value, BlueSlider.Value);
    }

    public void ScrollToPresets()
    {
        PageScroller.UpdateLayout();
        PageScroller.ChangeView(null, Math.Min(360, PageScroller.ScrollableHeight), null, disableAnimation: true);
    }

    private void OnHexRgbGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 520;
        Grid.SetColumnSpan(HexBox, compact ? 2 : 1);
        Grid.SetRow(RgbSlidersGrid, compact ? 1 : 0);
        Grid.SetColumn(RgbSlidersGrid, compact ? 0 : 1);
        Grid.SetColumnSpan(RgbSlidersGrid, compact ? 2 : 1);
    }
}
