using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AIRoom.Core;
using AIRoom.Shell.Data;
using AIRoom.Workbench;

namespace AIRoom.Shell.Editor;

public partial class EditorWindow
{
    private sealed record RehearsalOption(string Name, StudioTarget Target);
    private readonly Stopwatch _rehearsalClock = new();
    private DispatcherTimer _rehearsalTimer;
    private Rehearsal.Report _report;
    private bool _bindingActions;
    private bool _playingTick;
    private StudioTarget PickedAction => (ActionChoice.SelectedItem as RehearsalOption)?.Target;

    private static string ActivityLabel(string verb) => EditorText.T(verb switch
    {
        "drink" => "editor.rehearsalDrink", "look" => "editor.rehearsalLook",
        "work" => "editor.rehearsalWork", _ => "editor.rehearsalRest"
    });

    private static string ContentsLabel(string fill) => EditorText.T(fill switch
    {
        "full" => "editor.fillFull", "half" => "editor.fillHalf",
        "empty" => "editor.fillEmpty", _ => "editor.rehearsalNoBinding"
    });

    private static bool CanRun(StudioTarget target) => target != null &&
        (target.Verb != "drink" || target.Status == "available");

    private void RefreshRehearsal(bool edited)
    {
        if (_document == null || ActionChoice == null) return;
        var prior = PickedAction;
        StopRehearsal();
        _bindingActions = true;
        try
        {
            var baseline = Rehearsal.Run(_document.Snapshot());
            var choices = baseline.Before.Targets.OrderBy(t => t.Verb switch
                { "drink" => 0, "look" => 1, "work" => 2, _ => 3 })
                .Select(t => new RehearsalOption(ActivityLabel(t.Verb) + "  ·  " +
                    (string.IsNullOrEmpty(t.Label) ? t.Id : t.Label), t)).ToList();
            ActionChoice.ItemsSource = choices;
            ActionChoice.SelectedItem = choices.FirstOrDefault(x => x.Target.Id == prior?.Id && x.Target.Verb == prior.Verb)
                ?? choices.FirstOrDefault(x => CanRun(x.Target)) ?? choices.FirstOrDefault();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            ActionChoice.ItemsSource = null;
            ShellLog.Info("Rehearsal unavailable: " + ex.Message);
        }
        finally { _bindingActions = false; }
        PreviewAction(edited);
    }

