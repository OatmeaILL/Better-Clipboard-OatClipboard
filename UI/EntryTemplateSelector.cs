using System.Windows;
using System.Windows.Controls;
using OatClipboard.Core;

namespace OatClipboard.UI;

/// <summary>
/// 按条目类型挑模板。文本条目不需要缩略图区，用更轻的模板实例化，
/// 切页时重建十几个容器的开销能降一半以上。日期分组标题走单独的模板。
/// </summary>
public sealed class EntryTemplateSelector : DataTemplateSelector
{
    public DataTemplate? TextTemplate { get; set; }

    public DataTemplate? MediaTemplate { get; set; }

    public DataTemplate? HeaderTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container)
    {
        var template = item switch
        {
            DayGroup => HeaderTemplate,
            ClipboardEntry { Kind: EntryKind.Text or EntryKind.RichText } => TextTemplate,
            _ => MediaTemplate
        };

        return template ?? base.SelectTemplate(item, container);
    }
}

/// <summary>
/// 列表里混着日期标题和条目两种行高，容器样式要分开挑：
/// 标题行紧凑、不可选中，条目行保持原来的卡片高度。
/// </summary>
public sealed class EntryContainerStyleSelector : StyleSelector
{
    public Style? CardStyle { get; set; }

    public Style? HeaderStyle { get; set; }

    public override Style? SelectStyle(object? item, DependencyObject container) =>
        item is DayGroup ? HeaderStyle : CardStyle;
}
