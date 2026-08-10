using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ColonizationTracker.Services;

/// <summary>标题栏沉浸式暗色（DWM），使所有弹窗标题栏与深色主题一致
/// （主窗口此前内联实现，弹窗共享此辅助）。</summary>
public static class TitleBarHelper
{
    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private const int DwmwaUseImmersiveDarkMode = 20;

    /// <summary>在构造器中调用：窗口 SourceInitialized 时把标题栏设为深色。</summary>
    public static void ApplyDark(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            var dark = 1;
            DwmSetWindowAttribute(new WindowInteropHelper(window).Handle,
                DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
        };
    }
}