    private void ActionChoice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_bindingActions && _document != null && _bottomTab == "rehearsal") PreviewAction(false);
    }

    private void PreviewAction(bool edited)
    {
        StopRehearsal();
        _report = null;
        ActionBeats.Children.Clear();
        ActionScrub.IsEnabled = false;
        ActionScrub.Visibility = Visibility.Collapsed;
        ActionScrub.Value = 0;
        ActionClock.Text = string.Empty;
        RehearsalMessage.Visibility = Visibility.Visible;
        var target = PickedAction;
        bool ready = CanRun(target);
        RehearsalRun.IsEnabled = ready;
        RehearsalReset.IsEnabled = false;
        LocateAction.IsEnabled = ActionChoice.IsEnabled = target != null;
        ActionStatus.Foreground = ResourceBrush(ready ? "AccentTextBrush" : "WarningBrush");
        ActionStatus.Text = EditorText.T(target switch
        {
            null => "editor.rehearsalNoBinding",
            { Status: "empty" } => "editor.rehearsalNoWater",
            { Status: "unreachable" } => "editor.rehearsalFar",
            { Status: "busy" } => "editor.rehearsalBusy",
            { Status: "available" } => "editor.rehearsalAvailable",
            _ => ready ? "editor.rehearsalReadyToRun" : "editor.rehearsalNoBinding"
        });

        string Centimetres(float metres) => (metres * 100).ToString("0.#", CultureInfo.CurrentCulture);
        var reach = target?.Reach;
        ActionDetail.Text = reach == null ? EditorText.T("editor.rehearsalNoClip") :
            EditorText.F("editor.rehearsalDistance", ("reach", Centimetres(reach.MaxReachM)),
                ("distance", Centimetres(reach.DistanceM)));
        ActionDetail.ToolTip = ActionDetail.Text;
        if (!ready)
        {
            ActionTitle.Text = target == null ? EditorText.T("editor.rehearsalMissing") : ActionStatus.Text;
            RehearsalMessage.Text = EditorText.T(target == null
                ? (_document.Room.Start == null ? "editor.rehearsalEmpty" : "editor.rehearsalInvalid")
                : "editor.rehearsalWait");
            if (reach?.Failure == "too_far" && reach.SuggestedWorldDelta != null)
                RehearsalMessage.Text = EditorText.F("editor.rehearsalMove",
                    ("cm", Math.Ceiling((reach.DistanceM - reach.MaxReachM) * 100)));
            return;
        }

        var report = Rehearsal.Run(_document.Snapshot(), target.Verb, target.Id, sampleMs: 40);
        if (report.Choice == null) return;
        _report = report;
        RehearsalMessage.Visibility = Visibility.Collapsed;
        ActionScrub.Maximum = report.DurationMs;
        ActionScrub.IsEnabled = true;
        ActionScrub.Visibility = Visibility.Visible;
        foreach (var state in report.Checkpoints)
        {
            string label = EditorText.T(state.Action?.Phase switch
            {
                "lift" => "editor.rehearsalGrip", "sip" => "editor.rehearsalSip",
                "settle" => "editor.rehearsalSetDown", "recover" => "editor.rehearsalRecover",
                "look" => "editor.rehearsalLookAt", _ => "editor.rehearsalStart"
            });
            AddBeat((int)(state.At - report.Before.At).TotalMilliseconds, label);
        }
        AddBeat(report.DurationMs, EditorText.T(report.After.LastAction?.Outcome is null or "completed"
            ? "editor.rehearsalFinish" : "editor.rehearsalFailed"));
        ShowMoment(0, false);
        if (edited) ActionTitle.Text = EditorText.T("editor.rehearsalStale");
    }

    private static string Timecode(int ms) => TimeSpan.FromMilliseconds(ms).ToString(@"mm\:ss\.ff", CultureInfo.InvariantCulture);

    private void AddBeat(int ms, string label)
    {
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new TextBlock { Text = Timecode(ms), FontFamily = new FontFamily("Consolas"),
            HorizontalAlignment = HorizontalAlignment.Center, FontSize = 11, Foreground = ResourceBrush("MutedBrush") });
        panel.Children.Add(new TextBlock { Text = label, HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 3, 0, 0), FontSize = 12.5, FontWeight = FontWeights.SemiBold,
            Foreground = ResourceBrush("TextStrongBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
        var button = new Button
        {
            Tag = ms, Content = panel, Style = AppStyle("SecondaryButton"), Height = 52,
            MinWidth = 0, Margin = new Thickness(0, 0, 7, 0), Padding = new Thickness(5, 0, 5, 0),
            Cursor = Cursors.Hand, ToolTip = label + "  ·  " + Timecode(ms)
        };
        button.Click += (_, _) => { StopClock(); SeekAction(ms); };
        ActionBeats.Children.Add(button);
    }

    private void ShowMoment(int ms, bool showArm)
    {
        if (_report == null) return;
        bool completed = ms >= _report.DurationMs;
        var beat = ActionBeats.Children.OfType<Button>().LastOrDefault(b => (int)b.Tag <= ms);
        foreach (Button button in ActionBeats.Children)
        {
            button.SetResourceReference(BackgroundProperty, button == beat ? "AccentSoftBrush" : "EditorPanelRaisedBrush");
            button.SetResourceReference(BorderBrushProperty, button == beat ? "AccentLineBrush" : "EditorBorderBrush");
        }
        var view = _report.Samples.LastOrDefault(s => s.TimeMs <= ms);
        Viewport.SetRehearsalArm(showArm ? view?.Arm : null);
        ActionClock.Text = Timecode(ms) + "  /  " + Timecode(_report.DurationMs);
        var action = _report.Choice;
        var info = new List<string> { ActivityLabel(action.Verb) };
        if (action.Verb == "drink")
        {
            var before = _report.Before.Targets.Single(t => t.Id == action.Target && t.Verb == "drink");
            string fill = view?.Fill ?? before.Fill;
            info.Add(before.Fill == fill ? ContentsLabel(fill) : EditorText.F("editor.rehearsalPour",
                ("before", ContentsLabel(before.Fill)), ("after", ContentsLabel(fill))));
            if (showArm) info.Add(EditorText.T(completed ? "editor.rehearsalResumed" : "editor.rehearsalPaused"));
        }
        if (!showArm) info.Add(EditorText.F("editor.rehearsalDuration", ("seconds",
            (_report.DurationMs / 1000.0).ToString("0.##", CultureInfo.CurrentCulture))));
        else if (completed) info.Add(EditorText.T(_report.After.LastAction?.Outcome is null or "completed"
            ? "editor.rehearsalDone" : "editor.rehearsalFailed"));
        ActionTitle.Text = string.Join("   ·   ", info);
        RehearsalReset.IsEnabled = showArm || ms != 0;
    }

    private void RunRehearsal_Click(object sender, RoutedEventArgs e)
    {
        if (_report == null) return;
        StopClock();
        if (_settings.Common.ReduceMotion) { SeekAction(_report.DurationMs); return; }
        _rehearsalTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Background,
            RehearsalTick, Dispatcher);
        _rehearsalClock.Restart();
        SeekAction(0);
        _rehearsalTimer.Start();
    }

    private void RehearsalTick(object sender, EventArgs e)
    {
        if (_report == null || _closed || _bottomTab != "rehearsal") { StopRehearsal(); return; }
        int ms = (int)Math.Min(_report.DurationMs, _rehearsalClock.ElapsedMilliseconds);
        SeekAction(ms);
        if (ms == _report.DurationMs) StopClock();
    }

    private void SeekAction(int ms)
    {
        _playingTick = true;
        try { ActionScrub.Value = ms; }
        finally { _playingTick = false; }
        ShowMoment(ms, true);
    }

    private void ActionScrub_Begin(object sender, MouseButtonEventArgs e) => StopClock();
    private void ActionScrub_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_playingTick || _report == null) return;
        StopClock();
        ShowMoment((int)e.NewValue, true);
    }

    private void ResetRehearsal_Click(object sender, RoutedEventArgs e) => PreviewAction(false);

    private void LocateAction_Click(object sender, RoutedEventArgs e)
    {
        if (PickedAction == null) return;
        var selection = ResolveSelection("obj:" + PickedAction.Id);
        if (selection == null) return;
        ChangeSelection(selection, true);
        FocusSelection();
        Viewport.FrameReach(PickedAction.Reach);
    }

    private void StopClock()
    {
        _rehearsalTimer?.Stop();
        _rehearsalClock.Stop();
    }

    private void StopRehearsal()
    {
        StopClock();
        Viewport?.SetRehearsalArm(null);
    }
}
