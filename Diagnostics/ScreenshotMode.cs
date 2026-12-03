using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace EsportsDirector.Diagnostics;

/// <summary>2.3.3 修复：旧截图探针文件在编辑中损坏，这里保留最小可用的截图入口。</summary>
public static class ScreenshotMode
{
    public static void Run(string[] args)
    {
        if (!args.Any(a => a.Equals("--screenshot", StringComparison.OrdinalIgnoreCase)))
            return;

        string? output = GetArg(args, "--screenshot");
        if (string.IsNullOrWhiteSpace(output)) return;

        var main = new UI.MainWindow { AutoSaveOnClose = false };
        if (args.Any(a => a.Equals("--newflow", StringComparison.OrdinalIgnoreCase)))
            main.EnableNewFlowLayoutForProbe();

        if (int.TryParse(GetArg(args, "--window-width"), out int width) && width > 800)
            main.Width = width;
        if (int.TryParse(GetArg(args, "--window-height"), out int height) && height > 400)
            main.Height = height;

        main.Show();
        Pump(300);

        if (args.Any(a => a.Equals("--normal-sim", StringComparison.OrdinalIgnoreCase)))
        {
            main.Project.Schedule.Clear();
            main.Project.Schedule.GetOrCreate(1, Core.MatchHalf.Upper);
            main.RefreshSchedulePanel();
            bool entered = main.ConfirmPreMatch(animate: false);
            Pump(500);
            Console.WriteLine("NORMAL-SIM entered=" + entered
                + " halves=" + main.Project.Schedule.Halves.Count
                + " cards=" + (main.SchedulePanelForProbe?.Cards.Count ?? -1)
                + " cur=" + (main.SchedulePanelForProbe?.CurrentCardIndexForProbe ?? -1)
                + " title=" + (main.SchedulePanelForProbe?.CurrentCardTitleForProbe ?? ""));
        }

        string? state = GetArg(args, "--match-state");
        if (string.Equals(state, "in-match", StringComparison.OrdinalIgnoreCase))
        {
            main.EnterInMatchForProbe(animate: false);
            Pump(300);
        }

        string? flowState = GetArg(args, "--flow-state");
        if (flowState != null
            && Enum.TryParse<UI.Flow.FlowStepKind>(flowState, true, out var flowKind))
        {
            main.JumpFlowStateForProbe(flowKind);
            Pump(300);
        }

        if (args.Any(a => a.Equals("--emergency", StringComparison.OrdinalIgnoreCase)))
        {
            main.LiveToggleEmergency();
            Pump(200);
        }

        if (args.Any(a => a.Equals("--flow-bo", StringComparison.OrdinalIgnoreCase)))
        {
            main.LiveJumpTo(Core.LiveSegment.PostGame, 1);
            Pump(300);
        }

        if (args.Any(a => a.Equals("--bo2-test", StringComparison.OrdinalIgnoreCase)))
        {
            main.JumpFlowStateForProbe(UI.Flow.FlowStepKind.BoScore);
            Pump(300);
            main.NewFlowControl.RaiseNextForProbe();
            Pump(500);
        }

        if (args.Any(a => a.Equals("--bo2-rotation", StringComparison.OrdinalIgnoreCase)))
        {
            main.NewFlowControl.ExpandRotationForProbe();
            Pump(300);
        }

        if (args.Any(a => a.Equals("--next-state-test", StringComparison.OrdinalIgnoreCase)))
        {
            main.NewFlowControl.RaiseNextForProbe();
            Pump(300);
            main.NewFlowControl.RaiseNextForProbe();
            Pump(300);
            Console.WriteLine("NEXT-TEST live=" + main.LiveSegmentForProbe
                + " rail=" + main.NewFlowControl.Rail.CurrentStepForProbe);
        }

        if (args.Any(a => a.Equals("--jump-test", StringComparison.OrdinalIgnoreCase)))
        {
            main.NewFlowControl.RaiseJumpForProbe();
            Pump(300);
            Console.WriteLine("JUMP-TEST windows="
                + System.Windows.Application.Current.Windows.OfType<UI.FlowJumpWindow>().Count());
        }

        if (args.Any(a => a.Equals("--player-info-test", StringComparison.OrdinalIgnoreCase)))
        {
            for (int i = 0; i < 3; i++)
            {
                main.OpenPlayerInfoForProbe();
                Pump(250);
                main.ClosePlayerInfoForProbe();
                Pump(250);
            }
        }

        int delay = int.TryParse(GetArg(args, "--delay"), out int parsedDelay)
            ? Math.Clamp(parsedDelay, 100, 10000)
            : 800;
        Pump(delay);

        main.UpdateLayout();
        int pixelWidth = Math.Max(1, (int)Math.Ceiling(main.ActualWidth));
        int pixelHeight = Math.Max(1, (int)Math.Ceiling(main.ActualHeight));
        var bitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(main);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)) ?? ".");
        using (FileStream stream = File.Create(output))
            encoder.Save(stream);
        Console.WriteLine($"截图已保存：{Path.GetFullPath(output)}");
        main.Close();
        Application.Current.Shutdown();
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(1, milliseconds)) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static string? GetArg(string[] args, string name)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                return i + 1 < args.Length ? args[i + 1] : null;
        }
        return null;
    }
}
