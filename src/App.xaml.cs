using Microsoft.UI.Xaml;

namespace WinuiClicker;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();

        // 界面上任何未处理异常：记录并吞掉，避免整个程序退出
        UnhandledException += (_, args) =>
        {
            Log.Write("[隔离] 界面未处理异常: " + args.Exception);
            FaultGuard.Register("ui", args.Exception, 0);
            args.Handled = true;
        };

        // 后台线程的致命异常：只能记录（进程会结束，但至少留下现场）
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Write("[致命] 未处理异常: " + e.ExceptionObject);

        // 未观察的任务异常：标记已观察，防止进程退出
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Write("[隔离] 未观察的任务异常: " + e.Exception);
            e.SetObserved();
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            _window = new MainWindow();
            _window.Activate();
        }
        catch (Exception ex)
        {
            Log.Write("[致命] 主窗口创建失败: " + ex);
        }
    }
}
