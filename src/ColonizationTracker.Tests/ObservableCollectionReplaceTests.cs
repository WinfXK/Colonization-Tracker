using System.Collections.ObjectModel;
using System.Collections.Specialized;
using ColonizationTracker.Services;

namespace ColonizationTracker.Tests;

/// <summary>
/// 验证 ObservableCollection 索引赋值对 record 项的 Replace 事件触发——
/// 若 .NET 的相等性优化跳过事件，DataGrid 将不刷新（"第二次修改 UI 无变化"的根因）。
/// </summary>
public class ObservableCollectionReplaceTests
{
    private static MaterialRow MakeRow(long submitted) =>
        new(1, "steel", "Steel", 19436, 0, submitted, submitted,
            19436 - submitted, 0, 0.5, (double)submitted / 19436, "50%", false);

    [Fact]
    public void IndexSet_WithDifferentRecordValues_TriggersReplace()
    {
        var col = new ObservableCollection<MaterialRow> { MakeRow(18000) };
        var replaces = 0;
        ((INotifyCollectionChanged)col).CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Replace) replaces++;
        };

        col[0] = MakeRow(19000);
        col[0] = MakeRow(20000);

        Assert.Equal(2, replaces);
    }
}
