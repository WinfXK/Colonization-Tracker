using System.IO;
using System.Windows;
using System.Windows.Threading;
using ColonizationTracker.Data;
using ColonizationTracker.Models;
using ColonizationTracker.ViewModels;
using ColonizationTracker.Views;

namespace ColonizationTracker;

public partial class App : Application
{
    private DatabaseService? _db;
    private MainViewModel? _vm;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            LogStartup($"Dispatcher 未处理异常: {args.Exception}");
            MessageBox.Show($"发生未处理的错误:\n{args.Exception.Message}\n\n程序将继续运行。",
                "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        try
        {
            _db = OpenDatabase();
            if (_db is null)
            {
                LogStartup("OpenDatabase 返回 null，退出");
                Shutdown(1);
                return;
            }

            var store = new JournalEventStore(_db);
            _vm = new MainViewModel(_db, store);
            var window = new MainWindow(_vm);
            MainWindow = window;
            window.Show();
            LogStartup($"主窗口已显示，启动 DB: {_db.DbPath}");

            _vm.AttachOverlayToMainWindow(); // 主窗口创建后挂接悬浮窗激活/失活（锁定态激活隐藏）
            _vm.RestartWatcher();
            LogStartup("日志监听已启动");
        }
        catch (Exception ex)
        {
            LogStartup($"启动失败: {ex}");
            MessageBox.Show($"启动失败:\n{ex.Message}\n\n详细信息见日志文件:\n{StartupLogPath}",
                "启动错误", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static string StartupLogPath =>
        Path.Combine(Path.GetTempPath(), "colonization_startup.log");

    private static void LogStartup(string msg)
    {
        try
        {
            File.AppendAllText(StartupLogPath,
                $"[{DateTime.Now:HH:mm:ss.fff}] {msg}\n");
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _vm?.StopWatcher();
        _db?.Dispose();
        base.OnExit(e);
    }

    /// <summary>打开数据库；损坏时询问备份重建（不静默删库）。</summary>
    private DatabaseService? OpenDatabase()
    {
        var path = AppSettings.DefaultDbPath;
        try
        {
            return new DatabaseService(path);
        }
        catch (DatabaseCorruptException)
        {
            var result = MessageBox.Show(
                $"数据库文件损坏:\n{path}\n\n是否备份为 .corrupt 并重建新库？\n" +
                "（备份文件保留原数据，可尝试手动恢复）",
                "数据库损坏", MessageBoxButton.YesNo, MessageBoxImage.Error);
            if (result == MessageBoxResult.No) return null;

            try
            {
                var backup = path + $".corrupt.{DateTime.Now:yyyyMMddHHmmss}";
                File.Copy(path, backup, overwrite: true);
                File.Delete(path);
                File.Delete(path + "-wal");
                File.Delete(path + "-shm");
                return new DatabaseService(path);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"重建失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return null;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法打开数据库:\n{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }
    }
}
