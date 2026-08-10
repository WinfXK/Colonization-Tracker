using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using ColonizationTracker.Services;

namespace ColonizationTracker.Views;

/// <summary>
/// 悬浮窗（本站欠购清单）：无边框置顶半透明、不抢焦点。
/// 未锁定：可拖动到任意位置、点 🔓 按钮锁定；锁定：WS_EX_TRANSPARENT 鼠标穿透，
/// 操作落到背后应用，解锁只能走设置对话框。拖动结束触发 <see cref="Moved"/> 供持久化位置。
/// </summary>
public partial class FloatingOverlayWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x20;
    private const int WS_EX_LAYERED = 0x80000;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private bool _locked = true;
    private bool _restored; // 已应用持久化位置（否则 OnLoaded 用默认右缘顶部）
    private IntPtr _hwnd;

    /// <summary>拖动结束（位置已变化），供外部持久化 Left/Top。</summary>
    public event Action? Moved;
    /// <summary>锁定状态变更（按钮点击锁定后），供外部写入设置。</summary>
    public event Action? LockStateChanged;

    public FloatingOverlayWindow()
    {
        InitializeComponent();
    }

    /// <summary>锁定状态：锁定 = 鼠标穿透不可交互（按钮隐藏、不可拖动）。</summary>
    public bool Locked
    {
        get => _locked;
        set
        {
            if (_locked == value) return;
            _locked = value;
            ApplyLockVisual();
            ApplyClickThrough();
        }
    }

    /// <summary>更新分组欠购清单。标题与分割线语义由调用方决定：
    /// 组 Label 为 null → 直接列于标题下（本站确认有售）；非 null → 分割线+文本分隔。</summary>
    public void UpdateGroups(string title, IReadOnlyList<ShortfallGroup> groups)
    {
        TitleText.Text = title;
        GroupControl.ItemsSource = groups;
        EmptyText.Visibility = groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = "无欠购材料";
    }

    /// <summary>恢复持久化的窗口位置。两值均为 NaN（未设置过）→ 走 OnLoaded 默认右缘顶部；
    /// 仅缺一个时用默认补位。须在 Show 前调用。</summary>
    public void RestorePosition(double left, double top)
    {
        if (double.IsNaN(left) && double.IsNaN(top)) return; // 未持久化
        _restored = true;
        var wa = SystemParameters.WorkArea;
        Left = double.IsNaN(left) ? wa.Right - Width - 16 : left;
        Top = double.IsNaN(top) ? wa.Top + 90 : top;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        ApplyClickThrough();
        ApplyLockVisual();
    }

    private void ApplyLockVisual()
    {
        if (LockButton is null) return;
        LockButton.Visibility = _locked ? Visibility.Collapsed : Visibility.Visible;
        LockButton.Content = _locked ? "🔒" : "🔓";
    }

    /// <summary>锁定：加 WS_EX_TRANSPARENT 鼠标穿透；未锁定：移除（可交互/可拖动）。</summary>
    private void ApplyClickThrough()
    {
        if (_hwnd == IntPtr.Zero) return;
        var style = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
        style |= WS_EX_LAYERED | WS_EX_NOACTIVATE; // 始终不抢焦点
        if (_locked) style |= WS_EX_TRANSPARENT;
        else style &= ~WS_EX_TRANSPARENT;
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(style));
    }

    private void OnDragStart(object sender, MouseButtonEventArgs e)
    {
        if (_locked || e.LeftButton != MouseButtonState.Pressed) return;
        try
        {
            DragMove(); // 阻塞直到鼠标释放
            Moved?.Invoke(); // 位置已变化，通知持久化
        }
        catch
        {
            // 拖动异常（如快速双击）不影响
        }
    }

    private void OnLockClick(object sender, RoutedEventArgs e)
    {
        Locked = true;
        LockStateChanged?.Invoke();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 未持久化位置时：右侧顶部完全贴靠右缘（WPF 会在 Loaded 前把 NaN 定位为系统默认，
        // 故用 _restored 标志而非 IsNaN 判断）
        if (_restored) return;
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - ActualWidth;
        Top = wa.Top + 90;
    }
}
