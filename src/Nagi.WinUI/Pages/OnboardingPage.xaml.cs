using System.ComponentModel;
using System.Numerics;
using CommunityToolkit.WinUI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Nagi.Presentation.Settings;
using Nagi.Presentation.Shell;
using Nagi.WinUI.Controls;
using Nagi.WinUI.Helpers;

namespace Nagi.WinUI.Pages;

public sealed partial class OnboardingPage : Page, ICustomTitleBarProvider
{
    private const float StepSlideOffset = 32f;
    private const int StepTransitionMs = 500;
    private const int StepStaggerMs = 60;
    private const int StepExitMs = 150;

    private readonly OrderedDictionary<OnboardingStep, FrameworkElement> _steps;
    private OnboardingStep _shownStep;

    public OnboardingPage(OnboardingViewModel viewModel, SettingsViewModel settings)
    {
        InitializeComponent();
        ViewModel = viewModel;
        Settings = settings;

        _steps = new OrderedDictionary<OnboardingStep, FrameworkElement>
        {
            [OnboardingStep.Welcome] = WelcomeScroller,
            [OnboardingStep.Library] = LibraryStep,
            [OnboardingStep.Appearance] = AppearanceStep,
            [OnboardingStep.Listening] = ListeningStep,
            [OnboardingStep.OnlineFeatures] = OnlineFeaturesStep,
            [OnboardingStep.Desktop] = DesktopStep,
            [OnboardingStep.Sharing] = SharingStep,
            [OnboardingStep.Finish] = FinishStep
        };
        StepPips.NumberOfPages = _steps.Count - 1;
        StepPips.MaxVisiblePips = _steps.Count - 1;

        Loaded += OnboardingPage_Loaded;
        Unloaded += OnboardingPage_Unloaded;
    }

    public OnboardingViewModel ViewModel { get; }

    public SettingsViewModel Settings { get; }

    public TitleBar GetAppTitleBarElement() => AppTitleBar;

    private async void OnboardingPage_Loaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        ShowStep(ViewModel.CurrentStep, new Vector3(0f, StepSlideOffset / 2, 0f));

        if (await Windows.Storage.ApplicationData.Current.LocalFolder.TryGetItemAsync("nagi.db") is not null)
            PreviousLibraryNotice.Visibility = Visibility.Visible;

        await Settings.LoadSettingsAsync();
    }

    private void OnboardingPage_Unloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(OnboardingViewModel.CurrentStep)) return;

        var direction = _steps.IndexOf(ViewModel.CurrentStep) > _steps.IndexOf(_shownStep) ? 1f : -1f;
        var outgoing = _steps[_shownStep];
        outgoing.IsHitTestVisible = false;
        ShowStep(ViewModel.CurrentStep, new Vector3(direction * StepSlideOffset, 0f, 0f), StepExitMs / 2);

        CompositionAnimationHelper.AnimateSlideOut(outgoing, new Vector3(-direction * StepSlideOffset / 2, 0f, 0f),
            StepExitMs, () =>
            {
                if (outgoing != _steps[_shownStep]) outgoing.Visibility = Visibility.Collapsed;
            });

        if (_shownStep == OnboardingStep.Welcome)
        {
            Footer.IsHitTestVisible = false;
            CompositionAnimationHelper.AnimateSlideOut(Footer, new Vector3(0f, StepSlideOffset / 2, 0f), StepExitMs,
                () =>
                {
                    if (_shownStep == OnboardingStep.Welcome) Footer.Visibility = Visibility.Collapsed;
                });
        }
    }

    private void ShowStep(OnboardingStep step, Vector3 enterOffset, int entranceDelayMs = 0)
    {
        var outgoing = _steps[_shownStep];
        var lostFocus = FocusManager.GetFocusedElement(XamlRoot) is UIElement focused &&
                        focused.FindAscendantOrSelf<DependencyObject>(ancestor =>
                            ancestor == outgoing || (step == OnboardingStep.Welcome && ancestor == Footer)) is not null
            ? focused.FocusState
            : FocusState.Unfocused;

        if (_shownStep == OnboardingStep.Welcome && step != OnboardingStep.Welcome)
        {
            Footer.IsHitTestVisible = true;
            Footer.Visibility = Visibility.Visible;
            CompositionAnimationHelper.AnimateSlideIn(Footer, new Vector3(0f, StepSlideOffset / 2, 0f),
                StepTransitionMs, entranceDelayMs + StepStaggerMs * 2);
        }

        var element = _steps[step];
        CompositionAnimationHelper.ResetSlide(element);
        element.IsHitTestVisible = true;
        element.Visibility = Visibility.Visible;
        _shownStep = step;

        StepPips.SelectedPageIndex = Math.Max(0, GetPipIndex(step));
        StepScroller.ChangeView(null, 0, null, true);
        var delayMs = entranceDelayMs;
        foreach (var part in GetEntranceElements(element))
        {
            CompositionAnimationHelper.AnimateSlideIn(part, enterOffset, StepTransitionMs, delayMs);
            delayMs += StepStaggerMs;
        }

        if (lostFocus == FocusState.Unfocused) return;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            var shown = _steps[_shownStep];
            shown.UpdateLayout();
            if (FocusManager.FindFirstFocusableElement(shown) is UIElement target) target.Focus(lostFocus);
        });
    }

    private IEnumerable<UIElement> GetEntranceElements(FrameworkElement step) =>
        step is OnboardingStepView stepView ? stepView.EntranceElements : WelcomeStep.Children;

    private void StepPips_SelectedIndexChanged(PipsPager sender, PipsPagerSelectedIndexChangedEventArgs args)
    {
        var step = _steps.GetAt(sender.SelectedPageIndex + 1).Key;
        if (step == ViewModel.CurrentStep || ViewModel.CurrentStep == OnboardingStep.Welcome) return;

        if (ViewModel.GoToStepCommand.CanExecute(step)) ViewModel.GoToStepCommand.Execute(step);
        else sender.SelectedPageIndex = GetPipIndex(ViewModel.CurrentStep);
    }

    private int GetPipIndex(OnboardingStep step) => _steps.IndexOf(step) - 1;
}
